using System.IO.Compression;
using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Plugins;

namespace CatClawMusic.Data.Plugins;

/// <summary>
/// 从 ZIP 安装插件：解压到 <c>&lt;数据目录&gt;/plugins/&lt;id&gt;/</c>。
/// 对齐 Android <c>lyrico/plugin/PluginInstaller.kt</c>，但插件形态不同：
/// Windows 支持进程型插件，所以除脚本/资源外**允许 exe/dll 落地**（这是进程外插件能跑的前提）；
/// 安全边界改由「路径穿越/条目数/解压体积」把住，而不是靠扩展名白名单把可执行物全挡掉。
///
/// ## 安全边界（这是不可信输入）
/// <list type="bullet">
/// <item><b>路径穿越</b>：<c>../</c>、绝对路径、盘符条目一律拒绝（否则能写到应用目录之外）；</item>
/// <item><b>条目数 / 解压体积上限</b>：防 zip bomb（解压后撑爆磁盘）；</item>
/// <item>符号链接条目忽略（不跟随，避免指向插件目录外）；</item>
/// <item>不认识的扩展名跳过（不把随机可执行物落地）。</item>
/// </list>
///
/// ## 先解到临时目录再整体移动
/// 直接往目标目录解，中途失败会留下半个插件（manifest 有、入口没有），界面上表现为
/// 「装了但启动失败」。先解到 <c>.tmp-&lt;guid&gt;</c> 再整体改名，失败就删掉。
/// </summary>
public sealed class PluginInstaller : IPluginInstaller
{
    public const int MaxEntries = 2_000;
    public const long MaxTotalBytes = 64L * 1024 * 1024;
    public const long MaxSingleBytes = 16L * 1024 * 1024;

    /// <summary>允许落地的扩展名：进程型插件需要可执行/脚本，其余是文案与图标。</summary>
    public static readonly IReadOnlySet<string> AllowedExtensions = new HashSet<string>(
        new[]
        {
            "json", "js", "mjs", "cjs", "ts", "txt", "md", "license",
            "png", "jpg", "jpeg", "webp", "svg", "ico",
            "exe", "dll", "bat", "cmd", "ps1", "py", "sh",
        },
        StringComparer.OrdinalIgnoreCase);

    private readonly string _pluginsRoot;

    public PluginInstaller(IAppPaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        _pluginsRoot = Path.Combine(paths.DataDirectory, PluginDirectoryRules.PluginsDirectoryName);
    }

    public string PluginsRoot => _pluginsRoot;

    public async Task<PluginInstallResult> InstallAsync(Stream zipStream, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(zipStream);
        string staging = Path.Combine(_pluginsRoot, PluginDirectoryRules.StagingPrefix + Guid.NewGuid().ToString("N"));

        try
        {
            Directory.CreateDirectory(_pluginsRoot);
            Directory.CreateDirectory(staging);

            using var archive = new ZipArchive(zipStream, ZipArchiveMode.Read, leaveOpen: true);
            PluginInstallResult? rejected = await ExtractAsync(archive, staging, ct).ConfigureAwait(false);
            if (rejected is not null) return rejected;

            string? pluginRoot = ResolvePluginRoot(staging);
            if (pluginRoot is null)
                return PluginInstallResult.Invalid(
                    $"压缩包里没有 {PluginDirectoryRules.ManifestFileName}");

            string manifestPath = Path.Combine(pluginRoot, PluginDirectoryRules.ManifestFileName);
            string manifestText;
            try
            {
                manifestText = await File.ReadAllTextAsync(manifestPath, ct).ConfigureAwait(false);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                return PluginInstallResult.Failed("读取插件清单失败：" + error.Message);
            }

            PluginManifest? manifest = PluginManifest.FromJson(manifestText);
            if (manifest is null) return PluginInstallResult.Invalid("plugin.json 无法解析");

            ManifestProblem? problem = manifest.ValidateForHost(PluginHostInfo.Platform, PluginHostInfo.Version);
            if (problem is not null) return PluginInstallResult.Invalid(problem.Message);

            if (PluginEntrypointRules.Parse(manifest.Entrypoint) is null)
                return PluginInstallResult.Invalid("插件缺少有效 entrypoint（进程命令或 tcp://host:port）");

            string target = PluginDirectoryRules.PluginDirectory(_pluginsRoot, manifest.Id);
            if (Directory.Exists(target)) Directory.Delete(target, recursive: true);
            MoveDirectory(pluginRoot, target);

            return PluginInstallResult.Ok(manifest);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception error)
        {
            return PluginInstallResult.Failed($"{error.GetType().Name}: {error.Message}");
        }
        finally
        {
            // 成功时 pluginRoot 已被整体移走；失败/中断时把临时目录清掉。
            if (Directory.Exists(staging))
            {
                try
                {
                    Directory.Delete(staging, recursive: true);
                }
                catch (Exception)
                {
                    // 清理失败不影响安装结论
                }
            }
        }
    }

    public async Task<string?> ReadManifestAsync(string pluginId, CancellationToken ct = default)
    {
        try
        {
            string path = ManifestPath(pluginId);
            if (!File.Exists(path)) return null;
            return await File.ReadAllTextAsync(path, ct).ConfigureAwait(false);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public async Task<PluginManifestSaveResult> SaveManifestAsync(
        string pluginId,
        string json,
        CancellationToken ct = default)
    {
        string? error = PluginManifestEditorRules.Validate(json, PluginHostInfo.Platform, PluginHostInfo.Version);
        if (error is not null) return PluginManifestSaveResult.Failed(error);

        PluginManifest? manifest = PluginManifest.FromJson(json);
        if (manifest is null) return PluginManifestSaveResult.Failed("清单解析失败");

        // 不允许把清单 id 改成另一个插件：目录按 id 定位，改 id 等于指向别的目录。
        if (!string.Equals(manifest.Id, pluginId, StringComparison.Ordinal))
        {
            return PluginManifestSaveResult.Failed($"清单 id（{manifest.Id}）必须与插件目录（{pluginId}）一致");
        }

        try
        {
            string path = ManifestPath(pluginId);
            string directory = Path.GetDirectoryName(path)!;
            if (!Directory.Exists(directory))
            {
                return PluginManifestSaveResult.Failed("插件目录不存在，请先重新扫描");
            }
            await File.WriteAllTextAsync(path, json, new System.Text.UTF8Encoding(false), ct).ConfigureAwait(false);
            return PluginManifestSaveResult.Success();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return PluginManifestSaveResult.Failed("写入失败：" + exception.Message);
        }
    }

    public bool Uninstall(string pluginId)
    {
        if (string.IsNullOrWhiteSpace(pluginId)) return false;
        string directory = PluginDirectoryRules.PluginDirectory(_pluginsRoot, pluginId);
        if (!Directory.Exists(directory)) return false;
        try
        {
            Directory.Delete(directory, recursive: true);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>已安装插件的 plugin.json 绝对路径（不保证文件存在）。</summary>
    private string ManifestPath(string pluginId) =>
        Path.Combine(
            PluginDirectoryRules.PluginDirectory(_pluginsRoot, pluginId),
            PluginDirectoryRules.ManifestFileName);

    /// <summary>解压；返回非 null 表示应当直接返回该失败结果（null = 解压成功）。</summary>
    private static async Task<PluginInstallResult?> ExtractAsync(
        ZipArchive archive,
        string destination,
        CancellationToken ct)
    {
        string destinationFull = Path.GetFullPath(destination);
        string destinationPrefix = destinationFull.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        int entries = 0;
        long total = 0;

        foreach (ZipArchiveEntry entry in archive.Entries)
        {
            ct.ThrowIfCancellationRequested();
            entries++;
            if (entries > MaxEntries) return PluginInstallResult.Rejected($"条目过多（>{MaxEntries}）");

            string name = (entry.FullName ?? "").Replace('\\', '/').Trim();
            if (name.Length == 0) continue;

            // 拒绝绝对路径与路径穿越（先校验再看是否目录：目录条目也可能带 ../）
            if (name.StartsWith('/') || name.Contains("..", StringComparison.Ordinal) ||
                name.Contains(':', StringComparison.Ordinal))
                return PluginInstallResult.Rejected("检测到非法路径：" + name);
            if (name.EndsWith('/')) continue;

            if (IsSymbolicLink(entry)) continue; // 不跟随符号链接
            string extension = Path.GetExtension(name).TrimStart('.').ToLowerInvariant();
            if (!AllowedExtensions.Contains(extension)) continue;

            string targetPath = Path.GetFullPath(Path.Combine(destination, name));
            if (!targetPath.StartsWith(destinationPrefix, StringComparison.OrdinalIgnoreCase))
                return PluginInstallResult.Rejected("路径越界：" + name);
            if (entry.Length > MaxSingleBytes)
                return PluginInstallResult.Rejected($"单文件过大：{name}");

            string? parent = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);

            await using Stream input = entry.Open();
            await using var output = new FileStream(targetPath, FileMode.Create, FileAccess.Write, FileShare.None);
            byte[] buffer = new byte[16 * 1024];
            long written = 0;
            while (true)
            {
                int read = await input.ReadAsync(buffer, ct).ConfigureAwait(false);
                if (read <= 0) break;
                written += read;
                total += read;
                if (written > MaxSingleBytes)
                    return PluginInstallResult.Rejected($"单文件过大：{name}");
                if (total > MaxTotalBytes)
                    return PluginInstallResult.Rejected(
                        $"解压体积过大（>{MaxTotalBytes / 1024 / 1024}MB）");
                await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
            }
        }
        return null;
    }

    /// <summary>找出插件根目录：优先解压根层，其次顶层带 manifest 的子目录（有的包多套一层）。</summary>
    private static string? ResolvePluginRoot(string staging)
    {
        if (File.Exists(Path.Combine(staging, PluginDirectoryRules.ManifestFileName))) return staging;

        foreach (string directory in Directory.EnumerateDirectories(staging))
        {
            if (File.Exists(Path.Combine(directory, PluginDirectoryRules.ManifestFileName)))
                return directory;
        }
        return null;
    }

    /// <summary>整体移动；同一卷下 <see cref="Directory.Move(string,string)"/> 即可，失败退回复制。</summary>
    private static void MoveDirectory(string source, string target)
    {
        try
        {
            Directory.Move(source, target);
        }
        catch (IOException)
        {
            CopyDirectory(source, target);
            Directory.Delete(source, recursive: true);
        }
    }

    private static void CopyDirectory(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (string file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(source, file);
            string destination = Path.Combine(target, relative);
            string? parent = Path.GetDirectoryName(destination);
            if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
            File.Copy(file, destination, overwrite: true);
        }
    }

    /// <summary>ZIP 的 Unix 权限位在高 16 位：<c>0xA000</c> 是符号链接。</summary>
    private static bool IsSymbolicLink(ZipArchiveEntry entry)
    {
        int unixMode = (entry.ExternalAttributes >> 16) & 0xF000;
        return unixMode == 0xA000;
    }
}
