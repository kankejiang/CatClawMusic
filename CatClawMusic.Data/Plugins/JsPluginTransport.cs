using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Plugins;

namespace CatClawMusic.Data.Plugins;

/// <summary>
/// 脚本插件的入口识别规则。支持两种写法（都不需要改 Core 的 <see cref="PluginManifest"/>）：
/// <list type="bullet">
/// <item><c>entrypoint</c> 是 JS 文件：<c>source.js</c>、<c>./src/main.mjs</c>、
///   <c>node source.js</c>、<c>"node" "C:\\path\\script.js"</c>；</item>
/// <item>插件目录的 <c>plugin.json</c> 里带 <c>"runtime": "node"</c> 标记（从原始 JSON 读，
///   因为 v2 清单 record 没有 Runtime 字段且本轮不改 Core）。</item>
/// </list>
/// </summary>
public static class NodePluginEntryRules
{
    /// <summary>从 entrypoint 里提取 JS 入口相对路径；不是 JS 插件返回 null。</summary>
    public static string? ExtractEntry(string? entrypoint)
    {
        string text = (entrypoint ?? "").Trim();
        if (text.Length == 0) return null;

        // 允许 "node source.js" / "node.exe source.js" 写法（作者习惯）
        foreach (string prefix in new[] { "node.exe ", "node " })
        {
            if (text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                text = text[prefix.Length..].Trim();
                break;
            }
        }

        // 取第一个空格前的 token（忽略命令参数；路径含空格请用引号）
        int space = text.IndexOfAny(new[] { ' ', '\t' });
        string token = (space < 0 ? text : text[..space]).Trim();
        if (token.Length >= 2 && token[0] == '"' && token[^1] == '"') token = token[1..^1].Trim();
        if (token.Length == 0) return null;

        string extension = Path.GetExtension(token);
        if (!extension.Equals(".js", StringComparison.OrdinalIgnoreCase) &&
            !extension.Equals(".mjs", StringComparison.OrdinalIgnoreCase) &&
            !extension.Equals(".cjs", StringComparison.OrdinalIgnoreCase))
            return null;

        return token.Replace('\\', '/');
    }

    public static bool IsNodeScript(string? entrypoint) => ExtractEntry(entrypoint) is not null;

    /// <summary>
    /// 读插件目录原始 <c>plugin.json</c> 的 <c>runtime</c> 标记；命中返回入口（清单的
    /// <c>entrypoint</c>/<c>entry</c>，可能不带扩展名）。读不到/不是 JSON 返回 false。
    /// </summary>
    public static bool TryReadRuntimeMarker(string pluginDirectory, out string? entry)
    {
        entry = null;
        string manifestPath = Path.Combine(pluginDirectory, PluginDirectoryRules.ManifestFileName);
        string text;
        try
        {
            if (!File.Exists(manifestPath)) return false;
            text = File.ReadAllText(manifestPath);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }

        JsonNode? root;
        try
        {
            root = JsonNode.Parse(text);
        }
        catch (System.Text.Json.JsonException)
        {
            return false;
        }
        if (root is not JsonObject obj) return false;
        if (obj["runtime"] is not JsonValue runtime ||
            runtime.GetValueKind() != System.Text.Json.JsonValueKind.String ||
            !string.Equals(runtime.GetValue<string>(), "node", StringComparison.OrdinalIgnoreCase))
            return false;

        entry = obj["entrypoint"] is JsonValue entrypoint &&
                entrypoint.GetValueKind() == System.Text.Json.JsonValueKind.String
            ? entrypoint.GetValue<string>()
            : obj["entry"] is JsonValue entryValue &&
              entryValue.GetValueKind() == System.Text.Json.JsonValueKind.String
                ? entryValue.GetValue<string>()
                : "";
        return !string.IsNullOrWhiteSpace(entry);
    }

    /// <summary>入口解析后必须仍在插件目录内（防 <c>../</c> 越界读任意脚本）。</summary>
    public static bool IsInsideDirectory(string pluginDirectory, string candidatePath)
    {
        string root = Path.GetFullPath(pluginDirectory);
        string prefix = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) +
                        Path.DirectorySeparatorChar;
        string candidate = Path.GetFullPath(candidatePath);
        return candidate.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
               string.Equals(candidate, root, StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>
/// 脚本插件的 [<see cref="IPluginTransport"/>]：起一个 <c>node runner.js &lt;pluginDir&gt; &lt;entry&gt; &lt;id&gt;</c>
/// 子进程，宿主与 runner 之间仍是一行一个 v2 JSON 帧（与进程型插件协议完全一致，
/// 因此 <see cref="PluginRpcClient"/>/<see cref="PluginMusicHost"/> 全部复用）。
///
/// 失败收敛策略：
/// <list type="bullet">
/// <item>找不到 node / 入口越界 / runner 落盘失败：构造时记下明确原因，每次
///   <see cref="ExchangeAsync"/> 抛 <see cref="IOException"/>，由 <see cref="PluginRpcClient"/>
///   收敛成 <c>-32000</c> 错误响应，最终进入 <c>PluginRuntime.LastError</c> / 初始化失败原因，
///   **不会把异常抛穿到 UI**；</item>
/// <item>node 进程崩溃/退出：交给内部的 <see cref="ProcessPluginTransport"/> 重开一次。</item>
/// </list>
/// </summary>
public sealed class JsPluginTransport : IPluginTransport
{
    private readonly ProcessPluginTransport? _inner;
    private readonly string _startupError = "";

    /// <summary>生产构造：解析 node、落盘 runner、按插件目录/入口起进程。</summary>
    public JsPluginTransport(
        string pluginDirectory,
        string entryScript,
        string? nodeExecutable = null,
        int timeoutMs = PluginManifest.DefaultTimeoutMs,
        string? pluginId = null,
        Action<string>? log = null)
    {
        if (string.IsNullOrWhiteSpace(pluginDirectory))
        {
            _startupError = "脚本插件目录为空";
            return;
        }
        if (string.IsNullOrWhiteSpace(entryScript))
        {
            _startupError = "脚本插件缺少入口脚本";
            return;
        }

        string pluginRoot = Path.GetFullPath(pluginDirectory);
        string entryPath = Path.GetFullPath(Path.Combine(pluginRoot, entryScript));
        if (!NodePluginEntryRules.IsInsideDirectory(pluginRoot, entryPath))
        {
            _startupError = "脚本入口必须位于插件目录内：" + entryScript;
            return;
        }
        if (!File.Exists(entryPath))
        {
            _startupError = "脚本入口不存在：" + entryPath;
            return;
        }
        EntryPath = entryPath;

        try
        {
            RunnerScriptPath = JsPluginRunner.EnsureRunnerScript();
        }
        catch (Exception error)
        {
            _startupError = "脚本插件运行时准备失败：" + error.Message;
            return;
        }

        if (!NodeRuntime.TryLocate(nodeExecutable, out string nodePath, out string reason))
        {
            _startupError = "未安装 Node.js：" + reason;
            return;
        }
        NodePath = nodePath;

        _id = string.IsNullOrWhiteSpace(pluginId) ? pluginRoot : pluginId.Trim();
        string relativeEntry = Path.GetRelativePath(pluginRoot, entryPath).Replace('\\', '/');
        _inner = new ProcessPluginTransport(
            () => new NodeScriptProcess(nodePath, RunnerScriptPath, pluginRoot, relativeEntry, _id),
            timeoutMs);
        log?.Invoke($"[plugin-js] {_id} → {nodePath} {RunnerScriptPath}");
    }

    /// <summary>测试缝：注入假进程（仍走 <see cref="ProcessPluginTransport"/> 的重开语义），不启用真 node。</summary>
    internal JsPluginTransport(
        string pluginDirectory,
        string entryScript,
        int timeoutMs,
        Func<IPluginProcess> spawn)
    {
        string pluginRoot = Path.GetFullPath(pluginDirectory);
        EntryPath = Path.GetFullPath(Path.Combine(pluginRoot, entryScript));
        _id = pluginDirectory;
        _inner = new ProcessPluginTransport(spawn, timeoutMs);
    }

    private string _id = "plugin";
    private int _disposed;

    /// <summary>runner 的落盘位置（诊断/测试用）。</summary>
    public string? RunnerScriptPath { get; }

    /// <summary>解析后的入口脚本绝对路径。</summary>
    public string? EntryPath { get; }

    /// <summary>找到的 node 可执行文件路径。</summary>
    public string? NodePath { get; }

    /// <summary>不可用原因（空 = 可用）。</summary>
    public string StartupError => _startupError;

    public bool IsAlive => _inner?.IsAlive == true;

    public async Task<string> ExchangeAsync(string requestLine, CancellationToken ct = default)
    {
        if (_startupError.Length > 0) throw new IOException(_startupError);
        return await _inner!.ExchangeAsync(requestLine, ct).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        if (_inner is not null) await _inner.DisposeAsync().ConfigureAwait(false);
    }
}

/// <summary>
/// 脚本插件的 node 子进程句柄：与 <see cref="ShellPluginProcess"/> 同一套「stdout 独立泵 + 消费 stderr」
/// 模型，但直接以 node 为 FileName（不经过 shell），参数逐个引号包裹。
///
/// 为什么不能复用 Shell：shell 版按命令行字符串解释（作者可写 <c>node x.js</c> 习惯写法），
/// 这里路径由宿主解析，避免用户路径里的空格/引号被 shell 二次解释。
/// </summary>
public sealed class NodeScriptProcess : IPluginProcess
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

    public NodeScriptProcess(
        string nodeExecutable,
        string runnerScript,
        string pluginDirectory,
        string entryScript,
        string pluginId)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = nodeExecutable,
            Arguments = string.Join(' ', new[]
            {
                Quote(runnerScript),
                Quote(pluginDirectory),
                Quote(entryScript),
                Quote(pluginId),
            }),
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        if (Directory.Exists(pluginDirectory)) startInfo.WorkingDirectory = pluginDirectory;

        _process = Process.Start(startInfo) ?? throw new InvalidOperationException("node 进程启动失败");
        _stdin = _process.StandardInput;
        _stdoutPump = Task.Run(() => PumpStdoutAsync(_pumpCts.Token));
        _stderrPump = Task.Run(() => PumpStderrAsync(_pumpCts.Token));
    }

    /// <summary>进程 pid（诊断用）。</summary>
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
            return null;
        }
        catch (ChannelClosedException)
        {
            return null;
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
            // 已释放
        }
        try
        {
            _stdin.Close();
        }
        catch (Exception)
        {
            // 进程已退出
        }
        try
        {
            if (!_process.HasExited) _process.Kill(entireProcessTree: true);
        }
        catch (Exception)
        {
            // 已退出/无权限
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
            // 已杀，收尾失败无所谓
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
        catch (Exception)
        {
            // EOF/取消：让上层判退出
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
            // stderr 仅诊断
        }
    }

    private static string Quote(string value) =>
        "\"" + (value ?? "").Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";
}

/// <summary>
/// 传输工厂的「脚本感知」版本：JS 入口 / <c>runtime:"node"</c> 标记走 <see cref="JsPluginTransport"/>，
/// 其余仍由原 <see cref="PluginTransportFactory"/> 处理（进程/套接字）。
///
/// 下一轮接线：<c>new PluginRuntime(registry, new NodePluginTransportFactory(appPaths).Create)</c>。
/// </summary>
public sealed class NodePluginTransportFactory : IPluginTransportFactory
{
    private readonly IAppPaths _paths;
    private readonly string? _nodeExecutable;
    private readonly PluginTransportFactory _fallback = new();

    public NodePluginTransportFactory(IAppPaths paths, string? nodeExecutable = null)
    {
        _paths = paths ?? throw new ArgumentNullException(nameof(paths));
        _nodeExecutable = nodeExecutable;
    }

    public IPluginTransport Create(PluginManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        string pluginDirectory = Path.Combine(
            _paths.DataDirectory,
            PluginDirectoryRules.PluginsDirectoryName,
            PluginDirectoryRules.SanitizeId(manifest.Id));

        string? entry = NodePluginEntryRules.ExtractEntry(manifest.Entrypoint);
        if (entry is null && NodePluginEntryRules.TryReadRuntimeMarker(pluginDirectory, out string? markerEntry))
            entry = markerEntry;
        if (entry is null) return _fallback.Create(manifest);

        return new JsPluginTransport(
            pluginDirectory,
            entry,
            _nodeExecutable,
            manifest.TimeoutMs,
            manifest.Id);
    }

    /// <summary>清单是否指向 Node 脚本插件（供 UI/诊断显示运行方式）。</summary>
    public static bool IsNodePlugin(PluginManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        return NodePluginEntryRules.IsNodeScript(manifest.Entrypoint);
    }
}
