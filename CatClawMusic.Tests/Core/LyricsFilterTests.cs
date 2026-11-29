using CatClawMusic.Core.Lyrics;
using Xunit;

namespace CatClawMusic.Tests.Core;

/// <summary>
/// 歌词空行过滤：保留逐行对齐/元数据/译文/罗马音，无变化返回同一引用（避免上层滚动重置）。
/// </summary>
public sealed class LyricsFilterTests
{
    private static Lyrics LyricsOf(params (long Start, string Text)[] rows)
    {
        var lyrics = new Lyrics();
        foreach ((long start, string text) in rows)
        {
            lyrics.Lines.Add(new LyricLine { StartMs = start, Text = text });
        }
        return lyrics;
    }

    [Fact]
    public void ReturnsSameReferenceWhenNoEmptyLines()
    {
        Lyrics lyrics = LyricsOf((0, "第一行"), (1000, "第二行"));

        Assert.Same(lyrics, LyricsFilter.WithoutEmptyLines(lyrics));
        Assert.False(LyricsFilter.HasEmptyLines(lyrics));
    }

    [Fact]
    public void ReturnsSameReferenceForEmptyLyrics()
    {
        var lyrics = new Lyrics();

        Assert.Same(lyrics, LyricsFilter.WithoutEmptyLines(lyrics));
        Assert.False(LyricsFilter.HasEmptyLines(lyrics));
    }

    [Fact]
    public void RemovesBlankAndWhitespaceOnlyLines()
    {
        Lyrics lyrics = LyricsOf((0, "a"), (1000, ""), (2000, "   "), (3000, "\t"), (4000, "b"));

        Lyrics filtered = LyricsFilter.WithoutEmptyLines(lyrics);

        Assert.NotSame(lyrics, filtered);
        Assert.Equal(new[] { "a", "b" }, filtered.Lines.Select(line => line.Text));
        Assert.Equal(new long[] { 0, 4000 }, filtered.Lines.Select(line => line.StartMs));
        Assert.Equal(5, lyrics.Lines.Count); // 入参未被修改
    }

    [Fact]
    public void DropsEmptyTextEvenWhenTranslationExists()
    {
        // Android 只看原文 isNotBlank：原文空、译文有内容的行同样删掉
        var lyrics = new Lyrics();
        lyrics.Lines.Add(new LyricLine { Text = "", Translation = "有译文的空行" });

        Lyrics filtered = LyricsFilter.WithoutEmptyLines(lyrics);

        Assert.Empty(filtered.Lines);
    }

    [Fact]
    public void PreservesPerLineAlignmentFlag()
    {
        Lyrics lyrics = LyricsOf((0, "a"), (1000, ""));
        lyrics.HasPerLineAlignment = true;

        Lyrics filtered = LyricsFilter.WithoutEmptyLines(lyrics);

        Assert.True(filtered.HasPerLineAlignment); // 漏掉会让 TTML/AMLL 逐行对齐退回全局对齐
    }

    [Fact]
    public void PreservesMetadataAndSideLines()
    {
        var translationLines = new List<LyricLine> { new() { Text = "译文行" } };
        var romaLines = new List<LyricLine> { new() { Text = "roma 行" } };
        var lyrics = new Lyrics
        {
            Metadata = new LyricsMetadata
            {
                Title = "标题",
                Artist = "歌手",
                Album = "专辑",
                Author = "作者",
                Maker = "工具",
                Version = "v2",
            },
            TranslationLines = translationLines,
            RomaLines = romaLines,
            Lines = new List<LyricLine>
            {
                new() { Text = "第一行" },
                new() { Text = "" },
            },
        };

        Lyrics filtered = LyricsFilter.WithoutEmptyLines(lyrics);

        Assert.Equal("标题", filtered.Metadata.Title);
        Assert.Equal("歌手", filtered.Metadata.Artist);
        Assert.Equal("专辑", filtered.Metadata.Album);
        Assert.Equal("作者", filtered.Metadata.Author);
        Assert.Equal("工具", filtered.Metadata.Maker);
        Assert.Equal("v2", filtered.Metadata.Version);
        Assert.Same(translationLines, filtered.TranslationLines);
        Assert.Same(romaLines, filtered.RomaLines);
    }

    [Fact]
    public void AllBlankLinesBecomeEmptyLyrics()
    {
        Lyrics lyrics = LyricsOf((0, ""), (1000, "  "));

        Lyrics filtered = LyricsFilter.WithoutEmptyLines(lyrics);

        Assert.Empty(filtered.Lines);
        Assert.NotSame(lyrics, filtered);
    }

    [Fact]
    public void HasEmptyLinesHandlesNull()
    {
        Assert.False(LyricsFilter.HasEmptyLines(null));
        Assert.True(LyricsFilter.HasEmptyLines(LyricsOf((0, "a"), (1000, ""))));
    }

    [Fact]
    public void NullThrows() =>
        Assert.Throws<ArgumentNullException>(() => LyricsFilter.WithoutEmptyLines(null!));
}
