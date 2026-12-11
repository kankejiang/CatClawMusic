using System.IO.Compression;
using System.Text;
using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Diagnostics;

namespace CatClawMusic.Data.Diagnostics;

/// <summary>本机滚动日志与诊断包。日志经过脱敏，导出包只含日志和系统摘要，不含数据库/音频。</summary>
public sealed class DiagnosticService : IDiagnosticService
{
    private readonly object _gate = new();
    private readonly IAppPaths _paths;
    private readonly DiagnosticRingBuffer _ring;

    /// <param name="paths">应用路径。</param>
    /// <param name="ring">最近日志环（崩溃/诊断包用）；默认按 <see cref="IAppPaths.LogsDirectory"/> 取进程级实例。</param>
    public DiagnosticService(IAppPaths paths, DiagnosticRingBuffer? ring = null)
    {
        _paths = paths;
        LogDirectory = ResolveLogDirectory(paths);

        // 受限用户配置（或沙箱）下目录可能不可写：环读取失败就退化成纯内存日志，
        // 不能因为「诊断日志」把整个设置页/DI 拖崩。
        DiagnosticRingBuffer? resolved = ring;
        if (resolved is null)
        {
            try { resolved = DiagnosticLogRing.ForDirectory(LogDirectory); }
            catch { resolved = new DiagnosticRingBuffer(); }
        }
        _ring = resolved;
    }

    /// <summary>优先应用数据目录下的 logs；不可写时回退系统临时目录。</summary>
    private static string ResolveLogDirectory(IAppPaths paths)
    {
        string preferred = Path.Combine(paths.DataDirectory, "logs");
        try
        {
            Directory.CreateDirectory(preferred);
            return preferred;
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }

        string fallback = Path.Combine(Path.GetTempPath(), "CatClawMusic", "logs");
        try
        {
            Directory.CreateDirectory(fallback);
            return fallback;
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }

        return preferred;
    }

    public string LogDirectory { get; }

    /// <summary>最近 N 行（旧→新），来自内存环；不读盘。默认 N=200。</summary>
    public IReadOnlyList<string> RecentLines(int limit = DiagnosticRingBuffer.DefaultCapacity) =>
        _ring.Recent(limit);

    public void Log(DiagnosticLevel level, string tag, string message)
    {
        try
        {
            var entry = new DiagnosticEntry(DateTimeOffset.Now, level, tag, DiagnosticLogRules.Sanitize(message));
            string line = DiagnosticLogRules.Format(entry);
            // 先入内存环再写盘：即使磁盘日志写失败，诊断包仍能带上最后 200 行。
            _ring.Append(line);
            string file = Path.Combine(LogDirectory, DiagnosticLogRules.FileName(entry.Time));
            lock (_gate)
            {
                RotateIfNeeded(file);
                File.AppendAllText(file, line + Environment.NewLine, Encoding.UTF8);
            }
        }
        catch (IOException)
        {
            // 日志失败不能影响播放。
        }
        catch (UnauthorizedAccessException)
        {
            // 同上。
        }
    }

    public async Task<string?> ExportAsync(CancellationToken ct = default)
    {
        try
        {
            string outDir = Path.Combine(_paths.DataDirectory, "diagnostics");
            Directory.CreateDirectory(outDir);
            string systemInfo = Path.Combine(LogDirectory, "system-info.txt");
            await File.WriteAllTextAsync(systemInfo, BuildSystemInfo(), Encoding.UTF8, ct).ConfigureAwait(false);

            string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            string zipPath = Path.Combine(outDir, $"catclaw-diagnostics-{stamp}.zip");
            if (File.Exists(zipPath)) File.Delete(zipPath);

            using var archive = new ZipArchive(File.Create(zipPath), ZipArchiveMode.Create);
            foreach (string file in Directory.EnumerateFiles(LogDirectory, "*.log").OrderBy(f => f))
            {
                ct.ThrowIfCancellationRequested();
                archive.CreateEntryFromFile(file, "logs/" + Path.GetFileName(file), CompressionLevel.Optimal);
            }
            archive.CreateEntryFromFile(systemInfo, "system-info.txt", CompressionLevel.Optimal);
            return zipPath;
        }
        catch (Exception) when (ct.IsCancellationRequested is false)
        {
            return null;
        }
    }

    private static void RotateIfNeeded(string file)
    {
        if (!File.Exists(file)) return;
        if (new FileInfo(file).Length < 4 * 1024 * 1024) return;
        string old = Path.ChangeExtension(file, ".1.log");
        if (File.Exists(old)) File.Delete(old);
        File.Move(file, old);
    }

    private static string BuildSystemInfo() =>
        "CatClawMusic Windows diagnostic package\n" +
        $"Generated: {DateTimeOffset.Now:O}\n" +
        $"OS: {Environment.OSVersion}\n" +
        $"Runtime: {Environment.Version}\n" +
        $"Machine: {Environment.MachineName}\n" +
        $"Processors: {Environment.ProcessorCount}\n" +
        $"AppData: {Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)}\n";
}
