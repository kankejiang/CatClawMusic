using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Batch;
using CatClawMusic.Core.Lyrics;
using Xunit;

namespace CatClawMusic.Tests.Core;

/// <summary>歌词编码器（LyricoLyricsEncoder 移植）与批量改标签规则（BatchProcessors 移植）的契约测试。</summary>
public class LyricsEncoderTests
{
    private static Lyrics Sample()
    {
        var lyrics = new Lyrics();
        lyrics.Metadata.Title = "T";
        lyrics.Metadata.Artist = "A";
        lyrics.Metadata.Album = "B";
        lyrics.Metadata.Author = "Author";
        lyrics.Lines.Add(new LyricLine
        {
            StartMs = 61_234,
            Text = "Hello",
            Translation = "你好",
            Roma = "ni hao",
        });
        lyrics.Lines.Add(new LyricLine
        {
            StartMs = 125_000,
            Text = "World",
            WordTimestamps = new[]
            {
                new WordTimestamp("World ", 125_000, 500),
                new WordTimestamp("again", 125_500, 500),
            },
        });
        return lyrics;
    }

    [Fact]
    public void PlainWritesMetadataTranslationAndRoma()
    {
        string text = LyricsEncoder.Encode(Sample(), LyricsExportFormat.Plain);

        Assert.Contains("[ti:T]", text);
        Assert.Contains("[ar:A]", text);
        Assert.Contains("[al:B]", text);
        Assert.Contains("[by:Author]", text);
        Assert.Contains("[01:01.23]Hello", text);
        Assert.Contains("[01:01.23]你好", text);
        Assert.Contains("[01:01.23]ni hao", text);
        Assert.Contains("[02:05.00]World", text);
    }

    [Fact]
    public void PlainRoundTripsThroughLrcParser()
    {
        string text = LyricsEncoder.Encode(Sample(), LyricsExportFormat.Plain);
        Lyrics? parsed = LrcParser.Parse(text);

        Assert.NotNull(parsed);
        Assert.Equal("T", parsed!.Metadata.Title);
        Assert.Equal("A", parsed.Metadata.Artist);
        Assert.Equal(2, parsed.Lines.Count);
        LyricLine first = parsed.Lines[0];
        // 编码精度是 LRC 的两位百分秒（10ms），61234ms 读回按 61230ms 对齐——与 Android 编码器一致。
        Assert.Equal(61_230, first.StartMs);
        Assert.Equal("Hello", first.Text);
        Assert.Equal("你好", first.Translation);
    }

    [Fact]
    public void EnhancedWritesWordTagsAndRoundTrips()
    {
        string text = LyricsEncoder.Encode(Sample(), LyricsExportFormat.Enhanced);

        Assert.Contains("<02:05.00>World ", text);
        Lyrics? parsed = LrcParser.Parse(text);
        Assert.NotNull(parsed);
        LyricLine line = parsed!.Lines.Single(l => l.StartMs == 125_000);
        Assert.NotNull(line.WordTimestamps);
        Assert.Equal(2, line.WordTimestamps!.Count);
        Assert.Equal("World ", line.WordTimestamps[0].Word);
        Assert.Equal("again", line.WordTimestamps[1].Word);
        Assert.Equal(125_500, line.WordTimestamps[1].StartMs);
    }

    [Fact]
    public void VerbatimUsesInterstitialTimestampForm()
    {
        string text = LyricsEncoder.Encode(Sample(), LyricsExportFormat.Verbatim);

        Assert.Contains("[02:05.00]World [02:05.50]again", text);
        Lyrics? parsed = LrcParser.Parse(text);
        Assert.NotNull(parsed);
        LyricLine line = parsed!.Lines.Single(l => l.StartMs == 125_000);
        Assert.Equal("World again", line.Text);
        Assert.Equal(2, line.WordTimestamps!.Count);
    }

    [Fact]
    public void TtmlRoundTripsAndEscapes()
    {
        Lyrics lyrics = Sample();
        lyrics.Lines[0].Text = "A & B <x>";
        string text = LyricsEncoder.Encode(lyrics, LyricsExportFormat.Ttml);

        Assert.Contains("<?xml", text);
        Assert.Contains("<tt xmlns=\"http://www.w3.org/ns/ttml\"", text);
        Assert.Contains("<ttm:title>T</ttm:title>", text);
        Assert.Contains("A &amp; B &lt;x&gt;", text);

        Lyrics? parsed = TtmlParser.Parse(text);
        Assert.NotNull(parsed);
        Assert.Equal(2, parsed!.Lines.Count);
        Assert.Contains("A & B <x>", parsed.Lines[0].Text);
    }

    [Fact]
    public void EnhancedFallsBackToLineTextWithoutWords()
    {
        string text = LyricsEncoder.Encode(Sample(), LyricsExportFormat.Enhanced);
        Assert.Contains("[01:01.23]Hello", text);
    }

    [Theory]
    [InlineData(null, LyricsExportFormat.Plain)]
    [InlineData("", LyricsExportFormat.Plain)]
    [InlineData("plain", LyricsExportFormat.Plain)]
    [InlineData("ENHANCED", LyricsExportFormat.Enhanced)]
    [InlineData("Verbatim", LyricsExportFormat.Verbatim)]
    [InlineData("ttml", LyricsExportFormat.Ttml)]
    [InlineData("unknown", LyricsExportFormat.Plain)]
    public void FormatKeysParseCaseInsensitively(string? key, LyricsExportFormat expected)
    {
        Assert.Equal(expected, LyricsFormatCatalog.ParseOrDefault(key));
    }

    [Fact]
    public void FormatKeysMatchAndroidSpelling()
    {
        Assert.Equal("PLAIN", LyricsFormatCatalog.Key(LyricsExportFormat.Plain));
        Assert.Equal("ENHANCED", LyricsFormatCatalog.Key(LyricsExportFormat.Enhanced));
        Assert.Equal("VERBATIM", LyricsFormatCatalog.Key(LyricsExportFormat.Verbatim));
        Assert.Equal("TTML", LyricsFormatCatalog.Key(LyricsExportFormat.Ttml));
    }
}

public class BatchRulesTests
{
    private static BatchItemRequest Item(int track = 7, int year = 2026) => new(
        SongId: 1,
        Title: "Song",
        Artist: "Artist",
        Album: "Album",
        TrackNumber: track,
        Year: year,
        FilePath: @"D:\Music\a.flac");

    [Fact]
    public void PlaceholdersExpandWithFallbacks()
    {
        var item = new BatchItemRequest(1, "Song", "", "", 0, 0, "x");

        string expanded = BatchPlaceholders.Expand("{artist} - {title} ({album}) {track} {year}", item);

        Assert.Equal("未知艺人 - Song (未知专辑) 00 ", expanded);
    }

    [Fact]
    public void PlaceholdersUseTrackPadding()
    {
        Assert.Equal("Artist - Song", BatchPlaceholders.Expand("{artist} - {title}", Item()));
        Assert.Contains("07", BatchPlaceholders.Expand("{track}", Item()));
    }

    [Fact]
    public void FileNameSanitizeReplacesWindowsInvalidChars()
    {
        Assert.Equal("a_b_c_d_e_f_g_h_i", BatchPlaceholders.SanitizeFileName(@"a\b/c:d*e?f""g<h>i"));
    }

    [Fact]
    public void TagEditsApplySetAndClearWithPlaceholders()
    {
        var current = new EditableTags { Genre = "Old", Comment = "keep" };
        var options = new BatchOptions
        {
            SetFields = new Dictionary<string, string>
            {
                ["genre"] = "Rock",
                ["ALBUM"] = "{title} 现场",
                ["UNKNOWN"] = "ignored",
            },
            ClearFields = new[] { "COMMENT" },
        };

        EditableTags edited = BatchTagEdits.Apply(current, options, Item());

        Assert.Equal("Rock", edited.Genre);
        Assert.Equal("Song 现场", edited.Album);
        Assert.Equal("", edited.Comment);
    }

    [Fact]
    public void TagEditsChangedFieldsReportsOnlyDifferences()
    {
        var original = new EditableTags { Title = "A", Artist = "B" };
        var edited = original with { Title = "C", Comment = "note" };

        IReadOnlyList<string> changed = BatchTagEdits.ChangedFields(original, edited);

        Assert.Contains("TITLE", changed);
        Assert.Contains("COMMENT", changed);
        Assert.DoesNotContain("ARTIST", changed);
    }

    [Fact]
    public void TagFieldKeysAcceptAndroidAliases()
    {
        Assert.Equal(BatchTagEdits.TrackNumber, BatchTagEdits.CanonicalField("track"));
        Assert.Equal(BatchTagEdits.DiscNumber, BatchTagEdits.CanonicalField("Disc"));
        Assert.Null(BatchTagEdits.CanonicalField("bitrate"));
    }

    [Fact]
    public void OperationKeysMatchAndroid()
    {
        Assert.True(BatchOperations.TryParse("editTags", out BatchOperationKind edit));
        Assert.Equal(BatchOperationKind.EditTags, edit);
        Assert.True(BatchOperations.TryParse("lyricsFormat", out BatchOperationKind format));
        Assert.Equal(BatchOperationKind.LyricsFormat, format);
        Assert.Equal("renameFiles", BatchOperations.Key(BatchOperationKind.RenameFiles));
        Assert.Equal("批量改标签", BatchOperations.Label(BatchOperationKind.EditTags));
    }
}
