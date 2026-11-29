using System.IO.Compression;
using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Diagnostics;
using CatClawMusic.Data;
using CatClawMusic.Data.Diagnostics;
using Xunit;

namespace CatClawMusic.Tests.Data;

/// <summary>
/// 诊断包导出服务：真实临时目录 + 真实 DiagnosticService 写日志，验证 zip 存在、条目名、
/// 内容、缺失崩溃标注、截断/总大小上限、不可写目录失败、取消与不覆盖同名包。
/// </summary>
public sealed class DiagnosticPackageTests
{
    private sealed class Env : IDisposable
    {
        public Env()
        {
            Root = TestPaths.TempDirectory("diagnostics");
            TempRoot = Path.Combine(Root, "temp");
            Directory.CreateDirectory(TempRoot);
            Paths = new AppPaths(Path.Combine(Root, "app"));
            Diagnostics = new DiagnosticService(Paths);
        }

        public string Root { get; }

        public string TempRoot { get; }

        public AppPaths Paths { get; }

        public DiagnosticService Diagnostics { get; }

        public string LogFileName => Path.GetFileName(
            Directory.GetFiles(Paths.LogsDirectory, "*.log").OrderBy(path => path).First());

        public void WriteTrace(string text) =>
            File.WriteAllText(Path.Combine(TempRoot, DiagnosticPackageRules.TraceFileName), text);

        public void WriteCrash(string text) =>
            File.WriteAllText(Path.Combine(TempRoot, DiagnosticPackageRules.CrashFileName), text);

        public void Dispose()
        {
            try
            {
                Directory.Delete(Root, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 临时目录清理失败不影响测试结论
            }
        }
    }

    private static DiagnosticSystemInfo FixedInfo(DateTimeOffset? generatedAt = null) => new(
        AppVersion: "9.9.9",
        RuntimeVersion: "11.0.0-test",
        OsDescription: "Windows 测试版",
        Architecture: "X64",
        ProcessorCount: 8,
        MemoryBytes: 8L * 1024 * 1024 * 1024,
        StartedAt: new DateTimeOffset(2026, 11, 30, 1, 0, 0, TimeSpan.Zero),
        GeneratedAt: generatedAt ?? new DateTimeOffset(2026, 11, 30, 1, 47, 55, TimeSpan.FromHours(8)),
        MachineName: "TEST-PC");

    private static DiagnosticPackageService Service(
        Env env,
        int maxSingleFileBytes = DiagnosticPackageRules.MaxSingleFileBytes,
        long maxTotalBytes = DiagnosticPackageRules.MaxTotalBytes) =>
        new(env.Paths, () => FixedInfo(), env.TempRoot, maxSingleFileBytes, maxTotalBytes);

    private static string ReadEntry(ZipArchive archive, string name)
    {
        ZipArchiveEntry entry = archive.GetEntry(name)
            ?? throw new InvalidOperationException("zip 缺少条目: " + name);
        using Stream stream = entry.Open();
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    // ---------- 正常导出 ----------

    [Fact]
    public async Task ExportAsyncWritesTraceCrashLogsAndManifest()
    {
        using var env = new Env();
        env.Diagnostics.Log(DiagnosticLevel.Info, "test", "hello world");
        env.WriteTrace("boot step 1");
        env.WriteCrash("System.DivideByZeroException: boom");

        DiagnosticPackageResult result = await Service(env).ExportAsync();

        Assert.True(result.IsSuccess, result.Error);
        Assert.NotNull(result.ZipPath);
        Assert.True(File.Exists(result.ZipPath));
        Assert.Equal("diagnostics-20261130-014755.zip", Path.GetFileName(result.ZipPath!));
        Assert.True(result.CrashIncluded);
        Assert.Equal(5, result.EntryCount); // 清单 + 系统摘要 + trace + crash + 应用日志

        using var archive = ZipFile.OpenRead(result.ZipPath!);
        string logEntry = "logs/" + env.LogFileName;
        var names = archive.Entries.Select(entry => entry.FullName).ToHashSet(StringComparer.Ordinal);
        Assert.Contains(DiagnosticPackageRules.ManifestFileName, names);
        Assert.Contains(DiagnosticPackageRules.SystemInfoFileName, names);
        Assert.Contains("trace.log", names);
        Assert.Contains("last-crash.log", names);
        Assert.Contains(logEntry, names);

        string manifest = ReadEntry(archive, DiagnosticPackageRules.ManifestFileName);
        Assert.Contains("应用版本: 9.9.9", manifest);
        Assert.Contains("trace.log", manifest);
        Assert.DoesNotContain("- last-crash.log （无）", manifest);

        string systemInfo = ReadEntry(archive, DiagnosticPackageRules.SystemInfoFileName);
        Assert.Contains("应用版本: 9.9.9", systemInfo);
        Assert.Contains("可用内存: 8.0 GB", systemInfo);
        Assert.Contains("计算机名: TEST-PC", systemInfo);

        Assert.Equal("boot step 1", ReadEntry(archive, "trace.log"));
        Assert.Contains("boom", ReadEntry(archive, "last-crash.log"));
        Assert.Contains("hello world", ReadEntry(archive, logEntry));
    }

    [Fact]
    public async Task ExportAsyncIncludesRotatedTraceLogs()
    {
        using var env = new Env();
        env.WriteTrace("current");
        File.WriteAllText(Path.Combine(env.TempRoot, "trace.1.log"), "rotated-1");
        File.WriteAllText(Path.Combine(env.TempRoot, "trace.2.log"), "rotated-2");

        DiagnosticPackageResult result = await Service(env).ExportAsync();

        Assert.True(result.IsSuccess, result.Error);
        using var archive = ZipFile.OpenRead(result.ZipPath!);
        Assert.Equal("rotated-1", ReadEntry(archive, "trace.1.log"));
        Assert.Equal("rotated-2", ReadEntry(archive, "trace.2.log"));
        Assert.Null(archive.GetEntry("trace.3.log"));
    }

    // ---------- 缺失不失败 ----------

    [Fact]
    public async Task ExportAsyncMarksMissingCrashWithoutFailing()
    {
        using var env = new Env();
        env.WriteTrace("only trace");

        DiagnosticPackageResult result = await Service(env).ExportAsync();

        Assert.True(result.IsSuccess, result.Error);
        Assert.False(result.CrashIncluded);
        using var archive = ZipFile.OpenRead(result.ZipPath!);
        Assert.Null(archive.GetEntry("last-crash.log"));
        Assert.Contains(
            "- last-crash.log （无）",
            ReadEntry(archive, DiagnosticPackageRules.ManifestFileName));
    }

    [Fact]
    public async Task ExportAsyncSucceedsWithoutAnyLogs()
    {
        using var env = new Env(); // 不写任何日志（logs 目录为空、temp 目录为空）

        DiagnosticPackageResult result = await Service(env).ExportAsync();

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal(2, result.EntryCount); // 清单 + 系统摘要
        using var archive = ZipFile.OpenRead(result.ZipPath!);
        Assert.Equal(2, archive.Entries.Count);
        string manifest = ReadEntry(archive, DiagnosticPackageRules.ManifestFileName);
        Assert.Contains("- trace.log （无）", manifest);
        Assert.Contains("- last-crash.log （无）", manifest);
    }

    // ---------- 上限裁剪 ----------

    [Fact]
    public async Task ExportAsyncTruncatesOversizedFile()
    {
        using var env = new Env();
        env.WriteTrace(new string('a', 2_000));

        DiagnosticPackageResult result = await Service(env, maxSingleFileBytes: 512).ExportAsync();

        Assert.True(result.IsSuccess, result.Error);
        using var archive = ZipFile.OpenRead(result.ZipPath!);
        string trace = ReadEntry(archive, "trace.log");
        Assert.True(trace.Length < 2_000);
        Assert.EndsWith(DiagnosticPackageRules.TruncatedMarker, trace);
        Assert.Contains("[已截断]", ReadEntry(archive, DiagnosticPackageRules.ManifestFileName));
    }

    [Fact]
    public async Task ExportAsyncSkipsFilesBeyondTotalSizeLimit()
    {
        using var env = new Env();
        env.WriteTrace(new string('a', 100));
        env.WriteCrash(new string('b', 100));

        DiagnosticPackageResult result = await Service(env, maxTotalBytes: 150).ExportAsync();

        Assert.True(result.IsSuccess, result.Error);
        Assert.False(result.CrashIncluded); // crash 存在但被上限跳过
        using var archive = ZipFile.OpenRead(result.ZipPath!);
        Assert.NotNull(archive.GetEntry("trace.log"));
        Assert.Null(archive.GetEntry("last-crash.log"));
        string manifest = ReadEntry(archive, DiagnosticPackageRules.ManifestFileName);
        Assert.Contains("跳过:", manifest);
        Assert.Contains("超过总大小上限", manifest);
    }

    // ---------- 失败 / 取消 / 不覆盖 ----------

    [Fact]
    public async Task ExportAsyncFailsGracefullyWhenOutputDirectoryIsUnusable()
    {
        using var env = new Env();
        string blocked = Path.Combine(env.Root, "blocked");
        File.WriteAllText(blocked, "not a directory"); // DataDirectory 指向文件 → 建目录失败

        var service = new DiagnosticPackageService(
            new FakePaths(blocked),
            () => FixedInfo(),
            env.TempRoot);

        DiagnosticPackageResult result = await service.ExportAsync();

        Assert.False(result.IsSuccess);
        Assert.Null(result.ZipPath);
        Assert.Contains("导出诊断包失败", result.Error!);
    }

    [Fact]
    public async Task ExportAsyncPropagatesCallerCancellation()
    {
        using var env = new Env();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => Service(env).ExportAsync(cts.Token));
    }

    [Fact]
    public async Task ExportAsyncDoesNotOverwriteExistingPackage()
    {
        using var env = new Env();
        env.WriteTrace("trace");
        DiagnosticPackageService service = Service(env);

        DiagnosticPackageResult first = await service.ExportAsync();
        DiagnosticPackageResult second = await service.ExportAsync();

        Assert.True(first.IsSuccess, first.Error);
        Assert.True(second.IsSuccess, second.Error);
        Assert.NotEqual(first.ZipPath, second.ZipPath);
        Assert.True(File.Exists(first.ZipPath));
        Assert.True(File.Exists(second.ZipPath));
        Assert.Contains("-2.zip", Path.GetFileName(second.ZipPath!));
    }

    /// <summary>只用于失败路径的假 IAppPaths：DataDirectory 指向一个普通文件。</summary>
    private sealed class FakePaths(string dataDirectory) : IAppPaths
    {
        public string DataDirectory => dataDirectory;

        public string DatabasePath => Path.Combine(dataDirectory, "catclaw.db");

        public string CoversDirectory => Path.Combine(dataDirectory, "covers");

        public string SettingsPath => Path.Combine(dataDirectory, "settings.json");

        public string LogsDirectory => Path.Combine(dataDirectory, "logs");
    }
}
