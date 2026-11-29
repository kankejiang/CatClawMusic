using System.Text;
using CatClawMusic.Core.Library;
using Xunit;

namespace CatClawMusic.Tests.Core;

/// <summary>
/// 远程曲元数据回填规则：缺字段判定、占位词不覆盖真值、头/尾窗口取值、音频头识别、进度节流。
/// </summary>
public sealed class MetadataBackfillRulesTests
{
    // ---------- 常量 ----------

    [Fact]
    public void ConstantsMatchAndroid()
    {
        Assert.Equal(256 * 1024, MetadataBackfillRules.TagHeadBytes);
        Assert.Equal(2 * 1024 * 1024, MetadataBackfillRules.TagHeadLargeBytes);
        Assert.Equal(8 * 1024 * 1024, MetadataBackfillRules.TagTailBytes);
        Assert.Equal(4, MetadataBackfillRules.Workers);
        Assert.Equal(50, MetadataBackfillRules.PersistBatch);
    }

    // ---------- 缺字段判定 ----------

    [Theory]
    [InlineData(0, 0, true)]
    [InlineData(0, 5, true)]
    [InlineData(-3, 5, true)]
    [InlineData(10, 0, true)]
    [InlineData(10, 5, false)]
    public void NeedsBackfillMatchesDurationOrArtistQuery(int durationSeconds, int artistId, bool expected) =>
        Assert.Equal(expected, MetadataBackfillRules.NeedsBackfill(durationSeconds, artistId));

    [Fact]
    public void HasUsefulRejectsEmptyAndPlaceholders()
    {
        Assert.False(MetadataBackfillRules.HasUseful(null));
        Assert.False(MetadataBackfillRules.HasUseful(AudioTagSnapshot.Empty));
        Assert.False(MetadataBackfillRules.HasUseful(new AudioTagSnapshot(Artist: "未知艺术家")));
        Assert.False(MetadataBackfillRules.HasUseful(new AudioTagSnapshot(Album: "未知专辑")));
        Assert.False(MetadataBackfillRules.HasUseful(new AudioTagSnapshot(Artist: "   ", Album: "  ")));

        Assert.True(MetadataBackfillRules.HasUseful(new AudioTagSnapshot(Artist: "周杰伦")));
        Assert.True(MetadataBackfillRules.HasUseful(new AudioTagSnapshot(Album: "范特西")));
        Assert.True(MetadataBackfillRules.HasUseful(new AudioTagSnapshot(DurationMs: 1)));
    }

    // ---------- 头部/尾部窗口 ----------

    [Theory]
    [InlineData("song.flac", true)]
    [InlineData("SONG.FLAC", true)]
    [InlineData("song.ape", true)]
    [InlineData("song.wav", true)]
    [InlineData("song.aiff", true)]
    [InlineData("song.aif", true)]
    [InlineData("song.dsf", true)]
    [InlineData("song.wv", true)]
    [InlineData("song.mp3", false)]
    [InlineData("song.m4a", false)]
    [InlineData("https://host/a/Song.FLAC?sign=1", true)]
    [InlineData(null, false)]
    public void MayHaveLargeTagHeaderByExtension(string? pathOrUrl, bool expected) =>
        Assert.Equal(expected, MetadataBackfillRules.MayHaveLargeTagHeader(pathOrUrl));

    [Theory]
    [InlineData("song.m4a", true)]
    [InlineData("song.MP4", true)]
    [InlineData("song.m4b", true)]
    [InlineData("song.flac", false)]
    [InlineData("song.mp3", false)]
    [InlineData("https://host/a/song.M4A?x=1", true)]
    public void MayHaveMoovAtTailForMp4Family(string? pathOrUrl, bool expected) =>
        Assert.Equal(expected, MetadataBackfillRules.MayHaveMoovAtTail(pathOrUrl));

    [Fact]
    public void HeadSizesRetriesLargeHeadOnlyForKnownContainers()
    {
        Assert.Equal(
            new[] { MetadataBackfillRules.TagHeadBytes, MetadataBackfillRules.TagHeadLargeBytes },
            MetadataBackfillRules.HeadSizes("song.flac"));
        Assert.Equal(
            new[] { MetadataBackfillRules.TagHeadBytes },
            MetadataBackfillRules.HeadSizes("song.mp3"));
        Assert.Equal(
            new[] { MetadataBackfillRules.TagHeadBytes },
            MetadataBackfillRules.HeadSizes("song.m4a")); // moov 走尾窗口，不加大头
        Assert.Equal(
            new[] { MetadataBackfillRules.TagHeadBytes },
            MetadataBackfillRules.HeadSizes(null));
    }

    [Theory]
    [InlineData(0L, 0L)]
    [InlineData(-1L, 0L)]
    [InlineData(1024L * 1024, 1024L * 1024)]
    [InlineData(100L * 1024 * 1024, 8L * 1024 * 1024)]
    [InlineData(8L * 1024 * 1024, 8L * 1024 * 1024)]
    public void TailBytesCapsAtEightMegabytes(long fileSize, long expected) =>
        Assert.Equal(expected, MetadataBackfillRules.TailBytes(fileSize));

    // ---------- 音频头识别 ----------

    private static byte[] WithAscii(string ascii, int offset = 0, int totalLength = 16)
    {
        byte[] bytes = new byte[totalLength];
        Encoding.ASCII.GetBytes(ascii).CopyTo(bytes, offset);
        return bytes;
    }

    private static byte[] WithAsciiAt(params (int Offset, string Text)[] parts)
    {
        byte[] bytes = new byte[16];
        foreach ((int offset, string text) in parts)
        {
            Encoding.ASCII.GetBytes(text).CopyTo(bytes, offset);
        }
        return bytes;
    }

    [Fact]
    public void LooksLikeAudioRecognisesKnownHeaders()
    {
        Assert.True(MetadataBackfillRules.LooksLikeAudio(WithAscii("ID3")));
        Assert.True(MetadataBackfillRules.LooksLikeAudio(WithAscii("fLaC")));
        Assert.True(MetadataBackfillRules.LooksLikeAudio(WithAscii("OggS")));
        Assert.True(MetadataBackfillRules.LooksLikeAudio(WithAscii("ftyp", offset: 4)));
        Assert.True(MetadataBackfillRules.LooksLikeAudio(WithAsciiAt((0, "RIFF"), (8, "WAVE"))));
        Assert.True(MetadataBackfillRules.LooksLikeAudio(WithAscii("MAC ")));
        Assert.True(MetadataBackfillRules.LooksLikeAudio(WithAscii("wvpk")));
        Assert.True(MetadataBackfillRules.LooksLikeAudio(WithAsciiAt((0, "FORM"), (8, "AIFF"))));
        Assert.True(MetadataBackfillRules.LooksLikeAudio(WithAscii("DSD ")));
        Assert.True(MetadataBackfillRules.LooksLikeAudio(WithAscii("MPCK")));

        // MP3 裸帧同步 0xFF 0xEx
        Assert.True(MetadataBackfillRules.LooksLikeAudio(new byte[] { 0xFF, 0xFB, 0x90, 0x64, 0, 0, 0, 0 }));
    }

    [Fact]
    public void LooksLikeAudioRejectsGarbageAndShortInput()
    {
        Assert.False(MetadataBackfillRules.LooksLikeAudio(Array.Empty<byte>()));
        Assert.False(MetadataBackfillRules.LooksLikeAudio(new byte[] { (byte)'I', (byte)'D', (byte)'3' })); // 不足 4 字节
        Assert.False(MetadataBackfillRules.LooksLikeAudio(WithAscii("hello world")));
        Assert.False(MetadataBackfillRules.LooksLikeAudio(new byte[] { 0x00, 0xFF, 0x00, 0x00 }));
    }

    // ---------- 标签合并 ----------

    [Fact]
    public void MergeOverridesWithRealValues()
    {
        var current = new AudioTagSnapshot(
            Title: "旧标题", Artist: "旧艺人", Album: "旧专辑",
            DurationMs: 0, BitrateKbps: 0, Year: 0, TrackNumber: 0, Genre: "");
        var fetched = new AudioTagSnapshot(
            Title: "新标题", Artist: "新艺人", Album: "新专辑",
            DurationMs: 215_000, BitrateKbps: 320, Year: 2020, TrackNumber: 3, Genre: "Pop");

        AudioTagSnapshot merged = MetadataBackfillRules.Merge(current, fetched);

        Assert.Equal("新标题", merged.Title);
        Assert.Equal("新艺人", merged.Artist);
        Assert.Equal("新专辑", merged.Album);
        Assert.Equal(215_000, merged.DurationMs);
        Assert.Equal(320, merged.BitrateKbps);
        Assert.Equal(2020, merged.Year);
        Assert.Equal(3, merged.TrackNumber);
        Assert.Equal("Pop", merged.Genre);
    }

    [Fact]
    public void MergeKeepsCurrentWhenFetchedIsPlaceholderOrZero()
    {
        var current = new AudioTagSnapshot(
            Title: "标题", Artist: "真艺人", Album: "真专辑",
            DurationMs: 1000, BitrateKbps: 128, Year: 2019, TrackNumber: 1, Genre: "Rock");
        var fetched = new AudioTagSnapshot(
            Title: "标题", Artist: "未知艺术家", Album: "未知专辑",
            DurationMs: 0, BitrateKbps: 0, Year: 0, TrackNumber: 0, Genre: "Rock");

        AudioTagSnapshot merged = MetadataBackfillRules.Merge(current, fetched);

        Assert.Equal("标题", merged.Title);
        Assert.Equal("真艺人", merged.Artist);
        Assert.Equal("真专辑", merged.Album);
        Assert.Equal(1000, merged.DurationMs);
        Assert.Equal(128, merged.BitrateKbps);
        Assert.Equal(2019, merged.Year);
        Assert.Equal(1, merged.TrackNumber);
    }

    [Fact]
    public void MergeClearsGenreUnconditionally()
    {
        // 类型列是无条件赋值：没解到就清掉（C# 一直如此，测试钉住防“顺手修成保留”）
        var current = new AudioTagSnapshot(Genre: "Rock");
        var fetched = new AudioTagSnapshot(Genre: "");

        Assert.Equal("", MetadataBackfillRules.Merge(current, fetched).Genre);
        Assert.Equal("", MetadataBackfillRules.Merge(current, null).Genre);
    }

    [Fact]
    public void MergeKeepsCurrentTitleWhenFetchedEmpty()
    {
        var current = new AudioTagSnapshot(Title: "原标题");
        Assert.Equal("原标题", MetadataBackfillRules.Merge(current, AudioTagSnapshot.Empty).Title);
        Assert.Equal("原标题", MetadataBackfillRules.Merge(current, new AudioTagSnapshot(Title: "   ")).Title);
    }

    [Fact]
    public void MergeDecodesPercentEncodedTitleForWebDav()
    {
        var current = new AudioTagSnapshot(Title: "旧");

        Assert.Equal(
            "Song Name",
            MetadataBackfillRules.Merge(current, new AudioTagSnapshot(Title: "Song%20Name"), decodeTitle: true).Title);

        // '+' 不能被解成空格（URLDecoder 的坑）
        Assert.Equal(
            "Asia++",
            MetadataBackfillRules.Merge(current, new AudioTagSnapshot(Title: "Asia%2B%2B"), decodeTitle: true).Title);

        // decodeTitle=false 时保留原样（SMB/本地分支）
        Assert.Equal(
            "Song%20Name",
            MetadataBackfillRules.Merge(current, new AudioTagSnapshot(Title: "Song%20Name")).Title);
    }

    [Fact]
    public void MergeWithNullFetchedKeepsNumbersAndClearsGenre()
    {
        var current = new AudioTagSnapshot(
            Title: "标题", Artist: "艺人", Album: "专辑", DurationMs: 5000, BitrateKbps: 192, Genre: "Jazz");

        AudioTagSnapshot merged = MetadataBackfillRules.Merge(current, null);

        Assert.Equal("标题", merged.Title);
        Assert.Equal("艺人", merged.Artist);
        Assert.Equal("专辑", merged.Album);
        Assert.Equal(5000, merged.DurationMs);
        Assert.Equal(192, merged.BitrateKbps);
        Assert.Equal("", merged.Genre);
    }

    // ---------- 进度节流 / 扩展名 ----------

    [Theory]
    [InlineData(0, 100, true)]
    [InlineData(10, 100, true)]
    [InlineData(11, 100, false)]
    [InlineData(50, 50, true)]
    [InlineData(7, 7, true)]
    public void ReportsProgressEveryTenOrAtEnd(int done, int total, bool expected) =>
        Assert.Equal(expected, MetadataBackfillRules.ReportsProgress(done, total));

    [Theory]
    [InlineData("song.FLAC?sign=1", "flac")]
    [InlineData(@"C:\music\song.MP3", "mp3")]
    [InlineData("song", "")]
    [InlineData("song.", "")]
    [InlineData(null, "")]
    public void ExtensionOfNormalises(string? pathOrUrl, string expected) =>
        Assert.Equal(expected, MetadataBackfillRules.ExtensionOf(pathOrUrl));
}
