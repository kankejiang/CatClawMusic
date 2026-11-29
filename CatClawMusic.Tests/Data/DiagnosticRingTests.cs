using System.IO.Compression;
using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Diagnostics;
using CatClawMusic.Data;
using CatClawMusic.Data.Diagnostics;
using Xunit;

namespace CatClawMusic.Tests.Data;

/// <summary>
/// 诊断日志环接线：DiagnosticService 每行日志同时进 DiagnosticRingBuffer（容量 200，旧→新），
/// DiagnosticPackageService 导出时附加 recent-log.txt（最近 200 行、脱敏后），空环不附加；
/// 默认（不注入 ring）按日志目录共享进程级环。
/// </summary>
public sealed class DiagnosticRingTests
{
    private sealed class Env : IDisposable
    {
        public Env(DiagnosticRingBuffer? ring = null)
        {
            Root = TestPaths.TempDirectory("diagnostic-ring");
            TempRoot = Path.Combine(Root, "temp");
            Directory.CreateDirectory(TempRoot);
            Paths = new AppPaths(Path.Combine(Root, "app"));
            Ring = ring ?? new DiagnosticRingBuffer();
            Diagnostics = new DiagnosticService(Paths, Ring);
            Service = new DiagnosticPackageService(
                Paths,
                () => FixedInfo(),
                TempRoot,
                ring: Ring);
        }

        public string Root { get; }

        public string TempRoot { get; }

        public AppPaths Paths { get; }

        public DiagnosticRingBuffer Ring { get; }

        public DiagnosticService Diagnostics { get; }

        public DiagnosticPackageService Service { get; }

        public void Dispose()
        {
            try { Directory.Delete(Root, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 临时目录清理失败不影响测试结论。
            }
        }
    }

    private static DiagnosticSystemInfo FixedInfo() => new(
        AppVersion: "9.9.9",
        RuntimeVersion: "11.0.0-test",
        OsDescription: "Windows 测试版",
        Architecture: "X64",
        ProcessorCount: 8,
        MemoryBytes: 8L * 1024 * 1024 * 1024,
        StartedAt: new DateTimeOffset(2026, 11, 30, 1, 0, 0, TimeSpan.Zero),
        GeneratedAt: new DateTimeOffset(2026, 11, 30, 1, 47, 55, TimeSpan.FromHours(8)),
        MachineName: "TEST-PC");

    private static string[] ReadLines(ZipArchive archive, string entryName)
    {
        ZipArchiveEntry entry = archive.GetEntry(entryName)
            ?? throw new InvalidOperationException("zip 缺条目: " + entryName);
        using Stream stream = entry.Open();
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd()
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.TrimEnd('\r'))
            .ToArray();
    }

    // ── 环本身 ──────────────────────────────────────────────────────────────

    [Fact]
    public void RingKeepsLastCapacityInOldToNewOrder()
    {
        using var env = new Env(new DiagnosticRingBuffer(capacity: 5));

        for (int index = 0; index < 7; index++)
            env.Diagnostics.Log(DiagnosticLevel.Info, "t", $"line-{index}");

        Assert.Equal(5, env.Ring.Count);
        string[] recent = env.Ring.Recent().ToArray();
        Assert.Equal(5, recent.Length);
        Assert.Contains("line-2", recent[0]);
        Assert.Contains("line-6", recent[^1]);
        Assert.DoesNotContain(recent, line => line.Contains("line-0", StringComparison.Ordinal));
        Assert.DoesNotContain(recent, line => line.Contains("line-1", StringComparison.Ordinal));
        Assert.Equal(3, env.Ring.Recent(3).Count);
        Assert.Contains("line-6", env.Ring.Recent(3)[^1]);
    }

    [Fact]
    public void DefaultCapacityKeepsTwoHundredLines()
    {
        using var env = new Env(new DiagnosticRingBuffer());

        for (int index = 0; index < 250; index++)
            env.Diagnostics.Log(DiagnosticLevel.Info, "t", $"line-{index}");

        Assert.Equal(DiagnosticRingBuffer.DefaultCapacity, env.Ring.Count);
        Assert.Equal(200, env.Ring.Count);
        IReadOnlyList<string> lines = env.Ring.Recent(200);
        Assert.Equal(200, lines.Count);
        Assert.Contains("line-50", lines[0]);
        Assert.Contains("line-249", lines[^1]);
        Assert.DoesNotContain(lines, line => line.Contains("line-49", StringComparison.Ordinal));
    }

    [Fact]
    public void DiagnosticServiceExposesRecentLines()
    {
        using var env = new Env(new DiagnosticRingBuffer(capacity: 10));

        env.Diagnostics.Log(DiagnosticLevel.Warn, "tag", "only-line");

        IReadOnlyList<string> lines = env.Diagnostics.RecentLines();
        Assert.Single(lines);
        Assert.Contains("[WARN]", lines[0]);
        Assert.Contains("[tag]", lines[0]);
        Assert.Contains("only-line", lines[0]);
    }

    [Fact]
    public void RingSurvivesConcurrentAppends()
    {
        var ring = new DiagnosticRingBuffer();
        Parallel.For(0, 1000, index => ring.Append("parallel-" + index));

        Assert.Equal(200, ring.Count);
        Assert.Equal(200, ring.Recent(200).Count);
    }

    [Fact]
    public void LogLinesAreSanitizedBeforeEnteringRing()
    {
        using var env = new Env(new DiagnosticRingBuffer());

        env.Diagnostics.Log(DiagnosticLevel.Info, "net", "Authorization: Bearer supersecrettoken");
        env.Diagnostics.Log(DiagnosticLevel.Info, "ai", "key sk-abcdefgh12345678");

        IReadOnlyList<string> lines = env.Ring.Recent();
        Assert.Contains(lines, line => line.Contains("Authorization: ***", StringComparison.Ordinal));
        Assert.Contains(lines, line => line.Contains("sk-***", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, line => line.Contains("supersecrettoken", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, line => line.Contains("abcdefgh12345678", StringComparison.Ordinal));
    }

    // ── 诊断包附加 recent-log.txt ───────────────────────────────────────────

    [Fact]
    public async Task PackageIncludesRecentLogWithLatestTwoHundredLines()
    {
        using var env = new Env(new DiagnosticRingBuffer());
        for (int index = 0; index < 250; index++)
            env.Diagnostics.Log(DiagnosticLevel.Info, "t", $"line-{index}");

        DiagnosticPackageResult result = await env.Service.ExportAsync();

        Assert.True(result.IsSuccess, result.Error);
        using var archive = ZipFile.OpenRead(result.ZipPath!);
        string[] recent = ReadLines(archive, DiagnosticLogRing.RecentLogEntryName);
        Assert.Equal(200, recent.Length);
        Assert.Contains("line-50", recent[0]);
        Assert.Contains("line-249", recent[^1]);
        Assert.DoesNotContain(recent, line => line.Contains("line-49", StringComparison.Ordinal));
        // 原有日志文件条目仍在（不改变 trace/日志行为）。
        Assert.Contains(archive.Entries, entry =>
            entry.FullName.StartsWith("logs/", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task PackageOmitsRecentLogWhenRingIsEmpty()
    {
        using var env = new Env(new DiagnosticRingBuffer());

        DiagnosticPackageResult result = await env.Service.ExportAsync();

        Assert.True(result.IsSuccess, result.Error);
        using var archive = ZipFile.OpenRead(result.ZipPath!);
        Assert.Null(archive.GetEntry(DiagnosticLogRing.RecentLogEntryName));
    }

    [Fact]
    public async Task PackageRecentLogEntriesAreSanitized()
    {
        using var env = new Env(new DiagnosticRingBuffer());
        env.Diagnostics.Log(DiagnosticLevel.Info, "net", "Authorization: Bearer topsecret123");

        DiagnosticPackageResult result = await env.Service.ExportAsync();

        using var archive = ZipFile.OpenRead(result.ZipPath!);
        string[] recent = ReadLines(archive, DiagnosticLogRing.RecentLogEntryName);
        Assert.Single(recent);
        Assert.Contains("Authorization: ***", recent[0]);
        Assert.DoesNotContain("topsecret123", recent[0], StringComparison.Ordinal);
    }

    [Fact]
    public async Task DefaultWiringSharesRingByLogsDirectory()
    {
        // 不注入 ring：DiagnosticService 按日志目录写进程级环，DiagnosticPackageService 按同目录读。
        string root = TestPaths.TempDirectory("diagnostic-default-ring");
        try
        {
            var paths = new AppPaths(Path.Combine(root, "app"));
            string tempRoot = Path.Combine(root, "temp");
            Directory.CreateDirectory(tempRoot);
            var diagnostics = new DiagnosticService(paths);
            var package = new DiagnosticPackageService(paths, () => FixedInfo(), tempRoot);

            diagnostics.Log(DiagnosticLevel.Info, "t", "shared-ring-line");
            DiagnosticPackageResult result = await package.ExportAsync();

            Assert.True(result.IsSuccess, result.Error);
            using var archive = ZipFile.OpenRead(result.ZipPath!);
            string[] recent = ReadLines(archive, DiagnosticLogRing.RecentLogEntryName);
            Assert.Contains(recent, line => line.Contains("shared-ring-line", StringComparison.Ordinal));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { /* 忽略 */ }
        }
    }

    [Fact]
    public async Task RecentLogDoesNotChangePackageEntryCountContract()
    {
        using var env = new Env(new DiagnosticRingBuffer());
        env.Diagnostics.Log(DiagnosticLevel.Info, "t", "hello");

        DiagnosticPackageResult result = await env.Service.ExportAsync();

        // 附加的 recent-log.txt 不占文件配额、不计入 EntryCount：清单 + 系统摘要 + 应用日志 = 3。
        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal(3, result.EntryCount);
        using var archive = ZipFile.OpenRead(result.ZipPath!);
        Assert.Contains(DiagnosticPackageRules.ManifestFileName, archive.Entries.Select(entry => entry.FullName));
        Assert.Contains(DiagnosticPackageRules.SystemInfoFileName, archive.Entries.Select(entry => entry.FullName));
        Assert.NotNull(archive.GetEntry(DiagnosticLogRing.RecentLogEntryName));
    }
}
