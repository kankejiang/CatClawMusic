using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Lyrics;
using CatClawMusic.Core.Models;
using Xunit;

namespace CatClawMusic.Tests.Core;

/// <summary>
/// 歌词在线匹配的纯规则：目标构造、标题归一化、候选打分排序、去重、插件源解析/匹配。
/// 全部对照 Android lyrico/search 的 LyricsRanking.kt / LyricoSongParser.kt / MediaScanRules.kt。
/// </summary>
public sealed class LyricsSearchTests
{
    // ---------- 目标构造（FromSong / SplitArtistTitle） ----------

    [Fact]
    public void FromSong_ConvertsSecondsToMillisecondsAndTrims()
    {
        var song = new Song
        {
            Title = " 晴天 ",
            Artist = " 周杰伦 ",
            Album = " 叶惠美 ",
            DurationSeconds = 269,
        };

        LyricsSearchTarget target = LyricsSearchRules.FromSong(song);

        Assert.Equal("晴天", target.Title);
        Assert.Equal("周杰伦", target.Artist);
        Assert.Equal("叶惠美", target.Album);
        Assert.Equal(269_000L, target.DurationMs);
    }

    [Fact]
    public void FromSong_SplitsArtistFromTitleOnlyWhenArtistMissing()
    {
        var missing = new Song { Title = "田馥甄 - 爱着爱着就永远", DurationSeconds = 240 };
        LyricsSearchTarget split = LyricsSearchRules.FromSong(missing);
        Assert.Equal("田馥甄", split.Artist);
        Assert.Equal("爱着爱着就永远", split.Title);

        var present = new Song { Title = "A - B", Artist = "C" };
        LyricsSearchTarget kept = LyricsSearchRules.FromSong(present);
        Assert.Equal("C", kept.Artist);
        Assert.Equal("A - B", kept.Title);
    }

    [Fact]
    public void FromSong_QueryTitleOverrideWins()
    {
        var song = new Song { Title = "原歌名", Artist = "歌手" };
        LyricsSearchTarget target = LyricsSearchRules.FromSong(song, "用户改过的歌名");
        Assert.Equal("用户改过的歌名", target.Title);
        Assert.Equal("歌手", target.Artist);
    }

    [Fact]
    public void SplitArtistTitle_RejectsTooLongLeftPartAndEmptySides()
    {
        Assert.Null(LyricsSearchRules.SplitArtistTitle("没有分隔符"));
        Assert.Null(LyricsSearchRules.SplitArtistTitle(" - 只有右边"));
        Assert.Null(LyricsSearchRules.SplitArtistTitle("歌手 - "));

        string longArtist = new string('长', 41);
        Assert.Null(LyricsSearchRules.SplitArtistTitle($"{longArtist} - 歌名"));

        Assert.Equal(("歌手", "歌名"), LyricsSearchRules.SplitArtistTitle("歌手 — 歌名"));
    }

    // ---------- 查询串清理（Windows 新增） ----------

    [Theory]
    [InlineData("七里香 (Live)", "七里香")]
    [InlineData("夜曲（伴奏）", "夜曲")]
    [InlineData("稻香 (feat. 某人)", "稻香")]
    [InlineData("晴天 (2003)", "晴天 (2003)")]
    [InlineData("(Live)", "(Live)")]
    [InlineData("A (Live) (Remastered)", "A")]
    public void CleanQueryTitle_StripsVersionSuffixesOnly(string input, string expected) =>
        Assert.Equal(expected, LyricsSearchRules.CleanQueryTitle(input));

    // ---------- 归一化 / 同步判定 ----------

    [Fact]
    public void Normalize_RemovesBracketsDashesAndCase_AlignedWithAndroid()
    {
        Assert.Equal("helloworldlive", LyricsSearchRules.Normalize("Hello - World (Live)"));
        Assert.Equal("周杰伦", LyricsSearchRules.Normalize("周杰伦！"));
        Assert.Equal("", LyricsSearchRules.Normalize(null));
    }

    [Fact]
    public void LooksSyncedLyrics_DetectsLrcAndEnhancedTimestamps()
    {
        Assert.True(LyricsSearchRules.LooksSyncedLyrics("[00:12.34]第一行"));
        Assert.True(LyricsSearchRules.LooksSyncedLyrics("<00:12.34>逐字"));
        Assert.False(LyricsSearchRules.LooksSyncedLyrics("没有时间戳的纯文本"));
        Assert.False(LyricsSearchRules.LooksSyncedLyrics(""));
    }

    // ---------- 候选打分（LyricsRanking.Score） ----------

    [Fact]
    public void Score_PerfectMatchIsAboveOne()
    {
        LyricsSearchTarget target = Target("七里香", "周杰伦", "七里香", 299_000);
        LyricsSearchCandidate candidate = Candidate(
            "七里香", "周杰伦", "七里香", 299_000, "[00:01.00]窗外的麻雀", synced: true);

        double? score = LyricsRanking.Score(target, candidate);

        // 0.45 + 0.25 + 0.10 + 0.20 + 0.12（同步加分）= 1.12
        Assert.NotNull(score);
        Assert.Equal(1.12, score!.Value, 6);
    }

    [Fact]
    public void Score_DropsCandidateWhenTitleAndDurationBothMismatch()
    {
        LyricsSearchTarget target = Target("Aurora", "", "", 200_000);
        LyricsSearchCandidate candidate = Candidate("完全不同的歌名", "", "", 260_000, "[00:01.00]x");

        Assert.Null(LyricsRanking.Score(target, candidate));
    }

    [Fact]
    public void Score_DropsWhenDurationUnknownAndTitleMismatch()
    {
        LyricsSearchTarget target = Target("Aurora", "", "", 0);
        LyricsSearchCandidate candidate = Candidate("不相关", "", "", 0, "纯文本");

        Assert.Null(LyricsRanking.Score(target, candidate));
    }

    [Fact]
    public void Score_KeepsCandidateWhenDurationsAreExactlyEqual()
    {
        LyricsSearchTarget target = Target("Aurora", "", "", 100_000);
        LyricsSearchCandidate candidate = Candidate("Zzz", "", "", 100_000, "纯文本");

        // 安卓的例外分支：durationDiff == 0 时即使歌名对不上也不淘汰
        double? score = LyricsRanking.Score(target, candidate);
        Assert.NotNull(score);
        Assert.Equal(0.5 * 0.25 + 0.5 * 0.10 + 1.0 * 0.20, score!.Value, 6);
    }

    [Fact]
    public void Score_DurationPenaltyIsLinearBetween15sAnd60s()
    {
        LyricsSearchTarget target = Target("Aurora", "", "", 200_000);
        LyricsSearchCandidate candidate = Candidate("Aurora", "", "", 230_000, "[00:01.00]x");

        double expected = 0.45 + 0.5 * 0.25 + 0.5 * 0.10 + (1.0 - 15_000.0 / 45_000.0) * 0.20;
        double? score = LyricsRanking.Score(target, candidate);

        Assert.NotNull(score);
        Assert.Equal(expected, score!.Value, 6);
    }

    [Fact]
    public void Score_SyncedAndWordByWordBonuses()
    {
        LyricsSearchTarget target = Target("Aurora", "", "", 200_000);
        LyricsSearchCandidate plain = Candidate("Aurora", "", "", 200_000, "纯文本");
        LyricsSearchCandidate synced = plain with { HasSyncedLyrics = true };
        LyricsSearchCandidate wordByWord = plain with { IsWordByWord = true };

        double plainScore = LyricsRanking.Score(target, plain)!.Value;
        double syncedScore = LyricsRanking.Score(target, synced)!.Value;
        double wordScore = LyricsRanking.Score(target, wordByWord)!.Value;

        Assert.Equal(0.12, syncedScore - plainScore, 6);
        Assert.Equal(0.25, wordScore - plainScore, 6);
    }

    // ---------- 排序（LyricsRanking.Rank） ----------

    [Fact]
    public void Rank_OrdersByScoreThenSyncedThenSourceName()
    {
        LyricsSearchTarget target = Target("七里香", "周杰伦", "七里香", 299_000);
        LyricsSearchCandidate synced = Candidate(
            "七里香", "周杰伦", "七里香", 299_000, "[00:01.00]a", synced: true);
        LyricsSearchCandidate plain = Candidate(
            "七里香", "周杰伦", "七里香", 299_000, "【00:01.00】b");
        LyricsSearchCandidate versioned = Candidate(
            "七里香 (Live)", "", "", 299_000, "纯文本");

        IReadOnlyList<LyricsSearchCandidate> ranked =
            LyricsRanking.Rank(target, new[] { versioned, plain, synced });

        Assert.Equal(3, ranked.Count);
        Assert.Equal(synced.LyricsText, ranked[0].LyricsText);
        Assert.Equal(plain.LyricsText, ranked[1].LyricsText);
        Assert.Equal(versioned.LyricsText, ranked[2].LyricsText);
        Assert.True(ranked[0].Score > ranked[1].Score);
        Assert.All(ranked, c => Assert.True(c.Score > 0));
    }

    [Fact]
    public void Rank_IsStableForIdenticalKeys()
    {
        LyricsSearchTarget target = Target("Aurora", "", "", 200_000);
        LyricsSearchCandidate first = Candidate("Aurora", "", "", 200_000, "第一行");
        LyricsSearchCandidate second = Candidate("Aurora", "", "", 200_000, "第二行");

        IReadOnlyList<LyricsSearchCandidate> ranked =
            LyricsRanking.Rank(target, new[] { first, second });

        Assert.Equal("第一行", ranked[0].LyricsText);
        Assert.Equal("第二行", ranked[1].LyricsText);
    }

    // ---------- 去重 ----------

    [Fact]
    public void Dedupe_KeepsFirstOfSameSourceAndFirstLine()
    {
        LyricsSearchCandidate a = Candidate("A", "", "", 1_000, "[00:01.00]同\n[00:02.00]一");
        LyricsSearchCandidate duplicate = Candidate("B", "", "", 2_000, "[00:01.00]同\n[00:02.00]二");
        LyricsSearchCandidate otherLine = Candidate("A", "", "", 1_000, "[00:01.00]不同");
        LyricsSearchCandidate otherSource = Candidate("A", "other", "", 1_000, "[00:01.00]同") with
        {
            SourceId = "plugin-x",
        };

        IReadOnlyList<LyricsSearchCandidate> deduped =
            LyricsRanking.Dedupe(new[] { a, duplicate, otherLine, otherSource });

        Assert.Equal(3, deduped.Count);
        Assert.Equal("A", deduped[0].TrackTitle);
        Assert.Equal("plugin-x", deduped[2].SourceId);
    }

    // ---------- 插件源解析 / 匹配 ----------

    [Fact]
    public void LyricoSongParser_ParsesArrayAndNormalizesDurations()
    {
        const string json = """
            [
              {"id": 123, "title": "晴天", "artist": "周杰伦", "album": "叶惠美", "duration": "269.5", "picUrl": "http://x/y.jpg"},
              {"id": "a1", "title": "B", "duration": 245000},
              {"id": "", "title": ""},
              {"ignored": true}
            ]
            """;

        IReadOnlyList<LyricoSongHit> hits = LyricoSongParser.Parse(json);

        Assert.Equal(2, hits.Count);
        Assert.Equal("123", hits[0].Id);
        Assert.Equal(269_500L, hits[0].DurationMs);
        Assert.Equal("http://x/y.jpg", hits[0].PicUrl);
        Assert.Contains("\"title\": \"晴天\"", hits[0].RawJson);
        Assert.Equal(245_000L, hits[1].DurationMs);
    }

    [Fact]
    public void LyricoSongParser_ReturnsEmptyForInvalidInput()
    {
        Assert.Empty(LyricoSongParser.Parse(null));
        Assert.Empty(LyricoSongParser.Parse(""));
        Assert.Empty(LyricoSongParser.Parse("不是 JSON"));
        Assert.Empty(LyricoSongParser.Parse("{\"id\":1}"));
    }

    [Theory]
    [InlineData("123.4", 123_400L)]
    [InlineData("245000", 245_000L)]
    [InlineData("-5", 0L)]
    [InlineData("abc", 0L)]
    public void LyricoSongParser_ParseDurationTreatsSmallValuesAsSeconds(string raw, long expected) =>
        Assert.Equal(expected, LyricoSongParser.ParseDuration(raw));

    [Fact]
    public void LyricoSongMatcher_PicksBestAboveThreshold()
    {
        LyricsSearchTarget target = Target("晴天", "周杰伦", "", 269_000);
        var good = new LyricoSongHit("1", "晴天", "周杰伦", "", 269_000, "", "{}");
        var weak = new LyricoSongHit("2", "晴天", "别的歌手", "", 100_000, "", "{}");

        Assert.Equal(1.0, LyricoSongMatcher.Score(target, good), 6);
        Assert.True(LyricoSongMatcher.Score(target, good) > LyricoSongMatcher.Score(target, weak));
        Assert.Same(good, LyricoSongMatcher.PickBest(target, new[] { weak, good }));
    }

    [Fact]
    public void LyricoSongMatcher_RejectsWeakMatches()
    {
        LyricsSearchTarget target = Target("Aurora", "", "", 0);
        var poor = new LyricoSongHit("1", "Zzz", "", "", 0, "", "{}");

        // 0.55*0 + 0.30*0.5 + 0.15*0.5 = 0.225 < 0.5
        Assert.True(LyricoSongMatcher.Score(target, poor) < LyricoSongMatcher.MinScore);
        Assert.Null(LyricoSongMatcher.PickBest(target, new[] { poor }));
    }

    // ---------- helpers ----------

    private static LyricsSearchTarget Target(
        string title,
        string artist,
        string album,
        long durationMs) => new(title, artist, album, durationMs);

    private static LyricsSearchCandidate Candidate(
        string title,
        string artist,
        string album,
        long durationMs,
        string text,
        bool synced = false) => new()
        {
            SourceId = "lrclib",
            SourceName = "LRCLIB",
            TrackTitle = title,
            Artist = artist,
            Album = album,
            DurationMs = durationMs,
            LyricsText = text,
            HasSyncedLyrics = synced,
        };
}
