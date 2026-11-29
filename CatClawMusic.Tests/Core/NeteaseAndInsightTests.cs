using CatClawMusic.Core.Library;
using CatClawMusic.Core.Netease;
using Xunit;

namespace CatClawMusic.Tests.Core;

/// <summary>网易云歌单匹配 / 歌单链接解析 / 音乐库聚合规则（Android core/netease + core/library 逐行移植）。</summary>
public class SongMatchKeyTests
{
    [Fact]
    public void TitleDropsBracketDecorations()
    {
        Assert.Equal("hello", SongMatchKey.Title("Hello (Live)"));
        Assert.Equal("song", SongMatchKey.Title("[Remastered 2011] Song"));
        Assert.Equal("夜曲", SongMatchKey.Title("夜曲【伴奏】"));
        Assert.Equal("晴天", SongMatchKey.Title("（翻唱）晴天"));
    }

    [Fact]
    public void NormalizationDropsPunctuationAndFoldsFullWidth()
    {
        Assert.Equal("ab", SongMatchKey.Title("A & B!"));
        Assert.Equal("abc", SongMatchKey.Title("ＡＢＣ"));
        Assert.Equal("123", SongMatchKey.Title("１２３"));
        Assert.Equal("", SongMatchKey.Title("   "));
    }

    [Fact]
    public void PrimaryArtistTakesFirstSegment()
    {
        Assert.Equal("a", SongMatchKey.PrimaryArtist("A、B"));
        Assert.Equal("a", SongMatchKey.PrimaryArtist("A feat. B"));
        Assert.Equal("a", SongMatchKey.PrimaryArtist("A/B"));
        Assert.Equal("a", SongMatchKey.PrimaryArtist("Ａ & Ｂ"));
    }
}

public class SongMatcherTests
{
    [Fact]
    public void MatchesExactTitleAndArtist()
    {
        var matcher = new SongMatcher(new[]
        {
            new MatchCandidate(1, "Hello", "World", 200),
            new MatchCandidate(2, "Other", "Artist", 180),
        });

        MatchCandidate? hit = matcher.Match("Hello", "World", 200);

        Assert.NotNull(hit);
        Assert.Equal(1, hit!.Id);
    }

    [Fact]
    public void MatchesPrimaryArtistSegment()
    {
        var matcher = new SongMatcher(new[]
        {
            new MatchCandidate(7, "Hello", "A/B", 200),
        });

        Assert.Equal(7, matcher.Match("Hello", "A", 200)?.Id);
        Assert.Equal(7, matcher.Match("Hello", "B", 200)?.Id);
    }

    [Fact]
    public void TitleOnlyMatchRequiresTightDuration()
    {
        var matcher = new SongMatcher(new[]
        {
            new MatchCandidate(3, "Song", "Artist", 200),
        });

        // 单候选只有标题对得上时容差收紧到 2 秒。
        Assert.Null(matcher.Match("Song", "Nobody", 203));
        Assert.Equal(3, matcher.Match("Song", "Nobody", 201)?.Id);
    }

    [Fact]
    public void RejectsSameTitleDifferentArtistWhenAmbiguous()
    {
        var matcher = new SongMatcher(new[]
        {
            new MatchCandidate(1, "Song", "Artist A", 200),
            new MatchCandidate(2, "Song", "Artist B", 200),
        });

        Assert.Equal(2, matcher.Match("Song", "Artist B", 200)?.Id);
        Assert.Null(matcher.Match("Song", "Someone Else", 200));
    }

    [Fact]
    public void RejectsLiveVersionWithFarDuration()
    {
        var matcher = new SongMatcher(new[]
        {
            new MatchCandidate(4, "Song", "Artist", 300),
        });

        Assert.Null(matcher.Match("Song", "Artist", 200));
    }

    [Fact]
    public void MissingDurationIsNotARejectionCause()
    {
        var matcher = new SongMatcher(new[]
        {
            new MatchCandidate(5, "Song", "Artist", 300),
        });

        Assert.Equal(5, matcher.Match("Song", "Artist", 0)?.Id);
    }

    [Fact]
    public void EmptyTitleNeverMatches()
    {
        var matcher = new SongMatcher(new[] { new MatchCandidate(1, "", "A", 100) });
        Assert.Null(matcher.Match("", "A", 100));
    }
}

public class NeteasePlaylistLinkTests
{
    [Theory]
    [InlineData("3778678", "3778678")]
    [InlineData("https://music.163.com/playlist?id=3778678&userid=1", "3778678")]
    [InlineData("https://y.music.163.com/m/playlist?id=3778678&userid=1", "3778678")]
    [InlineData("分享歌单《热歌榜》: https://music.163.com/playlist?id=3778678 (来自@网易云音乐)", "3778678")]
    [InlineData("https://music.163.com/playlist/3778678", "3778678")]
    [InlineData("https://music.163.com/playlist/3778678?from=share", "3778678")]
    public void ParsesSupportedForms(string raw, string expected)
    {
        Assert.Equal(expected, NeteasePlaylistLink.Parse(raw));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("123")]
    [InlineData("https://music.163.com/user?id=3778678")]
    [InlineData("https://music.163.com/song?id=3778678")]
    [InlineData("https://music.163.com/album?id=3778678")]
    public void RejectsNonPlaylistForms(string raw)
    {
        Assert.Null(NeteasePlaylistLink.Parse(raw));
    }
}

public class LibraryInsightRulesTests
{
    [Theory]
    [InlineData(0, QualityBucket.Unknown)]
    [InlineData(-5, QualityBucket.Unknown)]
    [InlineData(320, QualityBucket.Kbps320)]
    [InlineData(300, QualityBucket.Kbps320)]
    [InlineData(299, QualityBucket.Kbps256)]
    [InlineData(240, QualityBucket.Kbps256)]
    [InlineData(192, QualityBucket.Kbps192)]
    [InlineData(160, QualityBucket.Kbps192)]
    [InlineData(128, QualityBucket.Kbps128)]
    [InlineData(100, QualityBucket.Kbps128)]
    [InlineData(99, QualityBucket.Other)]
    public void BucketThresholds(int bitrate, QualityBucket expected)
    {
        Assert.Equal(expected, LibraryInsightRules.QualityBucketOf(bitrate));
    }

    [Fact]
    public void SizeBucketsSortByBytesDescendingAndDropEmpty()
    {
        var stats = new[]
        {
            new SongStat("a", 100, 320, "A"),
            new SongStat("b", 50, 320, "A"),
            new SongStat("c", 30, 128, "B"),
            new SongStat("d", 0, 0, "B"),
        };

        IReadOnlyList<LibraryInsightRules.SizeBucket> buckets = LibraryInsightRules.SizeBuckets(stats);

        Assert.Equal(2, buckets.Count);
        Assert.Equal(QualityBucket.Kbps320, buckets[0].Bucket);
        Assert.Equal(150, buckets[0].Bytes);
        Assert.Equal(QualityBucket.Kbps128, buckets[1].Bucket);
        Assert.Equal(30, buckets[1].Bytes);
    }

    [Fact]
    public void QualityInsightSortsByCountDescending()
    {
        var stats = new[]
        {
            new SongStat("a", 1, 320, "A"),
            new SongStat("b", 1, 320, "A"),
            new SongStat("c", 1, 128, "B"),
        };

        IReadOnlyList<LibraryInsightRules.QualityCount> insight = LibraryInsightRules.QualityInsight(stats);

        Assert.Equal(QualityBucket.Kbps320, insight[0].Bucket);
        Assert.Equal(2, insight[0].Count);
        Assert.Equal(QualityBucket.Kbps128, insight[1].Bucket);
        Assert.Equal(1, insight[1].Count);
    }

    [Fact]
    public void ArtistInsightKeepsTopFivePlusOther()
    {
        var stats = Enumerable.Range(0, 7)
            .Select(index => new SongStat($"f{index}", 1, 320, index < 5 ? $"Artist {index}" : "Rare"))
            .ToArray();

        LibraryInsightRules.ArtistInsight insight = LibraryInsightRules.BuildArtistInsight(stats);

        Assert.Equal(5, insight.Top.Count);
        Assert.Equal(2, insight.Top[0].Count);
        Assert.Equal("Rare", insight.Top[0].Label);
        Assert.Equal(1, insight.OtherCount);
        Assert.Equal(7, insight.Total);
    }

    [Fact]
    public void ArtistInsightKeepsBlankArtistAsEmptyLabel()
    {
        var stats = new[] { new SongStat("a", 1, 320, "  ") };

        LibraryInsightRules.ArtistInsight insight = LibraryInsightRules.BuildArtistInsight(stats);

        Assert.Single(insight.Top);
        Assert.Equal("", insight.Top[0].Label);
        Assert.Equal(0, insight.OtherCount);
    }
}
