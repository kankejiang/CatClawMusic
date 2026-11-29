using System.Text.Json.Nodes;
using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Plugins;

namespace CatClawMusic.Data.Plugins;

/// <summary>
/// 报文之上的请求/响应客户端：串行化、id 递增、超时与错误码收敛（对齐 Android <c>PluginRpcClient</c>）。
///
/// 为什么必须串行：单进程插件同时收两个请求就得自己排队。宿主侧一把锁让所有插件天然安全，
/// 代价只是同一插件内不并行（跨插件仍然并行）。
/// 超时在**这里**掐而不是信插件：对端不会自己回话，不掐就是 UI 永久等一个卡死的插件。
/// </summary>
public sealed class PluginRpcClient : IPluginChannel
{
    private readonly IPluginTransport _transport;
    private readonly int _timeoutMs;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private int _nextId;
    private int _disposed;

    public PluginRpcClient(IPluginTransport transport, int timeoutMs = PluginManifest.DefaultTimeoutMs)
    {
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));
        // 生产值来自清单（FromJson 已钳到 1000..120000ms）；下限放宽到 10ms 只为测试能注入短预算。
        _timeoutMs = Math.Clamp(timeoutMs, 10, 120_000);
    }

    public async Task<PluginRpcResponse> RequestAsync(
        string method,
        JsonObject? parameters = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(method);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        int id = Interlocked.Increment(ref _nextId);
        string requestLine = PluginProtocol.EncodeRequest(id, method, parameters);

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            string line;
            try
            {
                // 传输实现自己也有超时；这里再压一层，保证任何实现（包括测试替身）都收敛成错误响应。
                line = await _transport.ExchangeAsync(requestLine, ct)
                    .WaitAsync(TimeSpan.FromMilliseconds(_timeoutMs), ct)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw; // 调用方取消不是插件失败
            }
            catch (TimeoutException)
            {
                return Failure(id, $"插件无响应（{_timeoutMs}ms 内）", retryable: true);
            }
            catch (Exception error)
            {
                return Failure(id, "插件通信失败：" + error.Message, retryable: true);
            }

            PluginRpcResponse? response = PluginProtocol.DecodeResponse(line);
            return response ?? new PluginRpcResponse(
                id,
                null,
                PluginProtocol.ErrParse,
                "插件返回的不是合法报文",
                Retryable: false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        await _transport.DisposeAsync().ConfigureAwait(false);
        _gate.Dispose();
    }

    private static PluginRpcResponse Failure(int id, string message, bool retryable) =>
        new(id, null, PluginProtocol.ErrPlugin, message, retryable);
}
