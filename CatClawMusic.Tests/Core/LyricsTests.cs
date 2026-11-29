using CatClawMusic.Core.Lyrics;
using Xunit;

namespace CatClawMusic.Tests.Core;

public class LrcParserTests
{
    [Fact]
    public void ParsesMetadataAndMultipleTimestamps()
    {
        var lyrics = LrcParser.Parse("[ti:Test]\n[ar:Artist]\n[00:01.5]Hello\n[00:10][00:20]World");
        Assert.NotNull(lyrics);
        Assert.Equal("Test", lyrics!.Metadata.Title);
        Assert.Equal("Artist", lyrics.Metadata.Artist);
        Assert.Equal(3, lyrics.Lines.Count);
        Assert.Equal(1500, lyrics.Lines[0].StartMs);
        Assert.Equal(10000, lyrics.Lines[1].StartMs);
        Assert.Equal(20000, lyrics.Lines[2].StartMs);
    }

    [Fact]
    public void MergesSameTimestampForeignLanguageLineAsTranslation()
    {
        var lyrics = LrcParser.Parse("[00:05.00]你好\n[00:05.00]Hello");
        Assert.NotNull(lyrics);
        Assert.Single(lyrics!.Lines);
        Assert.Equal("你好", lyrics.Lines[0].Text);
        Assert.Equal("Hello", lyrics.Lines[0].Translation);
    }

    [Fact]
    public void DoesNotMergeSameScriptStackedLines()
    {
        var lyrics = LrcParser.Parse("[00:05.00]第一句\n[00:05.00]第二句");
        Assert.NotNull(lyrics);
        Assert.Equal(2, lyrics!.Lines.Count);
        Assert.All(lyrics.Lines, line => Assert.Null(line.Translation));
    }

    [Fact]
    public void ParsesInlineWordTimestampsWithoutTrimmingSpaces()
    {
        var lyrics = LrcParser.Parse("[00:10.00]<00:10.00>Hello <00:10.50>world<00:11.00>");
        Assert.NotNull(lyrics);
        var line = lyrics!.Lines[0];
        Assert.Equal("Hello world", line.Text);
        Assert.NotNull(line.WordTimestamps);
        Assert.Equal(2, line.WordTimestamps!.Count);
        Assert.Equal(10000, line.WordTimestamps[0].StartMs);
        Assert.Equal(500, line.WordTimestamps[0].DurationMs);
        Assert.Equal("Hello ", line.WordTimestamps[0].Word);
    }

    [Fact]
    public void MergesInterstitialWordFormatIntoOneLine()
    {
        var lyrics = LrcParser.Parse("[00:01.00]Hello [00:02.00]world");
        Assert.NotNull(lyrics);
        Assert.Single(lyrics!.Lines);
        Assert.Equal("Hello world", lyrics.Lines[0].Text);
        Assert.Equal(1000, lyrics.Lines[0].StartMs);
    }

    [Fact]
    public void PlaceholderTextIsClearedButLineKept()
    {
        var lyrics = LrcParser.Parse("[00:01.00]纯音乐，请欣赏");
        Assert.NotNull(lyrics);
        Assert.Single(lyrics!.Lines);
        Assert.Equal("", lyrics.Lines[0].Text);
    }

    [Fact]
    public void MillisAreRightPadded()
    {
        var lyrics = LrcParser.Parse("[00:01.5]a\n[00:02.05]b\n[00:03.005]c");
        Assert.Equal(1500, lyrics!.Lines[0].StartMs);
        Assert.Equal(2050, lyrics.Lines[1].StartMs);
        Assert.Equal(3005, lyrics.Lines[2].StartMs);
    }
}

public class LyricsStateTests
{
    [Fact]
    public void FindsLastLineBeforePosition()
    {
        var lines = new List<LyricLine>
        {
            new() { StartMs = 0, Text = "a" },
            new() { StartMs = 1000, Text = "b" },
            new() { StartMs = 2000, Text = "c" },
        };
        Assert.Equal(-1, LyricsState.FindLineIndex(lines, -1));
        Assert.Equal(0, LyricsState.FindLineIndex(lines, 500));
        Assert.Equal(1, LyricsState.FindLineIndex(lines, 1500));
        Assert.Equal(2, LyricsState.FindLineIndex(lines, 2000));
    }

    [Fact]
    public void FillProgressSpansToNextLine()
    {
        var lines = new List<LyricLine>
        {
            new() { StartMs = 0, Text = "a" },
            new() { StartMs = 1000, Text = "b" },
            new() { StartMs = 2000, Text = "c" },
        };
        var presentation = LyricsState.Present(new CatClawMusic.Core.Lyrics.Lyrics { Lines = lines }, 1500);
        Assert.NotNull(presentation);
        Assert.Equal(1, presentation!.Index);
        Assert.Equal(0.5, presentation.FillProgress, 3);
    }

    [Fact]
    public void WordTimestampsDriveSyllableFill()
    {
        var line = new LyricLine
        {
            StartMs = 1000,
            Text = "ab",
            WordTimestamps = new List<WordTimestamp>
            {
                new("a", 1000, 500),
                new("b", 1500, 500),
            },
        };
        var lines = new List<LyricLine> { line, new() { StartMs = 3000, Text = "next" } };
        Assert.Equal(0.0, LyricFillCalculator.ComputeFillProgress(line, 0, lines, 900), 3);
        Assert.Equal(0.25, LyricFillCalculator.ComputeFillProgress(line, 0, lines, 1250), 3);
        Assert.Equal(0.75, LyricFillCalculator.ComputeFillProgress(line, 0, lines, 1750), 3);
        Assert.Equal(1.0, LyricFillCalculator.ComputeFillProgress(line, 0, lines, 2000), 3);
    }
}
