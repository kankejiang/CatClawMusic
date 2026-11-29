using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Batch;
using CatClawMusic.Core.Lyrics;
using CatClawMusic.Core.Settings;
using CatClawMusic.Data;
using CatClawMusic.Data.Batch;
using CatClawMusic.Data.Lyrics;
using CatClawMusic.Data.Repositories;
using CatClawMusic.Data.Settings;
using CatClawMusic.Data.SongTools;
using Xunit;

namespace CatClawMusic.Tests.Data;

/// <summary>
/// 歌词规则设置持久化 + 批量转格式/匹配歌词/歌曲工具写词套用规则。
/// 覆盖：settings.json 往返/重置/坏配置回退、默认规则（trim+删空行、保留制作人员行）、
/// 开启删制作人员行、字符映射、艺人拆分、设置未注册时原样写回、批量两条写词路径与歌曲工具同一函数。
/// </summary>
public sealed class LyricsSettingsTests
{
    // ── 临时文件与测试数据库 ───────────────────────────────────────────────

    private static string TempRoot(string prefix) => TestPaths.TempDirectory(prefix);

    private static void Cleanup(string root)
    {
        try
        {
            Directory.Delete(root, recursive: true);
        }
        catch (Exception)
        {
            // 清理失败不影响结果
        }
    }

    private static string CreateDummyAudio(string directory, string name)
    {
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, name);
        File.WriteAllBytes(path, new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 });
        return path;
    }

    /// <summary>带制作人员行 + 空行 + 首尾空格 + 待映射字符的脏 LRC。</summary>
    private const string DirtyLrc = """
        [ti:夜航西飞]
        [ar:陈粒 feat. 某某]
        [00:01.00]  夜航西飞  
        [00:02.00]作词：某人
        [00:03.00]
        [00:04.00]妳好
        [00:05.00][ti:行内标签]
        """;

    private sealed class FakeTagEditor : ITagEditor
    {
        public string? EmbeddedLyrics { get; set; }
        public string? WrittenEmbeddedLyrics { get; private set; }
        public int WriteCalls { get; private set; }
        public TagEditResult WriteResult { get; set; } = TagEditResult.Success("ok");

        public Task<TagReadResult> ReadAsync(string filePath, CancellationToken ct = default)
            => Task.FromResult(TagReadResult.Success(new EditableTags()));

        public Task<TagEditResult> WriteAsync(
            string filePath, EditableTags edited, bool onlyFillMissing = false, CancellationToken ct = default)
            => Task.FromResult(TagEditResult.Success("ok"));

        public Task<string?> ReadEmbeddedLyricsAsync(string filePath, CancellationToken ct = default)
            => Task.FromResult(EmbeddedLyrics);

        public Task<TagEditResult> WriteEmbeddedLyricsAsync(
            string filePath, string lyricsText, CancellationToken ct = default)
        {
            WriteCalls++;
            WrittenEmbeddedLyrics = lyricsText;
            return Task.FromResult(WriteResult);
        }

        public Task<bool> HasEmbeddedPictureAsync(string filePath, CancellationToken ct = default)
            => Task.FromResult(false);
    }

    private sealed class FakeLyricsSearch : ILyricsSearchService
    {
        public LyricsSearchCandidate? ExactCandidate { get; set; }
        public string? LastError => null;

        public Task<IReadOnlyList<LyricsSearchCandidate>> SearchAsync(
            LyricsSearchTarget target, int limit = 20, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<LyricsSearchCandidate>>(
                ExactCandidate is null ? Array.Empty<LyricsSearchCandidate>() : new[] { ExactCandidate });

        public Task<LyricsSearchCandidate?> GetExactAsync(
            LyricsSearchTarget target, CancellationToken ct = default) =>
            Task.FromResult(ExactCandidate);
    }

    private static async Task<LyricsSettingsStore> StoreAsync(TestDatabase test, LyricsSettings? settings = null)
    {
        var store = new LyricsSettingsStore(new JsonSettingsStore(test.Paths));
        if (settings is not null) await store.SaveAsync(settings);
        return store;
    }

    private static BatchItemRequest LyricsRequest(string filePath, string title = "夜航西飞", string artist = "陈粒")
        => new(1, title, artist, Album: "", TrackNumber: 0, Year: 0, FilePath: filePath, DurationSeconds: 180);

    private static int SeedSong(TestDatabase test, string filePath)
    {
        using var connection = test.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO Songs (Title, Duration, FilePath, FileSize, Bitrate, DateAdded, DateModified,
                               Source, Protocol, MediaStoreId)
            VALUES ('夜航西飞', 180, $path, 1024, 320, 1000, 1000, 0, 0, 0);
            SELECT last_insert_rowid();
            """;
        cmd.Parameters.AddWithValue("$path", filePath);
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    // ── 一、持久化 ───────────────────────────────────────────────────────────

    [Fact]
    public async Task DefaultsComeFromLyricsSettingsRecord()
    {
        using var test = new TestDatabase();
        LyricsSettingsStore store = await StoreAsync(test);

        LyricsSettings settings = await store.GetAsync();

        Assert.True(settings.Cleanup.TrimLines);
        Assert.True(settings.Cleanup.RemoveEmptyLines);
        Assert.True(settings.Cleanup.DedupeTimestamps);
        Assert.False(settings.Cleanup.RemoveCreditLines);
        Assert.False(settings.Cleanup.RemoveMetadataTags);
        Assert.False(settings.ArtistSplit.Enabled);
        Assert.False(settings.CharacterMapping.Enabled);
        Assert.Equal("PLAIN", settings.DefaultLyricsFormat);
        Assert.False(settings.DefaultOverwrite);
    }

    [Fact]
    public async Task SaveAndReloadRoundTripsAllFields()
    {
        using var test = new TestDatabase();
        var json = new JsonSettingsStore(test.Paths);
        var store = new LyricsSettingsStore(json);
        var custom = new LyricsSettings
        {
            Cleanup = new LyricsCleanupRules
            {
                RemoveCreditLines = true,
                RemoveEmptyLines = false,
                TrimLines = false,
                RemoveMetadataTags = true,
            },
            ArtistSplit = new ArtistSplitConfig
            {
                Enabled = true,
                Separators = new[] { "/", "feat." },
                JoinSeparator = " & ",
            },
            CharacterMapping = new CharacterMapping
            {
                Enabled = true,
                Pairs = new Dictionary<string, string> { ["妳"] = "你", ["陳"] = "陈" },
            },
            EditFields = new EditFieldVisibility { Composer = true, DiscNumber = true },
            DefaultLyricsFormat = "TTML",
            DefaultOverwrite = true,
        };

        await store.SaveAsync(custom);
        // 新实例走真实 JSON 读回（路径与磁盘往返）
        var reloaded = new LyricsSettingsStore(json);
        LyricsSettings loaded = await reloaded.GetAsync();

        Assert.True(loaded.Cleanup.RemoveCreditLines);
        Assert.False(loaded.Cleanup.TrimLines);
        Assert.True(loaded.Cleanup.RemoveMetadataTags);
        Assert.True(loaded.ArtistSplit.Enabled);
        Assert.Equal(new[] { "/", "feat." }, loaded.ArtistSplit.Separators);
        Assert.Equal(" & ", loaded.ArtistSplit.JoinSeparator);
        Assert.True(loaded.CharacterMapping.Enabled);
        Assert.Equal("你", loaded.CharacterMapping.Pairs["妳"]);
        Assert.True(loaded.EditFields.Composer);
        Assert.Equal("TTML", loaded.DefaultLyricsFormat);
        Assert.True(loaded.DefaultOverwrite);
    }

    [Fact]
    public async Task SavePreservesOtherAppSettingsFields()
    {
        using var test = new TestDatabase();
        var json = new JsonSettingsStore(test.Paths);
        await json.SaveAsync(new AppSettings { Volume = 0.5f, Theme = "Light" });
        var store = new LyricsSettingsStore(json);

        await store.SaveAsync(new LyricsSettings { DefaultOverwrite = true });
        AppSettings reloaded = await json.LoadAsync();

        Assert.Equal(0.5f, reloaded.Volume, 6);
        Assert.Equal("Light", reloaded.Theme);
        Assert.True(reloaded.Lyrics.DefaultOverwrite);
    }

    [Fact]
    public async Task ResetRestoresDefaultsAndRaisesChanged()
    {
        using var test = new TestDatabase();
        LyricsSettingsStore store = await StoreAsync(test);
        await store.SaveAsync(new LyricsSettings
        {
            Cleanup = new LyricsCleanupRules { RemoveCreditLines = true },
            DefaultOverwrite = true,
        });
        LyricsSettings? notified = null;
        int changedCount = 0;
        store.Changed += (_, settings) =>
        {
            notified = settings;
            changedCount++;
        };

        await store.ResetAsync();

        LyricsSettings current = await store.GetAsync();
        Assert.False(current.Cleanup.RemoveCreditLines);
        Assert.False(current.DefaultOverwrite);
        Assert.Equal(1, changedCount);
        Assert.NotNull(notified);
        Assert.False(notified!.Cleanup.RemoveCreditLines);
        // 内存缓存与磁盘一致（新实例读回也是默认值）
        LyricsSettings disk = await new LyricsSettingsStore(new JsonSettingsStore(test.Paths)).GetAsync();
        Assert.False(disk.Cleanup.RemoveCreditLines);
    }

    [Fact]
    public async Task CorruptOrNullJsonFallsBackToDefaults()
    {
        using var test = new TestDatabase();
        Directory.CreateDirectory(Path.GetDirectoryName(test.Paths.SettingsPath)!);

        File.WriteAllText(test.Paths.SettingsPath, "{ not valid json");
        LyricsSettings corrupt = await (await StoreAsync(test)).GetAsync();
        Assert.True(corrupt.Cleanup.TrimLines);
        Assert.Equal("PLAIN", corrupt.DefaultLyricsFormat);

        File.WriteAllText(test.Paths.SettingsPath, "{\"Lyrics\":null}");
        LyricsSettings nullLyrics = await (await StoreAsync(test)).GetAsync();
        Assert.True(nullLyrics.Cleanup.RemoveEmptyLines);
        Assert.False(nullLyrics.DefaultOverwrite);
    }

    [Fact]
    public void NormalizeConvertsUnknownFormatAndNullChildrenToDefaults()
    {
        var weird = new LyricsSettings { DefaultLyricsFormat = "not-a-format" };
        LyricsSettings normalized = LyricsSettingsStore.Normalize(weird);
        Assert.Equal("PLAIN", normalized.DefaultLyricsFormat);
        Assert.NotNull(normalized.ArtistSplit.Separators);
        Assert.NotNull(normalized.CharacterMapping.Pairs);
        Assert.Equal("PLAIN", LyricsSettingsStore.Normalize(null).DefaultLyricsFormat);
    }

    // ── 二、批量「歌词格式转换」套用规则 ─────────────────────────────────────

    private static async Task<string> RunLyricsFormatAsync(
        TestDatabase test,
        string filePath,
        LyricsSettings settings)
    {
        var tags = new FakeTagEditor { EmbeddedLyrics = DirtyLrc };
        var service = new BatchFileService(
            test.Db,
            tags,
            new FakeLyricsSearch(),
            coverMatcher: null,
            metadataMatcher: null,
            lyricsSettings: await StoreAsync(test, settings));
        IReadOnlyList<BatchItemResult> results = await service.RunAsync(
            BatchOperationKind.LyricsFormat,
            new[] { LyricsRequest(filePath) },
            new BatchOptions { LyricsFormat = LyricsExportFormat.Plain });
        Assert.Equal(BatchItemOutcome.Success, results[0].Outcome);
        Assert.NotNull(tags.WrittenEmbeddedLyrics);
        return tags.WrittenEmbeddedLyrics!;
    }

    [Fact]
    public async Task LyricsFormatAppliesDefaultTrimAndRemoveEmptyLinesButKeepsCreditLines()
    {
        using var test = new TestDatabase();
        string root = TempRoot("lyrics-settings-default");
        try
        {
            string file = CreateDummyAudio(root, "song.mp3");

            string text = await RunLyricsFormatAsync(test, file, new LyricsSettings());

            Assert.Contains("[00:01.00]夜航西飞", text); // 首尾空格已 trim
            Assert.DoesNotContain("  夜航西飞", text);
            Assert.Contains("[00:02.00]作词：某人", text); // 默认不删制作人员行
            Assert.DoesNotContain("[00:03.00]", text); // 空行已删
            Assert.Contains("[00:04.00]妳好", text); // 未开字符映射
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public async Task LyricsFormatAppliesRemoveCreditLinesRemoveMetadataTagsAndCharacterMapping()
    {
        using var test = new TestDatabase();
        string root = TempRoot("lyrics-settings-clean");
        try
        {
            string file = CreateDummyAudio(root, "song.mp3");
            var settings = new LyricsSettings
            {
                Cleanup = new LyricsCleanupRules
                {
                    RemoveCreditLines = true,
                    RemoveMetadataTags = true,
                },
                CharacterMapping = new CharacterMapping
                {
                    Enabled = true,
                    Pairs = new Dictionary<string, string> { ["妳"] = "你" },
                },
            };

            string text = await RunLyricsFormatAsync(test, file, settings);

            Assert.DoesNotContain("作词：某人", text);
            // 全局 [ti:]/[ar:] 由编码器从 Metadata 重新输出，规则只作用于行文本；
            // 行内标签行（解析成文本的 [ti:...]）会被 RemoveMetadataTags 删掉。
            Assert.DoesNotContain("行内标签", text);
            Assert.Contains("[00:04.00]你好", text); // 字符映射作用于行文本
            Assert.Contains("[00:01.00]夜航西飞", text);
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public async Task LyricsFormatAppliesArtistSplitToMetadataAndKeepsLines()
    {
        using var test = new TestDatabase();
        string root = TempRoot("lyrics-settings-artist");
        try
        {
            string file = CreateDummyAudio(root, "song.mp3");
            var settings = new LyricsSettings
            {
                ArtistSplit = new ArtistSplitConfig
                {
                    Enabled = true,
                    Separators = new[] { "feat." },
                    JoinSeparator = " & ",
                },
            };

            string text = await RunLyricsFormatAsync(test, file, settings);

            Assert.Contains("[ar:陈粒 & 某某]", text); // 拆分后用 joinSeparator 重拼
            Assert.DoesNotContain("feat.", text);
            Assert.Contains("[00:04.00]妳好", text);
        }
        finally
        {
            Cleanup(root);
        }
    }

    // ── 三、批量「匹配歌词」套用规则 ────────────────────────────────────────

    [Fact]
    public async Task MatchLyricsAppliesRulesBeforeWriting()
    {
        using var test = new TestDatabase();
        string root = TempRoot("lyrics-settings-match");
        try
        {
            string file = CreateDummyAudio(root, "song.mp3");
            var tags = new FakeTagEditor { EmbeddedLyrics = null };
            var search = new FakeLyricsSearch
            {
                ExactCandidate = new LyricsSearchCandidate
                {
                    SourceId = "lrclib",
                    SourceName = "LRCLIB",
                    TrackTitle = "夜航西飞",
                    Artist = "陈粒",
                    LyricsText = DirtyLrc,
                    DurationMs = 180_000,
                },
            };
            var settings = new LyricsSettings
            {
                Cleanup = new LyricsCleanupRules { RemoveCreditLines = true },
            };
            var service = new BatchFileService(
                test.Db,
                tags,
                search,
                coverMatcher: null,
                metadataMatcher: null,
                lyricsSettings: await StoreAsync(test, settings));

            IReadOnlyList<BatchItemResult> results = await service.RunAsync(
                BatchOperationKind.MatchLyrics,
                new[] { LyricsRequest(file) },
                new BatchOptions { Overwrite = true, LyricsFormat = LyricsExportFormat.Plain });

            Assert.Equal(BatchItemOutcome.Success, results[0].Outcome);
            string written = Assert.IsType<string>(tags.WrittenEmbeddedLyrics);
            Assert.DoesNotContain("作词：某人", written);
            Assert.Contains("[00:01.00]夜航西飞", written);
            Assert.DoesNotContain("[00:03.00]", written);
        }
        finally
        {
            Cleanup(root);
        }
    }

    // ── 四、歌曲工具「写内嵌歌词」套用规则 ──────────────────────────────────

    private static SongFileToolsService SongTools(TestDatabase test, FakeTagEditor tags, ILyricsSettingsStore? store)
        => new(new LibraryRepository(test.Db), test.Paths, test.Db, tags, store);

    [Fact]
    public async Task SongToolsEmbeddedWriteAppliesCleanupRules()
    {
        using var test = new TestDatabase();
        string root = TempRoot("lyrics-settings-tools");
        try
        {
            string file = CreateDummyAudio(root, "song.mp3");
            int songId = SeedSong(test, file);
            var tags = new FakeTagEditor();
            var settings = new LyricsSettings
            {
                Cleanup = new LyricsCleanupRules { RemoveCreditLines = true },
            };
            SongFileToolsService tools = SongTools(test, tags, await StoreAsync(test, settings));

            SongFileToolResult result = await tools.ApplyLyricsTextAsync(songId, DirtyLrc, embedded: true);

            Assert.True(result.Ok);
            Assert.Equal("内嵌歌词已写入", result.Message);
            string written = Assert.IsType<string>(tags.WrittenEmbeddedLyrics);
            Assert.DoesNotContain("作词：某人", written);
            Assert.Contains("[00:01.00]夜航西飞", written);
            Assert.DoesNotContain("[00:03.00]", written);
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public async Task SongToolsWithoutSettingsStoreWritesOriginalText()
    {
        using var test = new TestDatabase();
        string root = TempRoot("lyrics-settings-tools-plain");
        try
        {
            string file = CreateDummyAudio(root, "song.mp3");
            int songId = SeedSong(test, file);
            var tags = new FakeTagEditor();
            SongFileToolsService tools = SongTools(test, tags, store: null);

            SongFileToolResult result = await tools.ApplyLyricsTextAsync(songId, DirtyLrc, embedded: true);

            Assert.True(result.Ok);
            Assert.Equal(DirtyLrc, tags.WrittenEmbeddedLyrics); // 未注册设置 → 完全原样
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public async Task PreviewTextMatchesWhatSongToolsWrites()
    {
        using var test = new TestDatabase();
        string root = TempRoot("lyrics-settings-preview");
        try
        {
            string file = CreateDummyAudio(root, "song.mp3");
            int songId = SeedSong(test, file);
            var tags = new FakeTagEditor();
            var settings = new LyricsSettings
            {
                Cleanup = new LyricsCleanupRules { RemoveCreditLines = true },
            };
            LyricsSettingsStore store = await StoreAsync(test, settings);
            SongFileToolsService tools = SongTools(test, tags, store);

            string preview = LyricsRulesText.Apply(DirtyLrc, await store.GetAsync());
            SongFileToolResult result = await tools.ApplyLyricsTextAsync(songId, DirtyLrc, embedded: true);

            Assert.True(result.Ok);
            Assert.Equal(preview, tags.WrittenEmbeddedLyrics); // 预览与写回同一函数，文本必须逐字一致
            Assert.DoesNotContain("作词：某人", preview);
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public async Task SongToolsCleanInputIsNotReencodedWhenRulesChangeNothing()
    {
        using var test = new TestDatabase();
        string root = TempRoot("lyrics-settings-tools-clean");
        try
        {
            string file = CreateDummyAudio(root, "song.mp3");
            int songId = SeedSong(test, file);
            var tags = new FakeTagEditor();
            // 输入本身没有空行/首尾空格/制作人员行，默认规则无事可做
            const string clean = "[ti:夜航西飞]\n[00:01.00]夜航西飞\n[00:04.00]妳好";
            SongFileToolsService tools = SongTools(
                test, tags, await StoreAsync(test, new LyricsSettings()));

            SongFileToolResult result = await tools.ApplyLyricsTextAsync(songId, clean, embedded: true);

            Assert.True(result.Ok);
            Assert.Equal(clean, tags.WrittenEmbeddedLyrics); // ApplyTo 返回同一引用 → 保留原文
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public async Task SongToolsSidecarWriteAlsoAppliesRules()
    {
        using var test = new TestDatabase();
        string root = TempRoot("lyrics-settings-sidecar");
        try
        {
            string file = CreateDummyAudio(root, "song.mp3");
            int songId = SeedSong(test, file);
            var tags = new FakeTagEditor();
            var settings = new LyricsSettings
            {
                Cleanup = new LyricsCleanupRules { RemoveCreditLines = true },
            };
            SongFileToolsService tools = SongTools(test, tags, await StoreAsync(test, settings));

            SongFileToolResult result = await tools.ApplyLyricsTextAsync(songId, DirtyLrc, embedded: false);

            Assert.True(result.Ok);
            string sidecar = Path.ChangeExtension(file, ".lrc");
            Assert.True(File.Exists(sidecar));
            string text = await File.ReadAllTextAsync(sidecar);
            Assert.DoesNotContain("作词：某人", text);
            Assert.Contains("[00:01.00]夜航西飞", text);
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public async Task SongToolsImportLyricsFileAppliesRules()
    {
        using var test = new TestDatabase();
        string root = TempRoot("lyrics-settings-import");
        try
        {
            string file = CreateDummyAudio(root, "song.mp3");
            int songId = SeedSong(test, file);
            string source = Path.Combine(root, "source.lrc");
            await File.WriteAllTextAsync(source, DirtyLrc);
            var tags = new FakeTagEditor();
            var settings = new LyricsSettings
            {
                Cleanup = new LyricsCleanupRules { RemoveCreditLines = true },
            };
            SongFileToolsService tools = SongTools(test, tags, await StoreAsync(test, settings));

            // 从 .lrc 文件导入侧车歌词：与文本写回走同一规则函数，不再直接复制源文件。
            SongFileToolResult result = await tools.ApplyLyricsAsync(songId, source);

            Assert.True(result.Ok);
            string sidecar = Path.ChangeExtension(file, ".lrc");
            Assert.True(File.Exists(sidecar));
            string text = await File.ReadAllTextAsync(sidecar);
            Assert.DoesNotContain("作词：某人", text);
            Assert.Contains("[00:01.00]夜航西飞", text);
        }
        finally
        {
            Cleanup(root);
        }
    }
}
