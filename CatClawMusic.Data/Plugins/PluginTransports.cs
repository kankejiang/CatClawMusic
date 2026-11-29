using System.Net.Sockets;
using System.Text;
using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Plugins;

namespace CatClawMusic.Data.Plugins;

/// <summary>
/// [<see cref="IPluginTransport"/>] 的**进程实现**：一问一答，插件死了或哑了就重开一次
/// （对齐 Android <c>ProcessPluginTransport</c>）。
///
/// 为什么要有「重开」：进程外插件崩溃只影响它自己，重开一次就能继续 ——
/// 这是把「程序集即插件」换成进程外交换格式最直接的用户可见收益。
/// </summary>
public sealed class ProcessPluginTransport : IPluginTransport
{
    private const int MaxAttempts = 2;

    private readonly Func<IPluginProcess> _spawn;
    private readonly int _timeoutMs;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private IPluginProcess? _process;
    private int _disposed;

    public ProcessPluginTransport(Func<IPluginProcess> spawn, int timeoutMs = PluginManifest.DefaultTimeoutMs)
    {
        _spawn = spawn ?? throw new ArgumentNullException(nameof(spawn));
        // 生产值来自清单（FromJson 已钳到 1000..120000ms）；下限放宽到 10ms 只为测试能注入短预算。
        _timeoutMs = Math.Clamp(timeoutMs, 10, 120_000);
    }

    public bool IsAlive => _process?.Alive == true;

    public async Task<string> ExchangeAsync(string requestLine, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            Exception? lastFailure = null;
            for (int attempt = 0; attempt < MaxAttempts; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                IPluginProcess process;
                try
                {
                    process = _process is { Alive: true } alive ? alive : ReplaceProcess();
                }
                catch (Exception error)
                {
                    // 起进程本身失败（exe 不存在/无权限）：收敛成 IOException，统一由上层报「插件未能应答」。
                    lastFailure = new IOException("插件进程启动失败：" + error.Message, error);
                    DiscardProcess();
                    continue;
                }
                try
                {
                    await process.WriteLineAsync(requestLine, ct).ConfigureAwait(false);
                    string? line = await process.ReadLineAsync(_timeoutMs, ct).ConfigureAwait(false);
                    if (line is not null) return line;
                    // 把插件 stderr 的最后一并进原因：node/脚本类插件崩在启动时，这行是唯一线索。
                    string detail = process.LastErrorLine is { Length: > 0 } stderrLine
                        ? "，stderr: " + stderrLine
                        : "";
                    lastFailure = new IOException(process.Alive
                        ? "插件超时未回话" + detail
                        : "插件已退出" + detail);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception error)
                {
                    lastFailure = error;
                }

                // 哑了死了都别留着：下一次调用重开。
                DiscardProcess();
            }

            throw new IOException(
                $"插件未能应答（{MaxAttempts} 次）：{lastFailure?.Message}",
                lastFailure);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            DiscardProcess();
        }
        finally
        {
            _gate.Release();
        }
        _gate.Dispose();
    }

    private IPluginProcess ReplaceProcess()
    {
        DiscardProcess();
        IPluginProcess process = _spawn();
        _process = process;
        return process;
    }

    private void DiscardProcess()
    {
        IPluginProcess? process = _process;
        _process = null;
        if (process is null) return;
        try
        {
            process.Kill();
        }
        catch (Exception)
        {
            // 杀不掉也不影响协议：反正不再用它
        }
        _ = process.DisposeAsync();
    }
}

/// <summary>
/// [<see cref="IPluginTransport"/>] 的 **TCP 套接字实现**：Device/服务型插件在 loopback 端口上
/// 说同一条换行分隔 JSON 协议（对齐 Android <c>SocketPluginTransport</c>，设备端用来绕过 W^X）。
///
/// 与进程版的分工：进程版用 <c>ReadLine</c> 天然拿到整行，所以不需要分帧；
/// **这条会收到任意切片的字节流**（TCP 想怎么切就怎么切），因此正是
/// <see cref="FrameDecoder"/> 的另一个消费者。
/// </summary>
public sealed class SocketPluginTransport : IPluginTransport
{
    private const int MaxAttempts = 2;
    private const int ReadChunkBytes = 4096;

    private readonly string _host;
    private readonly int _port;
    private readonly int _timeoutMs;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly FrameDecoder _decoder = new();
    private readonly Queue<string> _pending = new();
    private readonly byte[] _readBuffer = new byte[ReadChunkBytes];
    private TcpClient? _client;
    private NetworkStream? _stream;
    private int _disposed;

    public SocketPluginTransport(string host, int port, int timeoutMs = PluginManifest.DefaultTimeoutMs)
    {
        _host = string.IsNullOrWhiteSpace(host) ? PluginEntrypointRules.DefaultSocketHost : host.Trim();
        if (port is < 1 or > 65535) throw new ArgumentOutOfRangeException(nameof(port), "端口需在 1..65535");
        _port = port;
        // 生产值来自清单；下限放宽到 10ms 只为测试能注入短预算。
        _timeoutMs = Math.Clamp(timeoutMs, 10, 120_000);
    }

    public bool IsAlive => _client?.Connected == true;

    public async Task<string> ExchangeAsync(string requestLine, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            Exception? lastFailure = null;
            for (int attempt = 0; attempt < MaxAttempts; attempt++)
            {
                try
                {
                    NetworkStream stream = await EnsureConnectedAsync(ct).ConfigureAwait(false);
                    byte[] payload = Encoding.UTF8.GetBytes(FrameDecoder.EncodeLine(requestLine));
                    await stream.WriteAsync(payload, ct).ConfigureAwait(false);
                    await stream.FlushAsync(ct).ConfigureAwait(false);

                    string? line = await ReadOneLineAsync(ct).ConfigureAwait(false);
                    if (line is not null) return line;
                    lastFailure = new IOException("对端在应答前关闭了连接");
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception error)
                {
                    lastFailure = error;
                }

                // 哑了或断了都别留着：下一次调用重连。与进程版「死了重开」同一条语义。
                await DropConnectionAsync().ConfigureAwait(false);
            }

            throw new IOException(
                $"插件服务未能应答（{MaxAttempts} 次，{_host}:{_port}）：{lastFailure?.Message}",
                lastFailure);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            await DropConnectionAsync().ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
        _gate.Dispose();
    }

    private async Task<NetworkStream> EnsureConnectedAsync(CancellationToken ct)
    {
        if (_client is { Connected: true } && _stream is not null) return _stream;

        var client = new TcpClient { NoDelay = true }; // 一问一答的小报文，Nagle 只会白加延迟
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(_timeoutMs);
        try
        {
            await client.ConnectAsync(_host, _port, timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            client.Dispose();
            throw new IOException($"连不上插件服务 {_host}:{_port}（{_timeoutMs}ms 超时）");
        }
        catch (SocketException error)
        {
            client.Dispose();
            throw new IOException($"连不上插件服务 {_host}:{_port}：{error.Message}", error);
        }

        _client = client;
        _stream = client.GetStream();
        _decoder.Reset();
        _pending.Clear();
        return _stream;
    }

    private async Task<string?> ReadOneLineAsync(CancellationToken ct)
    {
        if (_pending.Count > 0) return _pending.Dequeue();
        NetworkStream stream = _stream ?? throw new IOException("连接已关闭");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(_timeoutMs);
        try
        {
            while (true)
            {
                int read = await stream.ReadAsync(_readBuffer, timeout.Token).ConfigureAwait(false);
                if (read <= 0) return null;

                IReadOnlyList<string> frames = _decoder.Feed(Encoding.UTF8.GetString(_readBuffer, 0, read));
                if (frames.Count == 0) continue;
                for (int index = 1; index < frames.Count; index++) _pending.Enqueue(frames[index]);
                return frames[0];
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new IOException($"插件服务 {_host}:{_port} 超时未回话");
        }
        catch (IOException)
        {
            return null;
        }
    }

    private async Task DropConnectionAsync()
    {
        NetworkStream? stream = _stream;
        TcpClient? client = _client;
        _stream = null;
        _client = null;
        _decoder.Reset();
        _pending.Clear();
        if (stream is not null)
        {
            try
            {
                await stream.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception)
            {
                // 已断开
            }
        }
        client?.Dispose();
    }
}

/// <summary>
/// 生产用传输工厂：按清单 <c>entrypoint</c> 决定进程还是 TCP 套接字。
/// 入口非法时直接抛 <see cref="InvalidOperationException"/>，由运行时收敛成「启动失败 + 原因」。
/// </summary>
public sealed class PluginTransportFactory : IPluginTransportFactory
{
    public IPluginTransport Create(PluginManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        PluginEndpoint endpoint = PluginEntrypointRules.Parse(manifest.Entrypoint)
            ?? throw new InvalidOperationException($"插件 {manifest.Id} 的 entrypoint 无效：{manifest.Entrypoint}");
        int timeoutMs = Math.Clamp(manifest.TimeoutMs, 1_000, 120_000);
        return endpoint.Kind == PluginEndpointKind.Socket
            ? new SocketPluginTransport(endpoint.Host, endpoint.Port, timeoutMs)
            : new ProcessPluginTransport(() => new ShellPluginProcess(endpoint.Command), timeoutMs);
    }
}
