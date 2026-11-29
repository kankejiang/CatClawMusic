using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Plugins;

namespace CatClawMusic.Data.Plugins;

/// <summary>宿主身份（插件清单按这两个字段做平台/最低版本过滤）。版本取自 Data 程序集版本，升级后自动前进。</summary>
public static class PluginHostInfo
{
    public const string Platform = "windows";

    public static string Version { get; } = ResolveVersion();

    private static string ResolveVersion()
    {
        Version? version = typeof(PluginHostInfo).Assembly.GetName().Version;
        return version is null ? "1.0.0" : version.ToString(3);
    }
}

/// <summary>
/// 以磁盘清单为唯一事实：扫描 <c>&lt;数据目录&gt;/plugins/&lt;目录&gt;/plugin.json</c>，
/// 解析、协议/平台/最低宿主版本校验。坏清单以具名 <see cref="PluginDescriptor.Problem"/> 返回，
/// 而不是静默消失（旧实现靠 installed.json 索引，与磁盘脱节时表现为「装了没反应」）。
/// </summary>
public sealed class PluginRegistry : IPluginRegistry
{
    private readonly IAppPaths _paths;
    private IReadOnlyList<PluginDescriptor> _plugins = Array.Empty<PluginDescriptor>();

    public PluginRegistry(IAppPaths paths) => _paths = paths;

    public IReadOnlyList<PluginDescriptor> Plugins => _plugins;

    /// <summary>插件根目录（安装器与运行时共用）。</summary>
    public string RootDirectory =>
        Path.Combine(_paths.DataDirectory, PluginDirectoryRules.PluginsDirectoryName);

    public Task<IReadOnlyList<PluginDescriptor>> ScanAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        _plugins = PluginScanRules.Evaluate(ReadSources(ct), PluginHostInfo.Platform, PluginHostInfo.Version);
        return Task.FromResult(_plugins);
    }

    /// <summary>读所有插件目录里的清单原文；读失败也保留（让注册表报 malformed，而不是静默跳过）。</summary>
    public IReadOnlyList<PluginManifestSource> ReadSources(CancellationToken ct = default)
    {
        string root = RootDirectory;
        if (!Directory.Exists(root)) return Array.Empty<PluginManifestSource>();

        var sources = new List<PluginManifestSource>();
        IEnumerable<string> directories;
        try
        {
            directories = Directory.EnumerateDirectories(root)
                .OrderBy(directory => directory, StringComparer.OrdinalIgnoreCase);
        }
        catch (IOException)
        {
            return sources;
        }
        catch (UnauthorizedAccessException)
        {
            return sources;
        }

        foreach (string directory in directories)
        {
            ct.ThrowIfCancellationRequested();
            string name = Path.GetFileName(directory);
            // 安装器的临时目录不是插件，别让它在管理页闪一下「坏插件」。
            if (name.StartsWith(PluginDirectoryRules.StagingPrefix, StringComparison.Ordinal)) continue;
            string manifestPath = Path.Combine(directory, PluginDirectoryRules.ManifestFileName);
            if (!File.Exists(manifestPath)) continue;
            string text;
            try
            {
                text = File.ReadAllText(manifestPath);
            }
            catch (IOException)
            {
                text = "";
            }
            catch (UnauthorizedAccessException)
            {
                text = "";
            }
            sources.Add(new PluginManifestSource(name, text));
        }
        return sources;
    }
}
