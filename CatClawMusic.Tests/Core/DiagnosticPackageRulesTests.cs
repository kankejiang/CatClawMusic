using CatClawMusic.Core.Diagnostics;
using Xunit;

namespace CatClawMusic.Tests.Core;

/// <summary>
/// 诊断包纯规则：包文件名、轮转命名、大小/条数上限裁剪、系统摘要与清单排版。
/// 全部不碰文件系统与环境，时间/字段由参数传入。
/// </summary>
public sealed class DiagnosticPackageRulesTests
{
    // ---------- 文件名 / 轮转 ----------

    [Fact]
    public void PackageFileNameUsesTimestamp()
    {
        var time = new DateTimeOffset(2026, 11, 30, 1, 47, 55, TimeSpan.FromHours(8));
        Assert.Equal("diagnostics-20261130-014755.zip", DiagnosticPackageRules.PackageFileName(time));
    }

    [Theory]
    [InlineData("trace.log", 1, "trace.1.log")]
    [InlineData("trace.log", 2, "trace.2.log")]
    [InlineData("catclaw-20261130.log", 1, "catclaw-20261130.1.log")]
    [InlineData("trace", 1, "trace.1")]
    [InlineData("trace.log", 0, "trace.log")]
    [InlineData("trace.log", -1, "trace.log")]
    [InlineData("", 1, "")]
    public void RotatedFileNameFollowsAndroidConvention(string fileName, int index, string expected) =>
        Assert.Equal(expected, DiagnosticPackageRules.RotatedFileName(fileName, index));

    [Fact]
    public void RotationCandidatesHonourMaxFiles()
    {
        Assert.Equal(
            new[] { "trace.1.log", "trace.2.log", "trace.3.log" },
            DiagnosticPackageRules.RotationCandidates("trace.log"));
        Assert.Equal(
            new[] { "trace.1.log" },
            DiagnosticPackageRules.RotationCandidates("trace.log", 1));
        Assert.Empty(DiagnosticPackageRules.RotationCandidates("trace.log", 0));
        Assert.Empty(DiagnosticPackageRules.RotationCandidates("", 3));
    }

    [Theory]
    [InlineData(5L * 1024 * 1024, 5L * 1024 * 1024, true)] // 达到即轮转
    [InlineData(5L * 1024 * 1024 - 1, 5L * 1024 * 1024, false)]
    [InlineData(0, 5L * 1024 * 1024, false)]
    [InlineData(100, 0, false)] // 上限非正不轮转
    public void ShouldRotateAtLimit(long currentBytes, long limitBytes, bool expected) =>
        Assert.Equal(expected, DiagnosticPackageRules.ShouldRotate(currentBytes, limitBytes));

    // ---------- 字节数 / 截断 ----------

    [Fact]
    public void ByteCountUsesUtf8()
    {
        Assert.Equal(0, DiagnosticPackageRules.ByteCount(null));
        Assert.Equal(0, DiagnosticPackageRules.ByteCount(""));
        Assert.Equal(3, DiagnosticPackageRules.ByteCount("abc"));
        Assert.Equal(6, DiagnosticPackageRules.ByteCount("中文"));
        Assert.Equal(4, DiagnosticPackageRules.ByteCount("😀"));
    }

    [Fact]
    public void TruncateToBytesKeepsShortTextAndMarksLongText()
    {
        Assert.Equal("abc", DiagnosticPackageRules.TruncateToBytes("abc", 1024));

        string ascii = new string('a', 100);
        string cut = DiagnosticPackageRules.TruncateToBytes(ascii, 10);
        Assert.StartsWith("aaaaaaaaaa", cut);
        Assert.EndsWith(DiagnosticPackageRules.TruncatedMarker, cut);
    }

    [Fact]
    public void TruncateToBytesNeverSplitsCharactersOrSurrogates()
    {
        // 中文 3 字节：上限 4 只能放一个字
        string cjk = DiagnosticPackageRules.TruncateToBytes("中文中文", 4);
        Assert.StartsWith("中", cjk);
        Assert.DoesNotContain("文", cjk);
        Assert.EndsWith(DiagnosticPackageRules.TruncatedMarker, cjk);

        // 代理对 4 字节：上限 5 只能放一个 emoji，不能切半个
        string emoji = DiagnosticPackageRules.TruncateToBytes("😀😀", 5);
        Assert.StartsWith("😀", emoji);
        Assert.DoesNotContain("😀😀", emoji);
        Assert.Equal(2, "😀".Length); // 仍是一个完整代理对
    }

    // ---------- 收集裁剪 ----------

    private static DiagnosticFileCandidate Candidate(string name, string? text) =>
        new(name, text);

    [Fact]
    public void SelectFilesKeepsOrderAndComputesSizes()
    {
        DiagnosticFileSelection selection = DiagnosticPackageRules.SelectFiles(new[]
        {
            Candidate("trace.log", "abc"),
            Candidate("last-crash.log", "崩溃"),
            Candidate("missing.log", null), // 缺失不进口袋
        });

        Assert.Equal(new[] { "trace.log", "last-crash.log" },
            selection.Files.Select(file => file.Name));
        Assert.Equal(3, selection.Files[0].OriginalBytes);
        Assert.Equal(6, selection.Files[1].OriginalBytes);
        Assert.All(selection.Files, file => Assert.False(file.Truncated));
        Assert.Empty(selection.Skipped);
    }

    [Fact]
    public void SelectFilesTruncatesSingleFileAtLimit()
    {
        DiagnosticFileSelection selection = DiagnosticPackageRules.SelectFiles(
            new[] { Candidate("big.log", new string('x', 100)) },
            maxSingleBytes: 20);

        DiagnosticSelectedFile file = Assert.Single(selection.Files);
        Assert.True(file.Truncated);
        Assert.Equal(100, file.OriginalBytes);
        Assert.EndsWith(DiagnosticPackageRules.TruncatedMarker, file.Text);
    }

    [Fact]
    public void SelectFilesSkipsExcessFilesBeyondCountLimit()
    {
        DiagnosticFileSelection selection = DiagnosticPackageRules.SelectFiles(
            new[] { Candidate("a.log", "a"), Candidate("b.log", "b"), Candidate("c.log", "c") },
            maxFiles: 2);

        Assert.Equal(new[] { "a.log", "b.log" }, selection.Files.Select(file => file.Name));
        string skipped = Assert.Single(selection.Skipped);
        Assert.Contains("c.log", skipped);
        Assert.Contains("超过条目数上限", skipped);
    }

    [Fact]
    public void SelectFilesSkipsOversizedButStillTakesSmallerLaterFiles()
    {
        DiagnosticFileSelection selection = DiagnosticPackageRules.SelectFiles(
            new[]
            {
                Candidate("first.log", new string('a', 100)),
                Candidate("big.log", new string('b', 100)),
                Candidate("small.log", "ok"),
            },
            maxTotalBytes: 150);

        Assert.Equal(new[] { "first.log", "small.log" },
            selection.Files.Select(file => file.Name));
        string skipped = Assert.Single(selection.Skipped);
        Assert.Contains("big.log", skipped);
        Assert.Contains("超过总大小上限", skipped);
    }

    [Fact]
    public void SelectFilesIgnoresDuplicateNames()
    {
        DiagnosticFileSelection selection = DiagnosticPackageRules.SelectFiles(new[]
        {
            Candidate("trace.log", "first"),
            Candidate("TRACE.LOG", "second"),
        });

        DiagnosticSelectedFile file = Assert.Single(selection.Files);
        Assert.Equal("trace.log", file.Name);
        Assert.Equal("first", file.Text);
    }

    [Fact]
    public void SelectFilesHandlesEmptyInput()
    {
        Assert.Empty(DiagnosticPackageRules.SelectFiles(null).Files);
        Assert.Empty(DiagnosticPackageRules.SelectFiles(Array.Empty<DiagnosticFileCandidate>()).Files);
    }

    // ---------- 排版 ----------

    [Theory]
    [InlineData(0, "0 B")]
    [InlineData(512, "512 B")]
    [InlineData(1536, "1.5 KB")]
    [InlineData(1024 * 1024, "1.0 MB")]
    [InlineData(1024L * 1024 * 1024, "1.0 GB")]
    [InlineData(-10, "0 B")]
    public void FormatBytesIsHumanReadable(long bytes, string expected) =>
        Assert.Equal(expected, DiagnosticPackageRules.FormatBytes(bytes));

    [Fact]
    public void BuildSystemInfoUsesFixedFormat()
    {
        var info = new DiagnosticSystemInfo(
            AppVersion: "1.8.13",
            RuntimeVersion: "11.0.0",
            OsDescription: "Microsoft Windows 11",
            Architecture: "X64",
            ProcessorCount: 16,
            MemoryBytes: 1024L * 1024 * 1024,
            StartedAt: new DateTimeOffset(2026, 11, 30, 1, 0, 0, TimeSpan.FromHours(8)),
            GeneratedAt: new DateTimeOffset(2026, 11, 30, 1, 47, 55, TimeSpan.FromHours(8)),
            MachineName: "TEST-PC");

        string text = DiagnosticPackageRules.BuildSystemInfo(info);

        Assert.Contains("CatClawMusic Windows 诊断信息", text);
        Assert.Contains("生成时间: 2026-11-30 01:47:55 +08:00", text);
        Assert.Contains("应用版本: 1.8.13", text);
        Assert.Contains("运行时: 11.0.0", text);
        Assert.Contains("操作系统: Microsoft Windows 11", text);
        Assert.Contains("架构: X64", text);
        Assert.Contains("处理器数量: 16", text);
        Assert.Contains("可用内存: 1.0 GB", text);
        Assert.Contains("启动时间: 2026-11-30 01:00:00 +08:00", text);
        Assert.Contains("计算机名: TEST-PC", text);
    }

    [Fact]
    public void BuildSystemInfoMarksUnknownFields()
    {
        string text = DiagnosticPackageRules.BuildSystemInfo(null);

        Assert.Contains($"应用版本: {DiagnosticPackageRules.UnknownMarker}", text);
        Assert.Contains($"运行时: {DiagnosticPackageRules.UnknownMarker}", text);
        Assert.Contains($"处理器数量: {DiagnosticPackageRules.UnknownMarker}", text);
        Assert.Contains($"可用内存: {DiagnosticPackageRules.UnknownMarker}", text);
        Assert.Contains($"生成时间: {DiagnosticPackageRules.UnknownMarker}", text);
    }

    [Fact]
    public void BuildManifestListsItemsMissingAndSkipped()
    {
        string manifest = DiagnosticPackageRules.BuildManifest(
            new[]
            {
                new DiagnosticPackageItem("system-info.txt", 1024),
                new DiagnosticPackageItem("trace.log", 2048, Truncated: true),
            },
            missingEntries: new[] { "last-crash.log" },
            skippedEntries: new[] { "logs/huge.log（超过总大小上限）" },
            appVersion: "1.8.13",
            generatedAt: new DateTimeOffset(2026, 11, 30, 1, 47, 55, TimeSpan.FromHours(8)));

        Assert.Contains("CatClawMusic 诊断包清单", manifest);
        Assert.Contains("应用版本: 1.8.13", manifest);
        Assert.Contains("生成时间: 2026-11-30 01:47:55 +08:00", manifest);
        Assert.Contains("- system-info.txt (1.0 KB)", manifest);
        Assert.Contains("- trace.log (2.0 KB) [已截断]", manifest);
        Assert.Contains("- last-crash.log （无）", manifest);
        Assert.Contains("跳过:", manifest);
        Assert.Contains("- logs/huge.log（超过总大小上限）", manifest);
    }

    [Fact]
    public void BuildManifestHandlesEmptyItems()
    {
        string manifest = DiagnosticPackageRules.BuildManifest(null);

        Assert.Contains("- （无日志条目）", manifest);
        Assert.Contains($"应用版本: {DiagnosticPackageRules.UnknownMarker}", manifest);
    }
}
