using CatClawMusic.Core.Lyrics;
using Xunit;

namespace CatClawMusic.Tests.Core;

/// <summary>
/// 歌词规则引擎：默认值、字符映射、艺人拆分、清洗、组合顺序、只读快照与去重预留函数。
/// 语义逐条对齐 Android <c>LyricoSettings.kt</c> / <c>LyricsSettingsApplier.kt</c>。
/// </summary>
public sealed class LyricsRuleEngineTests
{
    // ---------- 构造辅助 ----------

    private static Lyrics LyricsOf(params string[] texts) => new()
    {
        Lines = texts.Select(text => new LyricLine { Text = text }).ToList(),
    };

    private static Lyrics WithMetadata(string? title = null, string? artist = null, string? album = null) => new()
    {
        Metadata = new LyricsMetadata { Title = title, Artist = artist, Album = album },
        Lines = new List<LyricLine>(),
    };

    /// <summary>五条规则全关（注意 <c>DedupeTimestamps</c> 默认是 true，必须显式关掉）。</summary>
    private static LyricsCleanupRules NoCleanup() => new()
    {
        RemoveCreditLines = false,
        RemoveEmptyLines = false,
        TrimLines = false,
        RemoveMetadataTags = false,
        DedupeTimestamps = false,
    };

    // ---------- 默认值 ----------

    [Fact]
    public void DefaultsMatchAndroid()
    {
        var editFields = new EditFieldVisibility();
        Assert.True(editFields.AlbumArtist);
        Assert.True(editFields.Genre);
        Assert.True(editFields.Date);
        Assert.True(editFields.TrackNumber);
        Assert.False(editFields.DiscNumber);
        Assert.False(editFields.Composer);
        Assert.False(editFields.Lyricist);
        Assert.False(editFields.Comment);

        var cleanup = new LyricsCleanupRules();
        Assert.False(cleanup.RemoveCreditLines);
        Assert.True(cleanup.RemoveEmptyLines);
        Assert.True(cleanup.TrimLines);
        Assert.False(cleanup.RemoveMetadataTags);
        Assert.True(cleanup.DedupeTimestamps);
        Assert.False(cleanup.IsNoOp); // 默认就有 trim + 去空行

        var split = new ArtistSplitConfig();
        Assert.False(split.Enabled);
        Assert.Equal(new[] { "/", "&", "、", "；", ";", "feat.", "ft." }, split.Separators);
        Assert.Equal("/", split.JoinSeparator);

        var mapping = new CharacterMapping();
        Assert.False(mapping.Enabled);
        Assert.Empty(mapping.Pairs);

        var settings = new LyricsSettings();
        Assert.Equal("PLAIN", settings.DefaultLyricsFormat);
        Assert.False(settings.DefaultOverwrite);
        Assert.False(settings.ArtistSplit.Enabled);
        Assert.False(settings.CharacterMapping.Enabled);
        Assert.True(settings.Cleanup.TrimLines);
    }

    // ---------- 字段可见性 ----------

    [Fact]
    public void EditFieldVisibilityIsVisibleAndToggle()
    {
        var visibility = new EditFieldVisibility();

        Assert.True(visibility.IsVisible("albumArtist"));
        Assert.False(visibility.IsVisible("discNumber"));
        Assert.True(visibility.IsVisible("title")); // 必显字段/未知 key
        Assert.True(visibility.IsVisible(""));

        EditFieldVisibility toggled = visibility.Toggle("discNumber", true).Toggle("albumArtist", false);

        Assert.True(toggled.DiscNumber);
        Assert.False(toggled.AlbumArtist);
        Assert.True(toggled.Genre); // 其它字段不受影响
        Assert.Same(visibility, visibility.Toggle("unknown", true));
    }

    // ---------- 字符映射 ----------

    [Fact]
    public void CharacterMappingPrefersLongestKeyAndSkipsBlankKeys()
    {
        var mapping = new CharacterMapping
        {
            Enabled = true,
            Pairs = new Dictionary<string, string>
            {
                ["abc"] = "X",
                ["ab"] = "Y",
                [""] = "Z", // 空键跳过
            },
        };

        Assert.Equal("X", mapping.Convert("abc"));
        Assert.Equal("Yd", mapping.Convert("abd")); // "ab" 命中，"abc" 不命中
        Assert.Equal("Y", mapping.Convert("ab"));
        Assert.Equal("", mapping.Convert(null));
    }

    [Fact]
    public void CharacterMappingDisabledOrEmptyReturnsTextUnchanged()
    {
        Assert.Equal("初音ミク", new CharacterMapping().Convert("初音ミク"));
        Assert.Equal(
            "初音ミク",
            new CharacterMapping { Enabled = true }.Convert("初音ミク"));
    }

    // ---------- 清洗 ----------

    [Fact]
    public void CleanReturnsSameReferenceWhenAllRulesOff()
    {
        Lyrics lyrics = LyricsOf("  带着空白  ");
        Assert.Same(lyrics, LyricsRuleEngine.Clean(lyrics, NoCleanup()));
    }

    [Fact]
    public void CleanTrimsTextTranslationAndRoma()
    {
        var lyrics = new Lyrics
        {
            Lines = new List<LyricLine>
            {
                new() { Text = "  正文  ", Translation = "  译文  ", Roma = "  roma  " },
            },
        };

        Lyrics cleaned = LyricsRuleEngine.Clean(lyrics, new LyricsCleanupRules
        {
            TrimLines = true,
            RemoveEmptyLines = false,
            DedupeTimestamps = false,
        });

        LyricLine line = Assert.Single(cleaned.Lines);
        Assert.Equal("正文", line.Text);
        Assert.Equal("译文", line.Translation);
        Assert.Equal("roma", line.Roma);
        // 入参未被修改
        Assert.Equal("  正文  ", lyrics.Lines[0].Text);
    }

    [Fact]
    public void CleanRemovesCreditLines()
    {
        Lyrics lyrics = LyricsOf("作词：某人", " 作曲 : 某人", "编曲：某人", "正文一", "正文二");

        Lyrics cleaned = LyricsRuleEngine.Clean(lyrics, new LyricsCleanupRules
        {
            RemoveCreditLines = true,
            RemoveEmptyLines = false,
            TrimLines = true,
            DedupeTimestamps = false,
        });

        Assert.Equal(new[] { "正文一", "正文二" }, cleaned.Lines.Select(line => line.Text));
    }

    [Fact]
    public void CleanRemovesOnlyStandaloneMetadataTagLines()
    {
        Lyrics lyrics = LyricsOf("[ti:歌名]", "[ar:歌手]", "[offset:1000]", "[TI:大写]", "[00:12.34]正文", "正文[ti:x]");

        Lyrics cleaned = LyricsRuleEngine.Clean(lyrics, new LyricsCleanupRules
        {
            RemoveMetadataTags = true,
            RemoveEmptyLines = false,
            TrimLines = true,
            DedupeTimestamps = false,
        });

        Assert.Equal(new[] { "[00:12.34]正文", "正文[ti:x]" }, cleaned.Lines.Select(line => line.Text));
    }

    [Fact]
    public void CleanRemovesEmptyLinesOnlyByPrimaryText()
    {
        var lyrics = new Lyrics
        {
            Lines = new List<LyricLine>
            {
                new() { Text = "a" },
                new() { Text = "" },
                new() { Text = "   " },
                new() { Text = "b", Translation = "译" },
                new() { Text = "c", Translation = "   " }, // 原文有内容 → 保留，译文转 null
            },
        };

        Lyrics cleaned = LyricsRuleEngine.Clean(lyrics, new LyricsCleanupRules
        {
            RemoveEmptyLines = true,
            TrimLines = true,
            DedupeTimestamps = false,
        });

        Assert.Equal(new[] { "a", "b", "c" }, cleaned.Lines.Select(line => line.Text));
        Assert.Equal("译", cleaned.Lines[1].Translation);
        Assert.Null(cleaned.Lines[2].Translation);
    }

    [Fact]
    public void CleanBlanksTranslationsWheneverAnyRuleIsActive()
    {
        var lyrics = new Lyrics
        {
            Lines = new List<LyricLine>
            {
                new() { Text = "text", Translation = "   ", Roma = "\t" },
            },
        };

        Lyrics cleaned = LyricsRuleEngine.Clean(lyrics, new LyricsCleanupRules
        {
            TrimLines = false,
            RemoveEmptyLines = false,
            RemoveCreditLines = true, // 只为让规则集非空；Android 只有规则全关才整体短路
            DedupeTimestamps = false,
        });

        LyricLine line = Assert.Single(cleaned.Lines);
        Assert.Null(line.Translation);
        Assert.Null(line.Roma);
    }

    [Fact]
    public void CleanIgnoresDedupeTimestampsFlagLikeAndroid()
    {
        // Android applyTo 完全忽略 dedupeTimestamps：只开它时既不短路，也不会真的去重
        var rules = new LyricsCleanupRules
        {
            RemoveCreditLines = false,
            RemoveEmptyLines = false,
            TrimLines = false,
            RemoveMetadataTags = false,
            DedupeTimestamps = true,
        };
        Assert.False(rules.IsNoOp);

        var lyrics = new Lyrics
        {
            Lines = new List<LyricLine>
            {
                new() { StartMs = 1000, Text = "a" },
                new() { StartMs = 1000, Text = "a" },
            },
        };

        Lyrics cleaned = LyricsRuleEngine.Clean(lyrics, rules);

        Assert.NotSame(lyrics, cleaned); // 非全关 → 返回新对象
        Assert.Equal(2, cleaned.Lines.Count); // 重复行仍在（去重未接线）
    }

    [Fact]
    public void CleanCopiesMetadataAndKeepsExtraFields()
    {
        var lyrics = new Lyrics
        {
            Metadata = new LyricsMetadata
            {
                Title = "标题", Artist = "歌手", Album = "专辑", Author = "作者", Maker = "工具", Version = "v1",
            },
            HasPerLineAlignment = true,
            Lines = new List<LyricLine>
            {
                new()
                {
                    StartMs = 1200,
                    Text = " 正文 ",
                    Alignment = (int)LineAlignment.Left,
                    SecondaryText = "旁白",
                    IsBackingVocal = true,
                    SingerName = "A",
                },
            },
        };

        Lyrics cleaned = LyricsRuleEngine.Clean(lyrics, new LyricsCleanupRules { TrimLines = true, RemoveEmptyLines = false, DedupeTimestamps = false });

        Assert.NotSame(lyrics.Metadata, cleaned.Metadata);
        Assert.Equal("作者", cleaned.Metadata.Author);
        Assert.Equal("工具", cleaned.Metadata.Maker);
        Assert.Equal("v1", cleaned.Metadata.Version);
        Assert.True(cleaned.HasPerLineAlignment);

        LyricLine line = Assert.Single(cleaned.Lines);
        Assert.Equal(1200, line.StartMs);
        Assert.Equal((int)LineAlignment.Left, line.Alignment);
        Assert.Equal("旁白", line.SecondaryText);
        Assert.True(line.IsBackingVocal);
        Assert.Equal("A", line.SingerName);
    }

    [Fact]
    public void CleanToleratesEmptyLyrics()
    {
        Lyrics cleaned = LyricsRuleEngine.Clean(new Lyrics(), new LyricsCleanupRules());
        Assert.Empty(cleaned.Lines);
        Assert.NotNull(cleaned.Metadata);
    }

    // ---------- 预览用 CleanLineTexts ----------

    [Fact]
    public void CleanLineTextsAppliesSameRules()
    {
        var rules = new LyricsCleanupRules
        {
            RemoveCreditLines = true,
            RemoveEmptyLines = true,
            TrimLines = true,
            RemoveMetadataTags = true,
            DedupeTimestamps = false,
        };

        List<string> cleaned = LyricsRuleEngine.CleanLineTexts(
            new[] { " 作词：某人 ", "[ti:x]", "", " 正文 ", "   " },
            rules);

        Assert.Equal(new[] { "正文" }, cleaned);
    }

    [Fact]
    public void CleanLineTextsHandlesNullAndNoRules()
    {
        Assert.Empty(LyricsRuleEngine.CleanLineTexts(null, new LyricsCleanupRules()));
        Assert.Equal(
            new[] { "  不裁剪  ", "" },
            LyricsRuleEngine.CleanLineTexts(new[] { "  不裁剪  ", "" }, NoCleanup()));
    }

    // ---------- 字符映射 ----------

    [Fact]
    public void MapCharactersConvertsMetadataAndLines()
    {
        var lyrics = new Lyrics
        {
            Metadata = new LyricsMetadata
            {
                Title = "ミク", Artist = "初音ミク", Album = "アルバム", Author = "作者", Maker = "工具", Version = "mid",
            },
            Lines = new List<LyricLine>
            {
                new()
                {
                    StartMs = 500,
                    Text = "ミク",
                    Translation = "ミク译",
                    Roma = "miku",
                    WordTimestamps = new[] { new WordTimestamp("ミ", 0, 100) },
                },
            },
        };
        var mapping = new CharacterMapping
        {
            Enabled = true,
            Pairs = new Dictionary<string, string> { ["ミク"] = "Miku" },
        };

        Lyrics mapped = LyricsRuleEngine.MapCharacters(lyrics, mapping);

        Assert.Equal("Miku", mapped.Metadata.Title);
        Assert.Equal("初音Miku", mapped.Metadata.Artist);
        Assert.Equal("アルバム", mapped.Metadata.Album); // 未被映射命中
        Assert.Equal("作者", mapped.Metadata.Author); // Android 只映射 title/artist/album
        Assert.Equal("工具", mapped.Metadata.Maker);
        Assert.Equal("mid", mapped.Metadata.Version);

        LyricLine line = Assert.Single(mapped.Lines);
        Assert.Equal("Miku", line.Text);
        Assert.Equal("Miku译", line.Translation);
        Assert.Equal("miku", line.Roma); // 大小写不同不命中
        Assert.Equal(500, line.StartMs);
        Assert.Single(line.WordTimestamps!);

        // 入参未被修改
        Assert.Equal("ミク", lyrics.Metadata.Title);
        Assert.Equal("ミク", lyrics.Lines[0].Text);
    }

    [Fact]
    public void MapCharactersReturnsSameReferenceWhenDisabledOrEmpty()
    {
        Lyrics lyrics = LyricsOf("ミク");
        Assert.Same(lyrics, LyricsRuleEngine.MapCharacters(lyrics, new CharacterMapping()));
        Assert.Same(lyrics, LyricsRuleEngine.MapCharacters(
            lyrics, new CharacterMapping { Enabled = true }));
    }

    // ---------- 艺人拆分 ----------

    [Fact]
    public void SplitArtistNamesHandlesSeparatorsAndFeat()
    {
        var config = new ArtistSplitConfig { Enabled = true };

        Assert.Equal(new[] { "A", "B" }, LyricsRuleEngine.SplitArtistNames("A feat. B", config));
        Assert.Equal(new[] { "A", "B" }, LyricsRuleEngine.SplitArtistNames("A FEAT. B", config));
        Assert.Equal(
            new[] { "A", "B", "C", "D", "E" },
            LyricsRuleEngine.SplitArtistNames("A & B、C;D / E", config));
        Assert.Equal(new[] { "A" }, LyricsRuleEngine.SplitArtistNames("A/A", config)); // 保序去重
        Assert.Empty(LyricsRuleEngine.SplitArtistNames("   ", config));
        Assert.Empty(LyricsRuleEngine.SplitArtistNames(null, config));
    }

    [Fact]
    public void SplitArtistNamesHonoursCustomSeparators()
    {
        var config = new ArtistSplitConfig
        {
            Enabled = true,
            Separators = new[] { "&", "-" },
            JoinSeparator = "+",
        };

        Assert.Equal(new[] { "A/B", "C" }, LyricsRuleEngine.SplitArtistNames("A/B & C", config));
        Assert.Equal(new[] { "A", "B" }, LyricsRuleEngine.SplitArtistNames("A-B", config));

        // Android 的 isBlank 判断：空白分隔符会被跳过（空格太容易误拆）
        Assert.Equal(
            new[] { "A B" },
            LyricsRuleEngine.SplitArtistNames("A B", new ArtistSplitConfig
            {
                Enabled = true,
                Separators = new[] { " " },
            }));
    }

    [Fact]
    public void SplitArtistsOnlyRewritesMetadataArtist()
    {
        var lyrics = new Lyrics
        {
            Metadata = new LyricsMetadata { Title = "歌", Artist = "A feat. B", Album = "专" },
            Lines = new List<LyricLine> { new() { Text = "正文" } },
            HasPerLineAlignment = true,
        };

        Lyrics split = LyricsRuleEngine.SplitArtists(lyrics, new ArtistSplitConfig { Enabled = true });

        Assert.Equal("A/B", split.Metadata.Artist);
        Assert.Equal("歌", split.Metadata.Title);
        Assert.Equal("专", split.Metadata.Album);
        Assert.Same(lyrics.Lines, split.Lines); // 只换 artist，行数据共享
        Assert.True(split.HasPerLineAlignment);
        Assert.Equal("A feat. B", lyrics.Metadata.Artist); // 入参未改
    }

    [Fact]
    public void SplitArtistsUsesJoinSeparator()
    {
        var lyrics = WithMetadata(artist: "A/B/C");
        Lyrics split = LyricsRuleEngine.SplitArtists(lyrics, new ArtistSplitConfig
        {
            Enabled = true,
            JoinSeparator = " + ",
        });

        Assert.Equal("A + B + C", split.Metadata.Artist);
    }

    [Fact]
    public void SplitArtistsReturnsSameReferenceWhenNothingToSplit()
    {
        Lyrics disabled = WithMetadata(artist: "A/B");
        Assert.Same(disabled, LyricsRuleEngine.SplitArtists(disabled, new ArtistSplitConfig()));

        Lyrics single = WithMetadata(artist: "单个艺人");
        Assert.Same(single, LyricsRuleEngine.SplitArtists(single, new ArtistSplitConfig { Enabled = true }));

        Lyrics noArtist = WithMetadata(title: "只有标题");
        Assert.Same(noArtist, LyricsRuleEngine.SplitArtists(noArtist, new ArtistSplitConfig { Enabled = true }));
    }

    // ---------- 规则顺序 ----------

    [Fact]
    public void ApplyToReturnsSameReferenceWhenEverythingOff()
    {
        Lyrics lyrics = LyricsOf("  正文  ");
        var settings = new LyricsSettings
        {
            Cleanup = NoCleanup(),
        };

        Assert.Same(lyrics, LyricsRuleEngine.ApplyTo(lyrics, settings));
    }

    [Fact]
    public void ApplyToRunsMappingThenSplitThenClean()
    {
        var settings = new LyricsSettings
        {
            CharacterMapping = new CharacterMapping
            {
                Enabled = true,
                Pairs = new Dictionary<string, string> { ["ミク"] = "Miku" },
            },
            ArtistSplit = new ArtistSplitConfig { Enabled = true },
            Cleanup = new LyricsCleanupRules
            {
                TrimLines = true,
                RemoveEmptyLines = true,
                RemoveCreditLines = true,
                RemoveMetadataTags = true,
                DedupeTimestamps = false,
            },
        };
        var lyrics = new Lyrics
        {
            Metadata = new LyricsMetadata { Title = "ミク", Artist = "A feat. B" },
            Lines = new List<LyricLine>
            {
                new() { Text = "  作词：某人  " },
                new() { Text = "[ti:歌名]" },
                new() { Text = "" },
                new() { Text = " ミク正文 " },
            },
        };

        Lyrics result = LyricsRuleEngine.ApplyTo(lyrics, settings);

        Assert.Equal("Miku", result.Metadata.Title);
        Assert.Equal("A/B", result.Metadata.Artist);
        Assert.Equal(new[] { "Miku正文" }, result.Lines.Select(line => line.Text));
    }

    [Fact]
    public void MappingRunsBeforeSplitSoNewSeparatorsAreSeen()
    {
        var settings = new LyricsSettings
        {
            CharacterMapping = new CharacterMapping
            {
                Enabled = true,
                Pairs = new Dictionary<string, string> { ["&"] = "/" },
            },
            ArtistSplit = new ArtistSplitConfig
            {
                Enabled = true,
                Separators = new[] { "/" }, // 不认识 "&"，只能靠前面的映射造出 "/"
                JoinSeparator = "+",
            },
            Cleanup = NoCleanup(),
        };

        Lyrics result = LyricsRuleEngine.ApplyTo(WithMetadata(artist: "A&B"), settings);

        Assert.Equal("A+B", result.Metadata.Artist);
    }

    [Fact]
    public void MappingRunsBeforeCleanSoMappedCreditLinesAreRemoved()
    {
        var settings = new LyricsSettings
        {
            CharacterMapping = new CharacterMapping
            {
                Enabled = true,
                Pairs = new Dictionary<string, string> { ["ABC"] = "作词：某人" },
            },
            Cleanup = new LyricsCleanupRules
            {
                RemoveCreditLines = true,
                TrimLines = true,
                RemoveEmptyLines = false,
                DedupeTimestamps = false,
            },
        };

        Lyrics result = LyricsRuleEngine.ApplyTo(LyricsOf("ABC", "正文"), settings);

        Assert.Equal(new[] { "正文" }, result.Lines.Select(line => line.Text));
    }

    // ---------- 去重时间戳（Windows 预留） ----------

    [Fact]
    public void DedupeTimestampsRemovesExactDuplicateLinesKeepingFirst()
    {
        var lyrics = new Lyrics
        {
            Lines = new List<LyricLine>
            {
                new() { StartMs = 1000, Text = "a" },
                new() { StartMs = 1000, Text = "a" },
                new() { StartMs = 2000, Text = "b" },
                new() { StartMs = 1000, Text = "c" }, // 同时间戳不同文本：保留
            },
        };

        Lyrics deduped = LyricsRuleEngine.DedupeTimestamps(lyrics);

        Assert.Equal(new[] { "a", "b", "c" }, deduped.Lines.Select(line => line.Text));
        Assert.Equal(new long[] { 1000, 2000, 1000 }, deduped.Lines.Select(line => line.StartMs));
        Assert.Equal(4, lyrics.Lines.Count); // 入参未被修改
    }

    [Fact]
    public void DedupeTimestampsReturnsSameReferenceWhenNoDuplicates()
    {
        Lyrics lyrics = new Lyrics
        {
            Lines = new List<LyricLine>
            {
                new() { StartMs = 1000, Text = "a" },
                new() { StartMs = 2000, Text = "a" },
            },
        };

        Assert.Same(lyrics, LyricsRuleEngine.DedupeTimestamps(lyrics));
    }
}
