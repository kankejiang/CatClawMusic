using System.Diagnostics;
using System.Text;
using System.Threading.Channels;
using CatClawMusic.Core.Abstractions;

namespace CatClawMusic.Data.Plugins;

/// <summary>
/// 插件**子进程**句柄的真实实现：<c>System.Diagnostics.Process</c> 起外部可执行，
/// stdin 写请求、stdout 读应答（对齐 Android <c>ProcessBuilderPluginProcess</c>）。
///
/// 两处不写就会死锁的细节（Android 侧踩过的坑）：
/// <list type="number">
/// <item>stdout 必须**独立读取**并排队，否则「先读后写」在插件也等输入时会互相卡住；</item>
/// <item>stderr 也必须有消费者 —— 插件往 stderr 写日志写满管道缓冲后会阻塞在写上，
///   表现是「插件莫名超时」，查起来非常费劲。这里顺手把最后一行留作诊断。</item>
/// </list>
///
/// 入口按 <b>系统 shell 命令行</b>解释（Windows 走 <c>cmd.exe /d /s /c</c>、其他平台走
/// <c>/bin/sh -c</c>），所以清单里可以直接写 <c>node index.js</c> 这类习惯写法；
/// 路径含空格时请作者自己加引号（宿主不替命令行做二次转义猜谜）。
/// </summary>
public sealed class ShellPluginProcess : IPluginProcess
{
    private readonly Process _process;
    private readonly StreamWriter _stdin;
    private readonly Channel<string> _stdout = Channel.CreateUnbounded<string>();
    private readonly CancellationTokenSource _pumpCts = new();
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private readonly Task _stdoutPump;
    private readonly Task _stderrPump;
    private string? _lastErrorLine;
    private int _killed;

    public ShellPluginProcess(string commandLine, string? workingDirectory = null)
    {
        if (string.IsNullOrWhiteSpace(commandLine))
            throw new ArgumentException("插件启动命令为空", nameof(commandLine));

        bool windows = OperatingSystem.IsWindows();
        var startInfo = new ProcessStartInfo
        {
            FileName = windows ? Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe" : "/bin/sh",
            Arguments = windows
                ? "/d /s /c " + commandLine
                : "-c \"" + commandLine.Replace("\"", "\\\"", StringComparison.Ordinal) + "\"",
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        if (!string.IsNullOrWhiteSpace(workingDirectory)) startInfo.WorkingDirectory = workingDirectory;

        _process = Process.Start(startInfo) ?? throw new InvalidOperationException("插件进程启动失败");
        _stdin = _process.StandardInput;
        _stdoutPump = Task.Run(() => PumpStdoutAsync(_pumpCts.Token));
        _stderrPump = Task.Run(() => PumpStderrAsync(_pumpCts.Token));
    }

    /// <summary>子进程 pid（诊断日志用）。</summary>
    public int ProcessId
    {
        get
        {
            try
            {
                return _process.Id;
            }
            catch (InvalidOperationException)
            {
                return 0;
            }
        }
    }

    public bool Alive
    {
        get
        {
            try
            {
                return !_process.HasExited;
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        }
    }

    public string? LastErrorLine => Volatile.Read(ref _lastErrorLine);

    public async Task WriteLineAsync(string line, CancellationToken ct = default)
    {
        await _writeGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _stdin.WriteLineAsync(line.AsMemory(), ct).ConfigureAwait(false);
            await _stdin.FlushAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    public async Task<string?> ReadLineAsync(int budgetMs, CancellationToken ct = default)
    {
        if (_stdout.Reader.TryRead(out string? immediate)) return immediate;

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        linked.CancelAfter(Math.Max(1, budgetMs));
        try
        {
            return await _stdout.Reader.ReadAsync(linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return null; // 预算内没有整行：交给上层判「超时」还是「已退出」
        }
        catch (ChannelClosedException)
        {
            return null; // stdout 已 EOF：进程退出或关掉了输出
        }
    }

    public void Kill()
    {
        if (Interlocked.Exchange(ref _killed, 1) != 0) return;
        try
        {
            _pumpCts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // 已释放，忽略
        }
        try
        {
            _stdin.Close();
        }
        catch (Exception)
        {
            // 进程已退出时关 stdin 可能抛，属正常
        }
        try
        {
            if (!_process.HasExited) _process.Kill(entireProcessTree: true);
        }
        catch (Exception)
        {
            // 已经退出/无权限：调用方只关心「不再用它」
        }
    }

    public async ValueTask DisposeAsync()
    {
        Kill();
        try
        {
            await Task.WhenAll(_stdoutPump, _stderrPump)
                .WaitAsync(TimeSpan.FromSeconds(2))
                .ConfigureAwait(false);
        }
        catch (Exception)
        {
            // 取消/超时都无所谓：进程已经杀了
        }
        _process.Dispose();
        _writeGate.Dispose();
        _pumpCts.Dispose();
    }

    private async Task PumpStdoutAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                string? line = await _process.StandardOutput.ReadLineAsync(ct).ConfigureAwait(false);
                if (line is null) break;
                _stdout.Writer.TryWrite(line);
            }
        }
        catch (OperationCanceledException)
        {
            // 正常停止
        }
        catch (ObjectDisposedException)
        {
            // 进程已释放
        }
        catch (Exception)
        {
            // 读取失败等同于 EOF：让上层重开
        }
        finally
        {
            _stdout.Writer.TryComplete();
        }
    }

    private async Task PumpStderrAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                string? line = await _process.StandardError.ReadLineAsync(ct).ConfigureAwait(false);
                if (line is null) break;
                if (!string.IsNullOrWhiteSpace(line)) Volatile.Write(ref _lastErrorLine, line);
            }
        }
        catch (Exception)
        {
            // stderr 只做诊断，读不到不影响协议
        }
    }
}
