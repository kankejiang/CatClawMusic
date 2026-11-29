using CatClawMusic.Core.Library;
using Xunit;

namespace CatClawMusic.Tests.Core;

/// <summary>扫描入库纯规则（Android MediaScanRules 的桌面子集）：归一/扩展名/过期判定/文件名拆分。</summary>
public class MediaScanRulesTests
{
    [Theory]
    [InlineData("Artist", "Artist")]
    [InlineData("  Artist  ", "Artist")]
    [InlineData(null, MediaScanRules.UnknownArtist)]
    [InlineData("", MediaScanRules.UnknownArtist)]
    [InlineData("   ", MediaScanRules.UnknownArtist)]
    [InlineData("<unknown>", MediaScanRules.UnknownArtist)]
    [InlineData("<UNKNOWN>", MediaScanRules.UnknownArtist)]
    public void NormalizeArtistFallsBackToUnknown(string? raw, string expected)
    {
        Assert.Equal(expected, MediaScanRules.NormalizeArtist(raw));
    }

    [Theory]
    [InlineData("a.mp3", true)]
    [InlineData("A.FLAC", true)]
    [InlineData("dir/a.opus", true)]
    [InlineData(@"C:\Music\a.ape", true)]
    [InlineData("a.txt", false)]
    [InlineData("a.", false)]
    [InlineData("noext", false)]
    [InlineData("", false)]
    public void IsAudioFileChecksExtension(string path, bool expected)
    {
        Assert.Equal(expected, MediaScanRules.IsAudioFile(path));
    }

    [Fact]
    public void DurationConvertsMillisecondsToSeconds()
    {
        Assert.Equal(260, MediaScanRules.DurationSeconds(260_000));
        Assert.Equal(0, MediaScanRules.DurationSeconds(-1));
        Assert.Equal(0, MediaScanRules.DurationSeconds(999));
    }

    [Fact]
    public void BitrateConvertsBpsToKbps()
    {
        Assert.Equal(320, MediaScanRules.BitrateKbps(320_000));
        Assert.Equal(0, MediaScanRules.BitrateKbps(0));
        Assert.Equal(0, MediaScanRules.BitrateKbps(-10));
    }

    [Theory]
    [InlineData("Artist - Title", "Artist", "Title")]
    [InlineData("  A – B  ", "A", "B")]
    [InlineData("A—B", "A", "B")]
    public void SplitsArtistAndTitle(string raw, string artist, string title)
    {
        (string Artist, string Title)? split = MediaScanRules.SplitArtistAndTitle(raw);
        Assert.NotNull(split);
        Assert.Equal(artist, split!.Value.Artist);
        Assert.Equal(title, split.Value.Title);
    }

    [Theory]
    [InlineData("Just A Title")]
    [InlineData("- Leading separator")]
    [InlineData("Too Long Artist ----------------------------------------------------------------- - Title")]
    public void DoesNotSplitNonMatchingTitles(string raw)
    {
        Assert.Null(MediaScanRules.SplitArtistAndTitle(raw));
    }

    [Fact]
    public void TitleFromFileNameDropsExtension()
    {
        Assert.Equal("Artist - Title", MediaScanRules.TitleFromFileName(@"C:\Music\Artist - Title.mp3"));
        Assert.Equal("Title", MediaScanRules.TitleFromFileName("Title.flac"));
        Assert.Equal("noext", MediaScanRules.TitleFromFileName("noext"));
    }

    [Fact]
    public void StalePathsIsConservativeWhenNothingScanned()
    {
        var existing = new[] { "/a/1.mp3", "/a/2.mp3" };
        var seen = new HashSet<string>();

        Assert.Empty(MediaScanRules.StalePaths(existing, seen, scannedAny: false));
        Assert.Equal(2, MediaScanRules.StalePaths(existing, seen, scannedAny: true).Count);
    }

    [Fact]
    public void StalePathsUnderRootsOnlyTouchesScannedRoots()
    {
        var existing = new[] { @"C:\A\1.mp3", @"C:\B\2.mp3" };
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // root B 没有完整枚举（离线）→ 只判 C:\A 下的缺失文件。
        IReadOnlyList<string> stale = MediaScanRules.StalePathsUnderRoots(
            existing, seen, new[] { @"C:\A" });

        Assert.Single(stale);
        Assert.Equal(@"C:\A\1.mp3", stale[0]);
    }

    [Fact]
    public void StalePathsUnderRootsKeepsSeenFiles()
    {
        var existing = new[] { @"C:\A\1.mp3", @"C:\A\2.mp3" };
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { @"C:\A\1.mp3" };

        IReadOnlyList<string> stale = MediaScanRules.StalePathsUnderRoots(
            existing, seen, new[] { @"C:\A" });

        Assert.Single(stale);
        Assert.Equal(@"C:\A\2.mp3", stale[0]);
    }

    [Fact]
    public void NoScannedRootsDeletesNothing()
    {
        var existing = new[] { @"C:\A\1.mp3" };
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        Assert.Empty(MediaScanRules.StalePathsUnderRoots(existing, seen, Array.Empty<string>()));
    }
}
