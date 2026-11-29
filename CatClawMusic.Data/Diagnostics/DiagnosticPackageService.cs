using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Diagnostics;

namespace CatClawMusic.Data.Diagnostics;

/// <summary>
/// 一键导出诊断包（介绍见 <see cref="IDiagnosticPackageService"/>）。
///
/// 收集范围（先确认过写入方）：
/// - <c>%TEMP%\CatClawMusic\trace.log</c> + <c>trace.1..3.log</c>：WinUI 启动追踪（App.Trace）；
/// - <c>%TEMP%\CatClawMusic\last-crash.log</c>：WinUI 崩溃处理写下的最近一次崩溃；
/// - <c>{IAppPaths.LogsDirectory}\*.log</c>：<see cref="DiagnosticService"/> 的应用日志（含其 .1.log 轮转）；
/// - <c>recent-log.txt</c>：<see cref="DiagnosticService"/> 内存环里的最近 200 行（崩溃时最有用，
///   从 <see cref="DiagnosticLogRing"/> 按日志目录取；为空则不加该条目）；
/// - <c>system-info.txt</c> 与 <c>diagnostics-manifest.txt</c>：本服务生成。
///
/// 失败收敛成 <see cref="DiagnosticPackageResult.Error"/>（不抛）；取消按 .NET 约定上抛；
/// 崩溃日志/日志目录缺失都不算失败，清单里标「（无）」。zip 用 BCL 的
/// <see cref="ZipArchive"/>，不引第三方包。
/// </summary>
public sealed class DiagnosticPackageService : IDiagnosticPackageService
{
    private readonly IAppPaths _paths;
    private readonly Func<DiagnosticSystemInfo> _infoProvider;
    private readonly string _tempDirectory;
    private readonly int _maxSingleFileBytes;
    private readonly long _maxTotalBytes;
    private readonly DiagnosticRingBuffer? _ring;

    /// <param name="paths">应用路径（用 <see cref="IAppPaths.DataDirectory"/> 与 <see cref="IAppPaths.LogsDirectory"/>）。</param>
    /// <param name="systemInfoProvider">系统摘要来源；测试可注入固定值。默认读程序集/运行环境。</param>
    /// <param name="tempDirectory">trace/崩溃日志所在目录；默认 <c>%TEMP%\CatClawMusic</c>。</param>
    /// <param name="ring">最近日志环；默认按 <see cref="IAppPaths.LogsDirectory"/> 取 DiagnosticService 的进程级实例。</param>
    public DiagnosticPackageService(
        IAppPaths paths,
        Func<DiagnosticSystemInfo>? systemInfoProvider = null,
        string? tempDirectory = null,
        int maxSingleFileBytes = DiagnosticPackageRules.MaxSingleFileBytes,
        long maxTotalBytes = DiagnosticPackageRules.MaxTotalBytes,
        DiagnosticRingBuffer? ring = null)
    {
        _paths = paths ?? throw new ArgumentNullException(nameof(paths));
        _infoProvider = systemInfoProvider ?? CollectEnvironmentInfo;
        _tempDirectory = string.IsNullOrWhiteSpace(tempDirectory)
            ? Path.Combine(Path.GetTempPath(), "CatClawMusic")
            : tempDirectory;
        _maxSingleFileBytes = maxSingleFileBytes;
        _maxTotalBytes = maxTotalBytes;
        _ring = ring;
    }

    /// <inheritdoc />
    public async Task<DiagnosticPackageResult> ExportAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        string outputDirectory = Path.Combine(_paths.DataDirectory, "diagnostics");
        string? zipPath = null;

        try
        {
            Directory.CreateDirectory(outputDirectory);

            DiagnosticSystemInfo info = _infoProvider() ?? new DiagnosticSystemInfo();
            DateTimeOffset generatedAt = info.GeneratedAt ?? DateTimeOffset.Now;
            string systemInfoText = DiagnosticPackageRules.BuildSystemInfo(info);

            var candidates = new List<DiagnosticFileCandidate>();
            var missing = new List<string>();
            var notes = new List<string>();

            // 1) 启动追踪日志：当前 + 轮转（trace.1.log ...）
            string tracePath = Path.Combine(_tempDirectory, DiagnosticPackageRules.TraceFileName);
            if (File.Exists(tracePath))
            {
                AddCandidate(candidates, tracePath, DiagnosticPackageRules.TraceFileName);
            }
            else
            {
                missing.Add(DiagnosticPackageRules.TraceFileName);
            }
            foreach (string rotated in DiagnosticPackageRules.RotationCandidates(
                         DiagnosticPackageRules.TraceFileName))
            {
                AddCandidate(candidates, Path.Combine(_tempDirectory, rotated), rotated);
            }

            // 2) 最近一次崩溃：缺失不失败，清单标「无」
            string crashPath = Path.Combine(_tempDirectory, DiagnosticPackageRules.CrashFileName);
            bool crashExists = File.Exists(crashPath);
            if (crashExists)
            {
                AddCandidate(candidates, crashPath, DiagnosticPackageRules.CrashFileName);
            }
            else
            {
                missing.Add(DiagnosticPackageRules.CrashFileName);
            }

            // 3) 应用日志目录（DiagnosticService 写的 catclaw-*.log）
            string logsDirectory = _paths.LogsDirectory;
            if (Directory.Exists(logsDirectory))
            {
                List<string> logFiles;
                try
                {
                    logFiles = Directory
                        .EnumerateFiles(logsDirectory, "*.log")
                        .OrderBy(file => Path.GetFileName(file), StringComparer.OrdinalIgnoreCase)
                        .ToList();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    logFiles = new List<string>();
                    notes.Add($"logs（无法读取：{ex.Message}）");
                }

                foreach (string file in logFiles)
                {
                    AddCandidate(candidates, file, "logs/" + Path.GetFileName(file));
                }
            }

            ct.ThrowIfCancellationRequested();

            // 4) 最近 200 行内存日志（DiagnosticService 的 DiagnosticRingBuffer）：
            //    作为附加条目写进 zip；不占文件配额、不计入 EntryCount，空环则不加。
            IReadOnlyList<string> recentLines = (_ring ?? DiagnosticLogRing.ForDirectory(_paths.LogsDirectory))
                .Recent(DiagnosticLogRing.Capacity);
            string recentLogText = recentLines.Count == 0
                ? ""
                : string.Join(Environment.NewLine, recentLines) + Environment.NewLine;

            DiagnosticFileSelection selection = DiagnosticPackageRules.SelectFiles(
                candidates,
                _maxSingleFileBytes,
                _maxTotalBytes);

            var items = new List<DiagnosticPackageItem>(selection.Files.Count + 1)
            {
                new(DiagnosticPackageRules.SystemInfoFileName,
                    DiagnosticPackageRules.ByteCount(systemInfoText)),
            };
            foreach (DiagnosticSelectedFile file in selection.Files)
            {
                items.Add(new DiagnosticPackageItem(
                    file.Name,
                    DiagnosticPackageRules.ByteCount(file.Text),
                    file.Truncated));
            }

            var skipped = new List<string>(selection.Skipped);
            skipped.AddRange(notes);

            string manifestText = DiagnosticPackageRules.BuildManifest(
                items,
                missing,
                skipped,
                info.AppVersion,
                generatedAt);

            zipPath = CreateUniquePath(outputDirectory, generatedAt);

            using (var archive = new ZipArchive(File.Create(zipPath), ZipArchiveMode.Create))
            {
                WriteEntry(archive, DiagnosticPackageRules.ManifestFileName, manifestText);
                WriteEntry(archive, DiagnosticPackageRules.SystemInfoFileName, systemInfoText);

                foreach (DiagnosticSelectedFile file in selection.Files)
                {
                    ct.ThrowIfCancellationRequested();
                    WriteEntry(archive, file.Name, file.Text);
                }

                if (recentLogText.Length > 0)
                    WriteEntry(archive, DiagnosticLogRing.RecentLogEntryName, recentLogText);
            }

            bool crashIncluded = crashExists &&
                                 selection.Files.Any(file =>
                                     string.Equals(
                                         file.Name,
                                         DiagnosticPackageRules.CrashFileName,
                                         StringComparison.OrdinalIgnoreCase));

            long totalBytes = items.Sum(item => item.SizeBytes) +
                              DiagnosticPackageRules.ByteCount(manifestText);

            return DiagnosticPackageResult.Ok(
                zipPath,
                entryCount: items.Count + 1, // 清单自身也算一条
                totalBytes,
                crashIncluded);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            TryDelete(zipPath);
            throw;
        }
        catch (Exception ex)
        {
            TryDelete(zipPath);
            return DiagnosticPackageResult.Fail("导出诊断包失败: " + ex.Message);
        }
    }

    /// <summary>读一个日志文件作为候选；缺失/读不到就跳过（清单另行标注）。</summary>
    private static void AddCandidate(
        List<DiagnosticFileCandidate> candidates,
        string path,
        string entryName)
    {
        if (!File.Exists(path)) return;
        try
        {
            string text = ReadAllTextShared(path);
            candidates.Add(new DiagnosticFileCandidate(entryName, text));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 被占用/无权限：跳过，不影响其它日志
        }
    }

    /// <summary>
    /// 共享读（日志可能正被追加写）：允许 ReadWrite/Delete 共享，UTF-8 容错解码。
    /// </summary>
    private static string ReadAllTextShared(string path)
    {
        using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(
            stream,
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: false),
            detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    private static void WriteEntry(ZipArchive archive, string entryName, string text)
    {
        ZipArchiveEntry entry = archive.CreateEntry(entryName, CompressionLevel.Optimal);
        using Stream stream = entry.Open();
        using var writer = new StreamWriter(
            stream,
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        writer.Write(text);
    }

    /// <summary>同一秒内多次导出也不覆盖：<c>name.zip</c> / <c>name-2.zip</c> / <c>name-3.zip</c>…</summary>
    private static string CreateUniquePath(string directory, DateTimeOffset time)
    {
        string baseName = DiagnosticPackageRules.PackageFileName(time);
        string path = Path.Combine(directory, baseName);
        if (!File.Exists(path)) return path;

        string stem = Path.GetFileNameWithoutExtension(baseName);
        for (int i = 2; i < 100; i++)
        {
            path = Path.Combine(directory, $"{stem}-{i}.zip");
            if (!File.Exists(path)) return path;
        }
        return Path.Combine(directory, $"{stem}-{Guid.NewGuid():N}.zip");
    }

    private static void TryDelete(string? path)
    {
        if (string.IsNullOrEmpty(path)) return;
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 清理失败不掩盖原始错误
        }
    }

    /// <summary>默认系统摘要：读程序集版本与运行环境（Core 规则只排版，环境读取在 Data）。</summary>
    private static DiagnosticSystemInfo CollectEnvironmentInfo()
    {
        DateTimeOffset? startedAt = null;
        try
        {
            using Process process = Process.GetCurrentProcess();
            startedAt = new DateTimeOffset(process.StartTime);
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or System.ComponentModel.Win32Exception)
        {
            // 拿不到启动时间就算了
        }

        long memoryBytes = 0;
        try
        {
            memoryBytes = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
        }
        catch (InvalidOperationException)
        {
            // 同上
        }

        return new DiagnosticSystemInfo(
            AppVersion: CurrentAppVersion(),
            RuntimeVersion: Environment.Version.ToString(),
            OsDescription: RuntimeInformation.OSDescription,
            Architecture: RuntimeInformation.ProcessArchitecture.ToString(),
            ProcessorCount: Environment.ProcessorCount,
            MemoryBytes: memoryBytes,
            StartedAt: startedAt,
            GeneratedAt: DateTimeOffset.Now,
            MachineName: Environment.MachineName);
    }

    /// <summary>应用版本（入口程序集三段式；测试宿主回落到本程序集）。</summary>
    private static string CurrentAppVersion()
    {
        Assembly?[] assemblies = { Assembly.GetEntryAssembly(), typeof(DiagnosticPackageService).Assembly };
        foreach (Assembly? assembly in assemblies)
        {
            if (assembly is null) continue;
            string name = assembly.GetName().Name ?? "";
            if (name.Contains("testhost", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("vstest", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            Version? version = assembly.GetName().Version;
            if (version is null) continue;
            return $"{version.Major}.{Math.Max(0, version.Minor)}.{Math.Max(0, version.Build)}";
        }
        return "0.0.0";
    }
}
