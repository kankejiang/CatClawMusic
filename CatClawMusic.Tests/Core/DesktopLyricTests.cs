using CatClawMusic.Core.Lyrics;
using Xunit;

namespace CatClawMusic.Tests.Core;

/// <summary>
/// 桌面歌词纯规则：设置默认值/钳位/颜色回退、几何拖动换算、展示状态机（二分查找/高亮进度/
/// 空行回退/双行/锁定穿透/无歌词/seek）。
/// </summary>
public sealed class DesktopLyricTests
{
    // ---------- 构造辅助 ----------

    private static Lyrics LyricsOf(params (long Start, string Text)[] rows) =>
        LyricsOf(rows.Select(row => (row.Start, row.Text, (string?)null)).ToArray());

    private static Lyrics LyricsOf(params (long Start, string Text, string? Translation)[] rows)
    {
        var lyrics = new Lyrics();
        foreach ((long start, string text, string? translation) in rows)
        {
            lyrics.Lines.Add(new LyricLine
            {
                StartMs = start,
                Text = text,
                Translation = translation,
            });
        }
        return lyrics;
    }

    private static Lyrics SimpleLyrics() => LyricsOf(
        (0, "第一行", "译一"),
        (5_000, "第二行", "译二"),
        (10_000, "", null),
        (15_000, "第四行", null),
        (20_000, "最后一行", null));

    // ---------- 设置：默认值 / 范围 ----------

    [Fact]
    public void DefaultsMatchAndroid()
    {
        var settings = new DesktopLyricSettings();

        Assert.Equal(20, settings.FontSize);
        Assert.Equal(DesktopLyricSettings.DefaultTextColor, settings.TextColor);
        Assert.Equal("#B3FFFFFF", settings.TextColor);
        Assert.Equal("#FFFFE082", settings.HighlightColor);
        Assert.Equal(0.3, settings.BackgroundOpacity);
        Assert.Equal(0.75, settings.PosYRatio);
        Assert.False(settings.Locked);
        Assert.False(settings.Enabled);
        Assert.True(settings.Topmost);
        Assert.Equal(DesktopLyricLineMode.DoubleLine, settings.LineMode);
        Assert.True(settings.ShowNextLine);

        Assert.Equal(14, DesktopLyricSettings.MinFontSize);
        Assert.Equal(32, DesktopLyricSettings.MaxFontSize);
        Assert.Equal(0.1, DesktopLyricSettings.MinPosYRatio);
        Assert.Equal(0.95, DesktopLyricSettings.MaxPosYRatio);
        Assert.Equal(0, DesktopLyricSettings.MinBackgroundOpacity);
        Assert.Equal(1, DesktopLyricSettings.MaxBackgroundOpacity);
    }

    [Fact]
    public void ColorSwatchesMatchAndroidPalette()
    {
        Assert.Equal(7, DesktopLyricSettings.ColorSwatches.Count);
        Assert.Equal("#FFFFFFFF", DesktopLyricSettings.ColorSwatches[0]);
        Assert.Contains("#FFFFE082", DesktopLyricSettings.ColorSwatches);
    }

    [Fact]
    public void PrefsKeysMatchAndroidSemantics()
    {
        Assert.Equal("desktop_lyric", DesktopLyricPrefsKeys.PrefsName);
        Assert.Equal("font_size_sp", DesktopLyricPrefsKeys.FontSizeSp);
        Assert.Equal("pos_y_ratio", DesktopLyricPrefsKeys.PosYRatio);
        Assert.Equal("bg_opacity", DesktopLyricPrefsKeys.BackgroundOpacity);
        Assert.Equal("highlight_color", DesktopLyricPrefsKeys.HighlightColor);
        Assert.Equal("text_color", DesktopLyricPrefsKeys.TextColor);
        Assert.Equal("locked", DesktopLyricPrefsKeys.Locked);
        Assert.Equal("enabled", DesktopLyricPrefsKeys.Enabled);
    }

    // ---------- 设置：钳位与颜色回退 ----------

    [Fact]
    public void NormalizeClampsRanges()
    {
        DesktopLyricSettings settings = new DesktopLyricSettings
        {
            FontSize = 100,
            BackgroundOpacity = 2,
            PosYRatio = 3,
        }.Normalize();

        Assert.Equal(DesktopLyricSettings.MaxFontSize, settings.FontSize);
        Assert.Equal(DesktopLyricSettings.MaxBackgroundOpacity, settings.BackgroundOpacity);
        Assert.Equal(DesktopLyricSettings.MaxPosYRatio, settings.PosYRatio);

        DesktopLyricSettings low = new DesktopLyricSettings
        {
            FontSize = 1,
            BackgroundOpacity = -1,
            PosYRatio = -5,
        }.Normalize();

        Assert.Equal(DesktopLyricSettings.MinFontSize, low.FontSize);
        Assert.Equal(DesktopLyricSettings.MinBackgroundOpacity, low.BackgroundOpacity);
        Assert.Equal(DesktopLyricSettings.MinPosYRatio, low.PosYRatio);
    }

    [Fact]
    public void NormalizeFallsBackOnNaN()
    {
        DesktopLyricSettings settings = new DesktopLyricSettings
        {
            FontSize = double.NaN,
            BackgroundOpacity = double.NaN,
            PosYRatio = double.NaN,
        }.Normalize();

        Assert.Equal(DesktopLyricSettings.DefaultFontSize, settings.FontSize);
        Assert.Equal(DesktopLyricSettings.DefaultBackgroundOpacity, settings.BackgroundOpacity);
        Assert.Equal(DesktopLyricSettings.DefaultPosYRatio, settings.PosYRatio);
    }

    [Theory]
    [InlineData("", "#B3FFFFFF")]
    [InlineData("abc", "#B3FFFFFF")]
    [InlineData("#00000000", "#B3FFFFFF")] // 0 颜色视为默认
    [InlineData("0", "#B3FFFFFF")]
    [InlineData("#FFFF0000", "#FFFF0000")]
    [InlineData("#ff0000", "#FFFF0000")] // 6 位补不透明
    [InlineData("0x80FF0000", "#80FF0000")]
    [InlineData("#ff112233", "#FF112233")]
    public void NormalizeColorFallsBackAndCanonicalises(string raw, string expected) =>
        Assert.Equal(expected, DesktopLyricSettings.NormalizeColor(raw));

    [Fact]
    public void NormalizeUsesPerFieldFallbackColors()
    {
        DesktopLyricSettings settings = new DesktopLyricSettings
        {
            TextColor = "broken",
            HighlightColor = "#00000000",
        }.Normalize();

        Assert.Equal(DesktopLyricSettings.DefaultTextColor, settings.TextColor);
        Assert.Equal(DesktopLyricSettings.DefaultHighlightColor, settings.HighlightColor);
    }

    [Fact]
    public void TryParseColorAndFormatRoundTrip()
    {
        Assert.True(DesktopLyricSettings.TryParseColor("#B3FFFFFF", out uint text));
        Assert.Equal(0xB3FFFFFFu, text);
        Assert.Equal("#B3FFFFFF", DesktopLyricSettings.FormatColor(text));

        Assert.True(DesktopLyricSettings.TryParseColor("FFFFE082", out uint highlight));
        Assert.Equal(0xFFFFE082u, highlight);

        Assert.False(DesktopLyricSettings.TryParseColor("#FFF", out _));
        Assert.False(DesktopLyricSettings.TryParseColor("", out _));
        Assert.False(DesktopLyricSettings.TryParseColor(null, out _));
    }

    [Fact]
    public void NormalizeRejectsUnknownLineMode()
    {
        DesktopLyricSettings settings = new DesktopLyricSettings
        {
            LineMode = (DesktopLyricLineMode)9,
        }.Normalize();

        Assert.Equal(DesktopLyricLineMode.DoubleLine, settings.LineMode);
    }

    [Fact]
    public void SingleLineModeDoesNotShowNextLine()
    {
        var settings = new DesktopLyricSettings { LineMode = DesktopLyricLineMode.SingleLine };
        Assert.False(settings.ShowNextLine);
    }

    // ---------- 几何 ----------

    [Fact]
    public void TopOffsetFromRatioClampsAndScales()
    {
        Assert.Equal(750, DesktopLyricGeometry.TopOffsetFromRatio(0.75, 1000));
        Assert.Equal(100, DesktopLyricGeometry.TopOffsetFromRatio(0.05, 1000)); // 钳到 0.1
        Assert.Equal(950, DesktopLyricGeometry.TopOffsetFromRatio(2, 1000)); // 钳到 0.95
        Assert.Equal(0, DesktopLyricGeometry.TopOffsetFromRatio(0.75, 0));
    }

    [Fact]
    public void TopOffsetPixelsRounds()
    {
        Assert.Equal(750, DesktopLyricGeometry.TopOffsetPixels(0.75, 1000));
        Assert.Equal(360, DesktopLyricGeometry.TopOffsetPixels(0.333, 1080));
    }

    [Fact]
    public void RatioFromTopClamps()
    {
        Assert.Equal(0.75, DesktopLyricGeometry.RatioFromTop(750, 1000));
        Assert.Equal(DesktopLyricSettings.MinPosYRatio, DesktopLyricGeometry.RatioFromTop(-100, 1000));
        Assert.Equal(DesktopLyricSettings.MaxPosYRatio, DesktopLyricGeometry.RatioFromTop(2_000, 1000));
        Assert.Equal(DesktopLyricSettings.DefaultPosYRatio, DesktopLyricGeometry.RatioFromTop(750, 0));
    }

    [Fact]
    public void ClampRatioHandlesNaNAndInvertedBounds()
    {
        Assert.Equal(DesktopLyricSettings.DefaultPosYRatio, DesktopLyricGeometry.ClampRatio(double.NaN));
        Assert.Equal(0.5, DesktopLyricGeometry.ClampRatio(0.5, 0.1, 0.95));
        Assert.Equal(0.1, DesktopLyricGeometry.ClampRatio(0.05, 0.95, 0.1)); // 上下界写反也能用
    }

    [Fact]
    public void ClampTopOffsetKeepsWindowOnScreen()
    {
        Assert.Equal(0, DesktopLyricGeometry.ClampTopOffset(-50, 1000, 200));
        Assert.Equal(800, DesktopLyricGeometry.ClampTopOffset(5_000, 1000, 200));
        Assert.Equal(0, DesktopLyricGeometry.ClampTopOffset(100, 200, 400)); // 窗口比屏幕高
    }

    [Fact]
    public void TopFromDragMovesWithPointerAndClamps()
    {
        Assert.Equal(400, DesktopLyricGeometry.TopFromDrag(500, 400, 300, 1000, 200));
        Assert.Equal(800, DesktopLyricGeometry.TopFromDrag(500, 400, 2_000, 1000, 200));
        Assert.Equal(0, DesktopLyricGeometry.TopFromDrag(500, 400, -900, 1000, 200));
    }

    [Fact]
    public void RatioFromDragPersistsClampedRatio()
    {
        Assert.Equal(0.7, DesktopLyricGeometry.RatioFromDrag(700, 400, 400, 1000, 200));
        Assert.Equal(0.8, DesktopLyricGeometry.RatioFromDrag(700, 400, 700, 1000, 200));
        Assert.Equal(
            DesktopLyricSettings.MinPosYRatio,
            DesktopLyricGeometry.RatioFromDrag(700, 400, -2_000, 1000, 200));
        Assert.Equal(
            DesktopLyricSettings.DefaultPosYRatio,
            DesktopLyricGeometry.RatioFromDrag(700, 400, 400, 0, 200));
    }

    // ---------- 展示：基础 ----------

    [Fact]
    public void BeforeFirstLineHasNoLyric()
    {
        DesktopLyricDisplay display = DesktopLyricPresenter.Build(SimpleLyrics(), -1_000);

        Assert.False(display.HasLine);
        Assert.Equal(-1, display.CurrentIndex);
        Assert.Equal("", display.CurrentText);
        Assert.Equal("", display.NextText);
    }

    [Fact]
    public void NoLyricsOrEmptyLinesProduceNoLine()
    {
        Assert.False(DesktopLyricPresenter.Build(null, 1_000).HasLine);
        Assert.False(DesktopLyricPresenter.Build(new Lyrics(), 1_000).HasLine);
        Assert.False(DesktopLyricPresenter.Build(LyricsOf((0, ""), (1_000, "   ")), 500).HasLine);
    }

    [Fact]
    public void ExactLineStartShowsThatLine()
    {
        DesktopLyricDisplay display = DesktopLyricPresenter.Build(SimpleLyrics(), 5_000);

        Assert.True(display.HasLine);
        Assert.Equal(1, display.CurrentIndex);
        Assert.Equal("第二行", display.CurrentText);
        Assert.Equal("译二", display.CurrentTranslation);
        Assert.Equal("第四行", display.NextText); // 跳过空行
        Assert.Equal(0, display.Progress);
    }

    [Fact]
    public void ProgressAndNextLineFollowPlayback()
    {
        DesktopLyricDisplay display = DesktopLyricPresenter.Build(SimpleLyrics(), 2_500);

        Assert.Equal(0, display.CurrentIndex);
        Assert.Equal("第一行", display.CurrentText);
        Assert.Equal(0.5, display.Progress);
        Assert.Equal("第二行", display.NextText);
        Assert.Equal("译二", display.NextTranslation);
        Assert.True(display.ShowNextLine);
    }

    [Fact]
    public void SeekBackwardsRecomputesDirectly()
    {
        // 先“播到” 15s，再 seek 回 0.5s：纯函数无状态，直接按新位置算
        Assert.Equal(3, DesktopLyricPresenter.Build(SimpleLyrics(), 15_000).CurrentIndex);
        DesktopLyricDisplay seeked = DesktopLyricPresenter.Build(SimpleLyrics(), 500);
        Assert.Equal(0, seeked.CurrentIndex);
        Assert.Equal("第一行", seeked.CurrentText);
    }

    [Fact]
    public void LastLineHasNoNextLineAndProgressCapsAtOne()
    {
        DesktopLyricDisplay atStart = DesktopLyricPresenter.Build(SimpleLyrics(), 20_000);
        Assert.Equal(4, atStart.CurrentIndex);
        Assert.Equal("", atStart.NextText);
        Assert.Equal(0, atStart.Progress);

        DesktopLyricDisplay mid = DesktopLyricPresenter.Build(SimpleLyrics(), 21_000);
        Assert.Equal(0.2, mid.Progress); // 最后一行按 5s 窗口算

        DesktopLyricDisplay beyond = DesktopLyricPresenter.Build(SimpleLyrics(), 60_000);
        Assert.Equal(1, beyond.Progress);
        Assert.Equal("最后一行", beyond.CurrentText);
    }

    // ---------- 展示：空行回退 ----------

    [Fact]
    public void BlankCurrentLineFallsBackToPreviousNonBlankLine()
    {
        DesktopLyricDisplay display = DesktopLyricPresenter.Build(SimpleLyrics(), 12_000);

        Assert.Equal(1, display.CurrentIndex); // 回退到“第二行”
        Assert.Equal("第二行", display.CurrentText);
        Assert.Equal("译二", display.CurrentTranslation);
        Assert.Equal(1, display.Progress); // 回退行已经唱完
        Assert.Equal("第四行", display.NextText); // 下一行取播放位置之后最近的非空行
    }

    [Fact]
    public void BlankFirstLineWithoutPreviousFallbackHasNoLine()
    {
        Lyrics lyrics = LyricsOf((0, ""), (1_000, "第二行"));
        DesktopLyricDisplay display = DesktopLyricPresenter.Build(lyrics, 500);
        Assert.False(display.HasLine);
    }

    [Fact]
    public void NextLineSkipsBlankLines()
    {
        Lyrics lyrics = LyricsOf((0, "A"), (1_000, ""), (2_000, "  "), (3_000, "B"));
        DesktopLyricDisplay display = DesktopLyricPresenter.Build(lyrics, 500);
        Assert.Equal("B", display.NextText);
        Assert.Equal(3, DesktopLyricPresenter.FindNextNonBlankLine(lyrics.Lines, 0));
        Assert.Equal(-1, DesktopLyricPresenter.FindNextNonBlankLine(lyrics.Lines, 3));
    }

    // ---------- 展示：模式 / 样式 / 锁定 ----------

    [Fact]
    public void SingleLineModeHidesNextLine()
    {
        var settings = new DesktopLyricSettings { LineMode = DesktopLyricLineMode.SingleLine };
        DesktopLyricDisplay display = DesktopLyricPresenter.Build(SimpleLyrics(), 500, settings);

        Assert.Equal("第一行", display.CurrentText);
        Assert.Equal("", display.NextText);
        Assert.Equal("", display.NextTranslation);
        Assert.False(display.ShowNextLine);
        Assert.Equal(DesktopLyricLineMode.SingleLine, display.LineMode);
    }

    [Fact]
    public void LockedMeansClickThrough()
    {
        Assert.True(DesktopLyricPresenter.Build(SimpleLyrics(), 500,
            new DesktopLyricSettings { Locked = true }).ClickThrough);
        Assert.False(DesktopLyricPresenter.Build(SimpleLyrics(), 500,
            new DesktopLyricSettings { Locked = false }).ClickThrough);
    }

    [Fact]
    public void VisibilityFollowsEnabled()
    {
        Assert.False(DesktopLyricPresenter.Build(SimpleLyrics(), 500,
            new DesktopLyricSettings { Enabled = false }).Visible);
        Assert.True(DesktopLyricPresenter.Build(SimpleLyrics(), 500,
            new DesktopLyricSettings { Enabled = true }).Visible);

        // 没有歌词时可见性仍由开关决定（窗口显示占位/保留上一帧由调用方决定）
        Assert.True(DesktopLyricPresenter.Build(null, 0,
            new DesktopLyricSettings { Enabled = true }).Visible);
    }

    [Fact]
    public void DisplayCarriesNormalizedStyle()
    {
        var settings = new DesktopLyricSettings
        {
            FontSize = 100,
            TextColor = "broken",
            HighlightColor = "#00000000",
            BackgroundOpacity = 5,
            Enabled = true,
        };
        DesktopLyricDisplay display = DesktopLyricPresenter.Build(SimpleLyrics(), 500, settings);

        Assert.Equal(DesktopLyricSettings.MaxFontSize, display.FontSize);
        Assert.Equal(DesktopLyricSettings.DefaultTextColor, display.TextColor);
        Assert.Equal(DesktopLyricSettings.DefaultHighlightColor, display.HighlightColor);
        Assert.Equal(DesktopLyricSettings.MaxBackgroundOpacity, display.BackgroundOpacity);
    }

    [Fact]
    public void EmptyDisplayHasNoLineAndUsesDefaults()
    {
        Assert.False(DesktopLyricDisplay.Empty.HasLine);
        Assert.Equal(-1, DesktopLyricDisplay.Empty.CurrentIndex);
        Assert.Equal(DesktopLyricSettings.DefaultFontSize, DesktopLyricDisplay.Empty.FontSize);
    }

    // ---------- 展示：二分查找 ----------

    [Fact]
    public void FindsLineAmongManyInLogTime()
    {
        var lyrics = new Lyrics();
        for (int i = 0; i < 1_000; i++)
        {
            lyrics.Lines.Add(new LyricLine { StartMs = i * 1_000L, Text = "行" + i });
        }

        Assert.Equal(500, DesktopLyricPresenter.FindLineIndex(lyrics.Lines, 500_500));
        Assert.Equal(0, DesktopLyricPresenter.FindLineIndex(lyrics.Lines, 0));
        Assert.Equal(999, DesktopLyricPresenter.FindLineIndex(lyrics.Lines, 10_000_000));
        Assert.Equal(-1, DesktopLyricPresenter.FindLineIndex(lyrics.Lines, -1));
        Assert.Equal(-1, DesktopLyricPresenter.FindLineIndex(null, 0));

        DesktopLyricDisplay display = DesktopLyricPresenter.Build(lyrics, 500_500);
        Assert.Equal(500, display.CurrentIndex);
        Assert.Equal("行500", display.CurrentText);
        Assert.Equal("行501", display.NextText);
        Assert.Equal(0.5, display.Progress);
    }
}
