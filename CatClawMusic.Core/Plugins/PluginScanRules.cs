namespace CatClawMusic.Core.Plugins;

/// <summary>目录扫描时读到的一份清单原文及其来源目录名（管理页要显示来源，排错时靠它定位）。</summary>
public sealed record PluginManifestSource(string Directory, string? Text);

/// <summary>插件目录/文件命名约定，宿主与安装器共用一份，避免两边各记一套。</summary>
public static class PluginDirectoryRules
{
    /// <summary>插件根目录名（置于应用数据目录下）。</summary>
    public const string PluginsDirectoryName = "plugins";

    /// <summary>清单文件名。</summary>
    public const string ManifestFileName = "plugin.json";

    /// <summary>安装器的临时目录前缀：先解到这里再整体改名，失败不会留下半个插件。</summary>
    public const string StagingPrefix = ".tmp-";

    /// <summary>插件安装目录：<c>&lt;pluginsRoot&gt;/&lt;sanitized id&gt;</c>。</summary>
    public static string PluginDirectory(string pluginsRoot, string pluginId) =>
        Path.Combine(pluginsRoot, SanitizeId(pluginId));

    /// <summary>插件 id 会变成目录名：去掉路径分隔符等危险字符（对齐 Android <c>sanitizeDirName</c>）。</summary>
    public static string SanitizeId(string? id)
    {
        // 先判空再去危险字符：否则 "   " 会先被替换成 "___"，空白检查永远不成立。
        if (string.IsNullOrWhiteSpace(id)) return "plugin";
        var builder = new System.Text.StringBuilder(id.Length);
        foreach (char ch in id.Trim())
        {
            builder.Append(ch is '\\' or '/' or ':' or '*' or '?' or '"' or '<' or '>' or '|' || char.IsWhiteSpace(ch)
                ? '_'
                : ch);
        }
        string result = builder.ToString().Trim();
        // Windows 不允许目录名以点/空格结尾；"." 与 ".." 更会直接指到父目录 —— 一律退回安全名。
        result = result.TrimEnd('.', ' ');
        return result.Length == 0 || result is "." or ".." ? "plugin" : result;
    }
}

/// <summary>
/// 目录扫描的纯规则：输入「(目录名, 清单原文)」列表，输出带问题说明的
/// <see cref="PluginDescriptor"/> 列表。IO 留给 Data 层，因此这里无文件系统即可单测。
///
/// 排序规则（对齐 Android <c>PluginRegistry.scan</c>）：可用插件在前按 id 升序，
/// 有问题的在后按目录名升序 —— 管理页第一屏先看到能用的，坏插件不静默消失。
/// </summary>
public static class PluginScanRules
{
    public static IReadOnlyList<PluginDescriptor> Evaluate(
        IEnumerable<PluginManifestSource> sources,
        string hostPlatform,
        string hostVersion)
    {
        ArgumentNullException.ThrowIfNull(sources);
        var descriptors = new List<PluginDescriptor>();
        foreach (PluginManifestSource source in sources)
        {
            string directory = source.Directory ?? "";
            PluginManifest? manifest = string.IsNullOrWhiteSpace(source.Text)
                ? null
                : PluginManifest.FromJson(source.Text!);
            if (manifest is null)
            {
                descriptors.Add(new PluginDescriptor(
                    directory,
                    null,
                    new ManifestProblem("malformed", $"{PluginDirectoryRules.ManifestFileName} 不是合法 JSON")));
                continue;
            }

            ManifestProblem? problem = manifest.ValidateForHost(hostPlatform, hostVersion);
            descriptors.Add(new PluginDescriptor(directory, manifest, problem));
        }

        return descriptors
            .OrderBy(descriptor => descriptor.Problem is not null)
            .ThenBy(descriptor => descriptor.Manifest?.Id ?? descriptor.Directory, StringComparer.Ordinal)
            .ToList();
    }
}

/// <summary>插件入口的两种承载方式。v2 只支持「进程」与「TCP 套接字」，没有进程内脚本宿主。</summary>
public enum PluginEndpointKind
{
    /// <summary>stdin/stdout 换行帧的独立进程。</summary>
    Process,

    /// <summary>已在本机监听端口的对端（另一进程/服务），按换行帧对话。</summary>
    Socket,
}

/// <summary>解析后的插件入口。进程用 <see cref="Command"/>，套接字用 <see cref="Host"/>/<see cref="Port"/>。</summary>
public sealed record PluginEndpoint(PluginEndpointKind Kind, string Command = "", string Host = "", int Port = 0)
{
    public static PluginEndpoint Process(string command) => new(PluginEndpointKind.Process, command);

    public static PluginEndpoint Socket(string host, int port) => new(PluginEndpointKind.Socket, "", host, port);
}

/// <summary>
/// 清单 <c>entrypoint</c> 的解析规则。约定：
/// <list type="bullet">
/// <item><c>tcp://127.0.0.1:9000</c> 或 <c>socket://…</c> → <see cref="PluginEndpointKind.Socket"/>；</item>
/// <item>其余非空字符串 → <see cref="PluginEndpointKind.Process"/>，交给系统 shell 启动（<c>node index.js</c> 这类写法）。</item>
/// </list>
/// 空入口或非法端口返回 null：这种插件装也能装，但启动时会以明确原因失败，而不是让宿主猜。
/// </summary>
public static class PluginEntrypointRules
{
    public const string DefaultSocketHost = "127.0.0.1";

    public static PluginEndpoint? Parse(string? entrypoint)
    {
        string text = (entrypoint ?? "").Trim();
        if (text.Length == 0) return null;

        const string tcpScheme = "tcp://";
        const string socketScheme = "socket://";
        string? rest = null;
        if (text.StartsWith(tcpScheme, StringComparison.OrdinalIgnoreCase))
            rest = text[tcpScheme.Length..];
        else if (text.StartsWith(socketScheme, StringComparison.OrdinalIgnoreCase))
            rest = text[socketScheme.Length..];
        if (rest is null) return PluginEndpoint.Process(text);

        rest = rest.Trim().Trim('/');
        int colon = rest.LastIndexOf(':');
        if (colon < 0) return null;
        string host = rest[..colon].Trim();
        string portText = rest[(colon + 1)..].Trim();
        if (host.Length == 0) host = DefaultSocketHost;
        if (!int.TryParse(portText, out int port) || port is < 1 or > 65535) return null;
        return PluginEndpoint.Socket(host, port);
    }

    /// <summary>入口是否指向 TCP 套接字。</summary>
    public static bool IsSocket(string? entrypoint) => Parse(entrypoint)?.Kind == PluginEndpointKind.Socket;
}
