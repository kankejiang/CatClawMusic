using CatClawMusic.Core.Lyrics;
using CatClawMusic.Core.VideoExport;
using Xunit;

namespace CatClawMusic.Tests.Core;

/// <summary>歌词视频纯规则：画布预设、时间轴、布局、换行、文件名、编码参数与进度。</summary>
public sealed class LyricVideoRulesTests
{
    private static IReadOnlyList<LyricLine> Lines(params (long StartMs, string Text)[] items)
    {
        var lines = new List<LyricLine>(items.Length);
        foreach ((long start, string text) in items) lines.Add(new LyricLine { StartMs = start, Text = text });
        return lines;
    }

    // ── 画布 / 编码 ──

    [Fact]
    public void PresetsMatchAndroidAndAreEven()
    {
        Assert.Equal(new CanvasSize(1080, 1920), LyricVideoRules.Canvas(LyricVideoAspect.Portrait9x16));
        Assert.Equal(new CanvasSize(1080, 1080), LyricVideoRules.Canvas(LyricVideoAspect.Square1x1));
        Assert.Equal(new CanvasSize(1920, 1080), LyricVideoRules.Canvas(LyricVideoAspect.Landscape16x9));
        Assert.Equal(new CanvasSize(1078, 1918), LyricVideoRules.EnsureEven(new CanvasSize(1079, 1919)));
        Assert.Equal(new CanvasSize(2, 2), LyricVideoRules.EnsureEven(new CanvasSize(1, 0)));
        foreach (LyricVideoAspect aspect in Enum.GetValues<LyricVideoAspect>())
        {
            CanvasSize size = LyricVideoRules.Canvas(aspect);
            Assert.Equal(0, size.Width % 2);
            Assert.Equal(0, size.Height % 2);
        }
    }

    [Fact]
    public void EncodingUsesAndroidCodecAndBitrates()
    {
        LyricVideoEncoding portrait = LyricVideoRules.Encoding(LyricVideoAspect.Portrait9x16);
        Assert.Equal(1080, portrait.Width);
        Assert.Equal(1920, portrait.Height);
        Assert.Equal(30, portrait.Fps);
        Assert.Equal(12_000, portrait.H264BitrateKbps);
        Assert.Equal(192, portrait.AudioBitrateKbps);
        Assert.Equal(44_100, portrait.AudioSampleRateHz);
        Assert.Equal(2, portrait.AudioChannels);
        Assert.Equal("H.264", portrait.VideoCodec);
        Assert.Equal("AAC-LC", portrait.AudioCodec);

        Assert.Equal(8_000, LyricVideoRules.Encoding(LyricVideoAspect.Square1x1).H264BitrateKbps);
        Assert.Equal(10_000, LyricVideoRules.Encoding(LyricVideoAspect.Landscape16x9).H264BitrateKbps);
    }

    [Fact]
    public void EstimateSizeScalesWithDuration()
    {
        LyricVideoEncoding encoding = LyricVideoRules.Encoding(LyricVideoAspect.Portrait9x16);
        Assert.Equal(0, LyricVideoRules.EstimateSizeBytes(encoding, 0));
        Assert.Equal(0, LyricVideoRules.EstimateSizeBytes(encoding, -5));

        // (12000+192) kbps × 125 × 60s × 1.02 = 93,268,800 字节（约 89 MB）
        long oneMinute = LyricVideoRules.EstimateSizeBytes(encoding, 60_000);
        Assert.Equal(93_268_800, oneMinute);
        Assert.Equal(oneMinute * 3, LyricVideoRules.EstimateSizeBytes(encoding, 180_000));
    }

    [Fact]
    public void FrameCountAndProgressClamp()
    {
        Assert.Equal(30, LyricVideoRules.FrameCount(1_000));
        Assert.Equal(31, LyricVideoRules.FrameCount(1_010));
        Assert.Equal(1, LyricVideoRules.FrameCount(0));
        Assert.Equal(1_500, LyricVideoRules.FrameCount(50_000));

        Assert.Equal(0, LyricVideoRules.ProgressFraction(0, 30));
        Assert.Equal(0.5, LyricVideoRules.ProgressFraction(15, 30));
        Assert.Equal(1, LyricVideoRules.ProgressFraction(30, 30));
        Assert.Equal(1, LyricVideoRules.ProgressFraction(99, 30));
        Assert.Equal(0, LyricVideoRules.ProgressFraction(5, 0));
    }

    // ── 时间轴 ──

    [Fact]
    public void TimelineAddsIntroOutroAndKeepsLineTimes()
    {
        LyricVideoTimeline timeline = LyricVideoRules.BuildTimeline(
            Lines((10_000, "一"), (20_000, "二"), (30_000, "三")), songDurationMs: 60_000);

        Assert.True(timeline.HasLyrics);
        Assert.Equal(1_200, timeline.IntroEndMs);
        Assert.Equal(51_200, timeline.OutroStartMs);
        Assert.Equal(52_400, timeline.TotalDurationMs);
        Assert.Equal(10_000, timeline.SourceStartMs);
        Assert.Equal(3, timeline.Segments.Count);

        Assert.Equal(1_200, timeline.Segments[0].StartMs);
        Assert.Equal(11_200, timeline.Segments[0].EndMs);
        Assert.Equal("一", timeline.Segments[0].Text);
        Assert.Equal("二", timeline.Segments[0].NextText);
        Assert.Equal(0, timeline.Segments[0].LineIndex);
        Assert.Equal(11_200, timeline.Segments[1].StartMs);
        Assert.All(timeline.Segments, segment => Assert.True(segment.EndMs <= timeline.OutroStartMs));
    }

    [Fact]
    public void TimelineClipsToMaxDuration()
    {
        LyricVideoTimeline timeline = LyricVideoRules.BuildTimeline(
            Lines((10_000, "一"), (20_000, "二"), (30_000, "三")),
            songDurationMs: 60_000,
            maxDurationMs: 20_000);

        Assert.Equal(20_000, timeline.TotalDurationMs);
        Assert.Equal(18_800, timeline.OutroStartMs);
        Assert.Equal(2, timeline.Segments.Count);
        Assert.Equal(18_800, timeline.Segments[^1].EndMs);
    }

    [Fact]
    public void TimelineStartSnapsToPreviousLine()
    {
        IReadOnlyList<LyricLine> lines = Lines((10_000, "一"), (20_000, "二"), (30_000, "三"));

        Assert.Equal(10_000, LyricVideoRules.BuildTimeline(lines, 60_000, requestedStartMs: 0).SourceStartMs);
        Assert.Equal(10_000, LyricVideoRules.BuildTimeline(lines, 60_000, requestedStartMs: 15_000).SourceStartMs);
        Assert.Equal(20_000, LyricVideoRules.BuildTimeline(lines, 60_000, requestedStartMs: 20_000).SourceStartMs);
        Assert.Equal(20_000, LyricVideoRules.BuildTimeline(lines, 60_000, requestedStartMs: 25_999).SourceStartMs);
        Assert.Equal(30_000, LyricVideoRules.BuildTimeline(lines, 60_000, requestedStartMs: 99_999).SourceStartMs);
    }

    [Fact]
    public void TimelineAppliesMinDurationAndSkipsBlankLines()
    {
        var lines = new List<LyricLine>
        {
            new() { StartMs = 0, Text = "" },
            new() { StartMs = 1_000, Text = "一", Translation = "one" },
            new() { StartMs = 2_000, Text = "   " },
            new() { StartMs = 3_000, Text = "二" },
        };

        LyricVideoTimeline timeline = LyricVideoRules.BuildTimeline(lines, songDurationMs: 2_000);

        Assert.True(timeline.HasLyrics);
        Assert.Equal(2, timeline.Segments.Count);
        Assert.Equal(1, timeline.Segments[0].LineIndex);
        Assert.Equal(3, timeline.Segments[1].LineIndex);
        Assert.Equal("一", timeline.Segments[0].Text);
        Assert.Equal("one", timeline.Segments[0].Translation);
        Assert.True(timeline.TotalDurationMs >= LyricVideoRules.MinDurationMs);
    }

    [Fact]
    public void TimelineCapsLongGapLineToTenSeconds()
    {
        LyricVideoTimeline timeline = LyricVideoRules.BuildTimeline(
            Lines((0, "一"), (60_000, "二")), songDurationMs: 90_000);

        Assert.Equal(2, timeline.Segments.Count);
        Assert.Equal(LyricVideoRules.MaxLineDurationMs, timeline.Segments[0].DurationMs);
        Assert.Equal(LyricVideoRules.MaxLineDurationMs, timeline.Segments[1].DurationMs);
    }

    [Fact]
    public void TimelineWithoutLyricsIsEmpty()
    {
        LyricVideoTimeline empty = LyricVideoRules.BuildTimeline(null, 60_000);
        Assert.False(empty.HasLyrics);
        Assert.Empty(empty.Segments);
        Assert.Equal(60_000, empty.TotalDurationMs);

        LyricVideoTimeline blank = LyricVideoRules.BuildTimeline(Lines((0, "  ")), 60_000);
        Assert.False(blank.HasLyrics);
    }

    [Fact]
    public void FindSegmentHandlesBoundariesAndGaps()
    {
        LyricVideoTimeline timeline = LyricVideoRules.BuildTimeline(
            Lines((0, "一"), (20_000, "二")), songDurationMs: 30_000);

        Assert.Null(LyricVideoRules.FindSegment(null, 0));
        Assert.Null(LyricVideoRules.FindSegment(Array.Empty<LyricVideoSegment>(), 0));
        Assert.Null(LyricVideoRules.FindSegment(timeline.Segments, 0));
        Assert.Same(timeline.Segments[0], LyricVideoRules.FindSegment(timeline.Segments, 1_200));
        Assert.Same(timeline.Segments[0], LyricVideoRules.FindSegment(timeline.Segments, 11_199));
        // 10s 长行上限留下空档：渲染侧保留上一行文本、不再高亮（FindSegment 返回 null）
        Assert.Null(LyricVideoRules.FindSegment(timeline.Segments, 11_200));
        Assert.Null(LyricVideoRules.FindSegment(timeline.Segments, 21_199));
        Assert.Same(timeline.Segments[1], LyricVideoRules.FindSegment(timeline.Segments, 21_200));
        Assert.Same(timeline.Segments[1], LyricVideoRules.FindSegment(timeline.Segments, 31_199));
        Assert.Null(LyricVideoRules.FindSegment(timeline.Segments, 31_200));
        Assert.Null(LyricVideoRules.FindSegment(timeline.Segments, timeline.TotalDurationMs));
    }

    [Fact]
    public void FillProgressIsLinearInSegment()
    {
        var segment = new LyricVideoSegment(0, 1_000, 3_000, "一", "", "二");

        Assert.Equal(0, LyricVideoRules.FillProgress(segment, 1_000));
        Assert.Equal(0.5, LyricVideoRules.FillProgress(segment, 2_000));
        Assert.Equal(1, LyricVideoRules.FillProgress(segment, 3_000));
        Assert.Equal(1, LyricVideoRules.FillProgress(new LyricVideoSegment(0, 5, 5, "", "", ""), 5));
    }

    // ── 布局 ──

    [Fact]
    public void LayoutPortraitMatchesAndroidDesign()
    {
        LyricVideoLayout layout = LyricVideoRules.Layout(LyricVideoAspect.Portrait9x16);

        Assert.Equal(new CanvasSize(1080, 1920), layout.Canvas);
        Assert.Equal(79.9, layout.Cover.X, 3);
        Assert.Equal(77.8, layout.Cover.Y, 3);
        Assert.Equal(103.7, layout.Cover.Width, 3);
        Assert.Equal(79.9, layout.LyricViewport.X, 3);
        Assert.Equal(230, layout.LyricViewport.Y, 3);
        Assert.Equal(1420, layout.LyricViewport.Height, 3);
        Assert.Equal(920, layout.LyricMaxWidth, 3);
        Assert.Equal(69.1, layout.LyricFontSize, 3);
        Assert.Equal(38.9, layout.TitleFontSize, 3);
        Assert.Equal(29.2, layout.ArtistFontSize, 3);
        Assert.Equal(44, layout.BrandFontSize, 3);
        Assert.Equal(26, layout.LineGap, 3);
        Assert.Equal(69.1 * 1.42, layout.LineHeight, 3);
        Assert.Equal(1691, layout.ProgressTrack.Y, 3);
        Assert.Equal(5.4, layout.ProgressTrack.Height, 3);
        Assert.Equal(79.9, layout.ProgressTrack.X, 3);
        Assert.Equal(54, layout.BrandBaselineFromBottom, 3);
        Assert.Equal(LyricVideoTextAlign.Left, layout.LyricAlign);
        Assert.Equal(LyricVideoTextAlign.Left, layout.TitleAlign);
        Assert.Equal(LyricVideoTextAlign.Center, layout.BrandAlign);

        Assert.True(layout.Cover.Right <= layout.Canvas.Width);
        Assert.True(layout.LyricViewport.Bottom <= layout.Canvas.Height);
        Assert.True(layout.ProgressTrack.Bottom <= layout.Canvas.Height);
        Assert.True(layout.Title.X >= layout.Cover.Right);
    }

    [Fact]
    public void LayoutSquareAndLandscapeScaleBySmallerRatio()
    {
        LyricVideoLayout square = LyricVideoRules.Layout(LyricVideoAspect.Square1x1);
        Assert.Equal(new CanvasSize(1080, 1080), square.Canvas);
        Assert.Equal(69.1 * 0.5625, square.LyricFontSize, 3);
        Assert.Equal(230 * 0.5625, square.LyricViewport.Y, 3);
        Assert.Equal(1691 * 0.5625, square.ProgressTrack.Y, 3);
        Assert.Equal(103.7 * 0.5625, square.Cover.Width, 3);
        Assert.True(square.LyricViewport.Bottom <= square.Canvas.Height);

        LyricVideoLayout landscape = LyricVideoRules.Layout(LyricVideoAspect.Landscape16x9);
        Assert.Equal(new CanvasSize(1920, 1080), landscape.Canvas);
        Assert.Equal(69.1 * 0.5625, landscape.LyricFontSize, 3);
        Assert.Equal(230 * 0.5625, landscape.LyricViewport.Y, 3);
        Assert.Equal(79.9 * (1920.0 / 1080.0), landscape.ProgressTrack.X, 3);
        Assert.True(landscape.LyricViewport.Right <= landscape.Canvas.Width);
        Assert.True(landscape.ProgressTrack.Bottom <= landscape.Canvas.Height);
    }

    [Fact]
    public void LayoutCustomCanvasAlignsToEvenSize()
    {
        LyricVideoLayout layout = LyricVideoRules.Layout(new CanvasSize(1081, 1921));

        Assert.Equal(new CanvasSize(1080, 1920), layout.Canvas);
        Assert.Equal(69.1, layout.LyricFontSize, 3);
        Assert.True(layout.Cover.Right <= 1080);
        Assert.True(layout.Title.Right <= 1080);
    }

    // ── 换行 ──

    [Fact]
    public void WrapCjkByFullWidthAndLatinByApproximateWidth()
    {
        Assert.Equal(new[] { "一二", "三四", "五六" },
            LyricVideoRules.WrapLine("一二三四五六", maxWidthPx: 250, fontSizePx: 100));
        Assert.Equal(new[] { "abcde", "fghij" },
            LyricVideoRules.WrapLine("abcdefghij", maxWidthPx: 300, fontSizePx: 100));
    }

    [Fact]
    public void WrapMixedTextAndExplicitNewlines()
    {
        Assert.Equal(new[] { "一二", "三四" },
            LyricVideoRules.WrapLine("一二\n三四", maxWidthPx: 1_000, fontSizePx: 100));
        Assert.Equal(new[] { "abc 你好" },
            LyricVideoRules.WrapLine("abc 你好", maxWidthPx: 1_000, fontSizePx: 100));
    }

    [Fact]
    public void WrapEmptyOrInvalidInputIsEmpty()
    {
        Assert.Empty(LyricVideoRules.WrapLine(null, 200, 100));
        Assert.Empty(LyricVideoRules.WrapLine("   ", 200, 100));
        Assert.Empty(LyricVideoRules.WrapLine("一", 0, 100));
        Assert.Empty(LyricVideoRules.WrapLine("一", 200, 0));
    }

    [Fact]
    public void WrapHardBreaksLongTokenAndTruncatesMaxRows()
    {
        IReadOnlyList<string> hard = LyricVideoRules.WrapLine("aaaaaaaaaa", maxWidthPx: 100, fontSizePx: 100);
        Assert.Equal(10, hard.Count);
        Assert.All(hard, row => Assert.Equal(1, row.Length));

        IReadOnlyList<string> truncated = LyricVideoRules.WrapLine("一二三四五六", maxWidthPx: 100, fontSizePx: 100, maxRows: 2);
        Assert.Equal(new[] { "一", "二…" }, truncated);
    }

    [Fact]
    public void CharWidthAndTextWidthEstimates()
    {
        Assert.Equal(1, LyricVideoRules.CharWidthEm('一'));
        Assert.Equal(1, LyricVideoRules.CharWidthEm('。'));
        Assert.Equal(0.55, LyricVideoRules.CharWidthEm('a'));
        Assert.Equal(0.55, LyricVideoRules.CharWidthEm('7'));
        Assert.Equal(0.35, LyricVideoRules.CharWidthEm(' '));
        Assert.Equal(0.6, LyricVideoRules.CharWidthEm('é'));
        Assert.Equal(310, LyricVideoRules.EstimateTextWidth("你好ab", 100), 3);
        Assert.Equal(0, LyricVideoRules.EstimateTextWidth("", 100));
    }

    // ── 文件名 ──

    [Fact]
    public void FileNameUsesArtistTitleAndSuffix()
    {
        Assert.Equal("周杰伦 - 晴天 歌词视频.mp4", LyricVideoRules.FileName("周杰伦", "晴天"));
        Assert.Equal("晴天 歌词视频.mp4", LyricVideoRules.FileName("", "晴天"));
        Assert.Equal("晴天 歌词视频.mp4", LyricVideoRules.FileName(null, "晴天"));
        Assert.Equal("未命名 歌词视频.mp4", LyricVideoRules.FileName(null, null));
        Assert.Equal("a_b_c - d_e_ 歌词视频.mp4", LyricVideoRules.FileName("a/b:c", "d*e?"));
        Assert.Equal("clean - safe 歌词视频.mp4", LyricVideoRules.FileName("clean", "..safe"));
    }

    [Fact]
    public void FileNameTruncatesToSafeLength()
    {
        string name = LyricVideoRules.FileName(new string('a', 300), new string('b', 300));

        Assert.EndsWith(".mp4", name);
        Assert.True(name.Length <= 120, $"长度 {name.Length} 超出 120");
    }
}
