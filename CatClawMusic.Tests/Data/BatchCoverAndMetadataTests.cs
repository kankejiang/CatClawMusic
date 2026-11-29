using System.Text;
using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Batch;
using CatClawMusic.Core.Lyrics;
using CatClawMusic.Core.Models;
using CatClawMusic.Core.Netease;
using CatClawMusic.Core.Plugins;
using CatClawMusic.Data;
using CatClawMusic.Data.Batch;
using CatClawMusic.Data.Db;
using CatClawMusic.Data.Plugins;
using CatClawMusic.Data.Repositories;
using CatClawMusic.Data.SongTools;
using Xunit;

namespace CatClawMusic.Tests.Data;

/// <summary>
/// 批量「匹配封面 / 匹配元数据」测试：真 TestDatabase + 假插件源/假 HTTP/假标签读写，
/// 覆盖内嵌写入、已有封面跳过、下载/写标签失败回落应用内封面 + DB 路径回写、
/// metadata merge 三规则与无变化跳过，以及真实 TagLibSharp 对 WAV 的格式边界。
/// </summary>
public sealed class BatchCoverAndMetadataTests
{
    // ── 临时文件 / 图片 ─────────────────────────────────────────────────────

    private static string TempRoot(string prefix) => TestPaths.TempDirectory(prefix);

    private static void Cleanup(string root)
    {
        try
        {
            Directory.Delete(root, recursive: true);
        }
        catch (Exception)
        {
            // 测试清理失败不影响结果
        }
    }

    /// <summary>1x1 PNG（足够让图片头识别/写入路径工作）。</summary>
    private static byte[] PngBytes() => Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    private static string CreateDummyFile(string directory, string name)
    {
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, name);
        File.WriteAllBytes(path, new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 });
        return path;
    }

    /// <summary>最小合法 WAV（44 字节头 + 1 秒静音 PCM）。</summary>
    private static string CreateWav(string directory, string name)
    {
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, name);
        const int sampleRate = 44100;
        int dataSize = sampleRate * 2;
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write("RIFF"u8);
        writer.Write(36 + dataSize);
        writer.Write("WAVE"u8);
        writer.Write("fmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(sampleRate);
        writer.Write(sampleRate * 2);
        writer.Write((short)2);
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(dataSize);
        writer.Write(new byte[dataSize]);
        writer.Flush();
        File.WriteAllBytes(path, stream.ToArray());
        return path;
    }

    /// <summary>最小 MP3（ID3v2 空头 + 100 个 MPEG1 Layer3 帧），让 TagLib 能识别为音频。</summary>
    private static string CreateMp3(string directory, string name)
    {
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, name);
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write("ID3"u8);
        writer.Write(new byte[] { 3, 0, 0, 0, 0, 0, 0 }); // v2.3, flags=0, size=0
        for (int index = 0; index < 100; index++)
        {
            writer.Write(new byte[] { 0xFF, 0xFB, 0x90, 0x64 }); // MPEG1 L3 128kbps 44.1k
            writer.Write(new byte[413]);
        }
        writer.Flush();
        File.WriteAllBytes(path, stream.ToArray());
        return path;
    }

    // ── 假件 ────────────────────────────────────────────────────────────────

    private sealed class FakeTagEditor : ITagEditor
    {
        public bool HasPicture { get; set; }
        public TagReadResult ReadResult { get; set; } = TagReadResult.Success(new EditableTags());
        public TagEditResult WriteResult { get; set; } = TagEditResult.Success("ok", Array.Empty<string>());
        public EditableTags? Written { get; private set; }
        public bool? WrittenOnlyFillMissing { get; private set; }
        public int HasPictureCalls { get; private set; }
        public int WriteCalls { get; private set; }

        public Task<TagReadResult> ReadAsync(string filePath, CancellationToken ct = default)
            => Task.FromResult(ReadResult);

        public Task<TagEditResult> WriteAsync(
            string filePath, EditableTags edited, bool onlyFillMissing = false, CancellationToken ct = default)
        {
            WriteCalls++;
            Written = edited;
            WrittenOnlyFillMissing = onlyFillMissing;
            return Task.FromResult(WriteResult);
        }

        public Task<string?> ReadEmbeddedLyricsAsync(string filePath, CancellationToken ct = default)
            => Task.FromResult<string?>(null);

        public Task<TagEditResult> WriteEmbeddedLyricsAsync(
            string filePath, string lyricsText, CancellationToken ct = default)
            => Task.FromResult(TagEditResult.Success("ok"));

        public Task<bool> HasEmbeddedPictureAsync(string filePath, CancellationToken ct = default)
        {
            HasPictureCalls++;
            return Task.FromResult(HasPicture);
        }
    }

    private sealed class FakeCoverSource : ICoverSource
    {
        public List<CoverCandidate> Candidates { get; } = new();
        public int Calls { get; private set; }

        public Task<IReadOnlyList<CoverCandidate>> SearchAsync(
            LyricsSearchTarget target, CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult<IReadOnlyList<CoverCandidate>>(Candidates);
        }
    }

    private sealed class FakeDownloader : ICoverDownloader
    {
        public byte[]? Bytes { get; set; }
        public string? LastUrl { get; private set; }
        public int Calls { get; private set; }

        public Task<byte[]?> DownloadAsync(string url, CancellationToken ct = default)
        {
            Calls++;
            LastUrl = url;
            return Task.FromResult(Bytes);
        }
    }

    private sealed class FakeEmbeddedWriter : IEmbeddedCoverWriter
    {
        public CoverEmbedResult Result { get; set; } = CoverEmbedResult.Success("内嵌封面已写入");
        public string? LastFilePath { get; private set; }
        public string? LastMime { get; private set; }
        public byte[]? LastBytes { get; private set; }

        public Task<CoverEmbedResult> WriteAsync(
            string filePath, byte[] pictureBytes, string mimeType, CancellationToken ct = default)
        {
            LastFilePath = filePath;
            LastMime = mimeType;
            LastBytes = pictureBytes;
            return Task.FromResult(Result);
        }
    }

    private sealed class FakeSongSearch : IPluginSongSearch
    {
        public List<LyricoSongHit> Hits { get; } = new();
        public int Calls { get; private set; }
        public LyricsSearchTarget? LastTarget { get; private set; }

        public Task<IReadOnlyList<LyricoSongHit>> SearchAsync(
            LyricsSearchTarget target, CancellationToken ct = default)
        {
            Calls++;
            LastTarget = target;
            return Task.FromResult<IReadOnlyList<LyricoSongHit>>(Hits);
        }
    }

    private sealed class FakeLyricsSearch : ILyricsSearchService
    {
        public string? LastError => null;

        public Task<IReadOnlyList<LyricsSearchCandidate>> SearchAsync(
            LyricsSearchTarget target, int limit = 20, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<LyricsSearchCandidate>>(Array.Empty<LyricsSearchCandidate>());

        public Task<LyricsSearchCandidate?> GetExactAsync(
            LyricsSearchTarget target, CancellationToken ct = default) =>
            Task.FromResult<LyricsSearchCandidate?>(null);
    }

    private sealed class FakeCoverMatcher : IBatchCoverMatcher
    {
        public BatchItemOutcome Outcome { get; set; } = BatchItemOutcome.Success;
        public string Message { get; set; } = "封面 fake";
        public int Calls { get; private set; }
        public BatchOptions? LastOptions { get; private set; }

        public Task<BatchItemResult> MatchAsync(
            BatchItemRequest item, BatchOptions options, CancellationToken ct = default)
        {
            Calls++;
            LastOptions = options;
            return Task.FromResult(new BatchItemResult(item.SongId, item.Title, Outcome, Message));
        }
    }

    private sealed class FakeMetadataMatcher : IBatchMetadataMatcher
    {
        public string Message { get; set; } = "补全 TITLE";
        public int Calls { get; private set; }

        public Task<BatchItemResult> MatchAsync(
            BatchItemRequest item, BatchOptions options, CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult(new BatchItemResult(
                item.SongId, item.Title, BatchItemOutcome.Success, Message));
        }
    }

    // ── DB 播种/读取 ────────────────────────────────────────────────────────

    private static int SeedSong(TestDatabase test, string title, string artist, string filePath)
    {
        using var connection = test.Open();
        int artistId = 0;
        if (!string.IsNullOrWhiteSpace(artist))
        {
            using var insertArtist = connection.CreateCommand();
            insertArtist.CommandText = "INSERT INTO Artists(Name) VALUES($name); SELECT last_insert_rowid();";
            insertArtist.Parameters.AddWithValue("$name", artist);
            artistId = Convert.ToInt32(insertArtist.ExecuteScalar());
        }
        using var insertSong = connection.CreateCommand();
        insertSong.CommandText = """
            INSERT INTO Songs (Title, ArtistId, Duration, FilePath, FileSize, Bitrate, DateAdded, DateModified,
                               Source, Protocol, MediaStoreId)
            VALUES ($title, $artistId, 180, $path, 1024, 320, 1000, 1000, 0, 0, 0);
            SELECT last_insert_rowid();
            """;
        insertSong.Parameters.AddWithValue("$title", title);
        insertSong.Parameters.AddWithValue("$artistId", artistId);
        insertSong.Parameters.AddWithValue("$path", filePath);
        return Convert.ToInt32(insertSong.ExecuteScalar());
    }

    private static string? ReadCoverPath(TestDatabase test, int songId)
    {
        using var connection = test.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT CoverArtPath FROM Songs WHERE Id = $id";
        cmd.Parameters.AddWithValue("$id", songId);
        object? value = cmd.ExecuteScalar();
        return value is null or DBNull ? null : Convert.ToString(value);
    }

    private static string ReadTitle(TestDatabase test, int songId)
    {
        using var connection = test.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT Title FROM Songs WHERE Id = $id";
        cmd.Parameters.AddWithValue("$id", songId);
        return Convert.ToString(cmd.ExecuteScalar()) ?? "";
    }

    private static string ReadArtist(TestDatabase test, int songId)
    {
        using var connection = test.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT COALESCE(a.Name, '') FROM Songs s
            LEFT JOIN Artists a ON a.Id = s.ArtistId
            WHERE s.Id = $id
            """;
        cmd.Parameters.AddWithValue("$id", songId);
        return Convert.ToString(cmd.ExecuteScalar()) ?? "";
    }

    private static BatchItemRequest Request(int songId, string title, string artist, string album, string filePath, int durationSeconds = 180)
        => new(songId, title, artist, album, TrackNumber: 0, Year: 0, FilePath: filePath, DurationSeconds: durationSeconds);

    private static BatchCoverService CoverService(
        TestDatabase test,
        FakeTagEditor tags,
        ICoverSource source,
        FakeDownloader downloader,
        FakeEmbeddedWriter writer) =>
        new(test.Db, test.Paths, tags, source, downloader, writer);

    private static BatchMetadataService MetadataService(
        TestDatabase test,
        FakeTagEditor tags,
        FakeSongSearch search) =>
        new(tags, search, test.Db);

    // ── 匹配封面 ────────────────────────────────────────────────────────────

    [Fact]
    public async Task MatchCoverWritesEmbeddedAndRefreshesAppCoverAndDb()
    {
        using var test = new TestDatabase();
        string root = TempRoot("batch-cover");
        try
        {
            string file = CreateDummyFile(root, "song.mp3");
            int songId = SeedSong(test, "夜航西飞", "陈粒", file);
            var tags = new FakeTagEditor { HasPicture = false };
            var source = new FakeCoverSource();
            source.Candidates.Add(new CoverCandidate("plug-a", "插件 A", "https://img/1.png", Score: 0.9));
            var downloader = new FakeDownloader { Bytes = PngBytes() };
            var writer = new FakeEmbeddedWriter();
            BatchCoverService service = CoverService(test, tags, source, downloader, writer);

            BatchItemResult result = await service.MatchAsync(
                Request(songId, "夜航西飞", "陈粒", "", file), new BatchOptions());

            Assert.Equal(BatchItemOutcome.Success, result.Outcome);
            Assert.Contains("内嵌封面", result.Message);
            Assert.Contains("来自 插件 A", result.Message);
            Assert.Equal(1, tags.HasPictureCalls);
            Assert.Equal("image/png", writer.LastMime);
            Assert.NotNull(writer.LastBytes);

            string? coverPath = ReadCoverPath(test, songId);
            Assert.NotNull(coverPath);
            Assert.True(File.Exists(coverPath));
            Assert.StartsWith(test.Paths.CoversDirectory, coverPath, StringComparison.OrdinalIgnoreCase);
            Assert.EndsWith(".png", coverPath, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public async Task MatchCoverSkipsExistingEmbeddedPictureWhenNotOverwrite()
    {
        using var test = new TestDatabase();
        string root = TempRoot("batch-cover-skip");
        try
        {
            string file = CreateDummyFile(root, "song.mp3");
            int songId = SeedSong(test, "歌", "艺人", file);
            var tags = new FakeTagEditor { HasPicture = true };
            var source = new FakeCoverSource();
            var downloader = new FakeDownloader { Bytes = PngBytes() };
            BatchCoverService service = CoverService(test, tags, source, downloader, new FakeEmbeddedWriter());

            BatchItemResult result = await service.MatchAsync(
                Request(songId, "歌", "艺人", "", file), new BatchOptions { Overwrite = false });

            Assert.Equal(BatchItemOutcome.Skipped, result.Outcome);
            Assert.Contains("已有内嵌封面", result.Message);
            Assert.Equal(0, source.Calls);
            Assert.Null(ReadCoverPath(test, songId));
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public async Task MatchCoverOverwriteIgnoresExistingPicture()
    {
        using var test = new TestDatabase();
        string root = TempRoot("batch-cover-overwrite");
        try
        {
            string file = CreateDummyFile(root, "song.mp3");
            int songId = SeedSong(test, "歌", "艺人", file);
            var tags = new FakeTagEditor { HasPicture = true };
            var source = new FakeCoverSource();
            source.Candidates.Add(new CoverCandidate("p", "P", "https://img/1.png"));
            BatchCoverService service = CoverService(
                test, tags, source, new FakeDownloader { Bytes = PngBytes() }, new FakeEmbeddedWriter());

            BatchItemResult result = await service.MatchAsync(
                Request(songId, "歌", "艺人", "", file), new BatchOptions { Overwrite = true });

            Assert.Equal(BatchItemOutcome.Success, result.Outcome);
            Assert.Equal(0, tags.HasPictureCalls); // 覆盖时不检查已有封面
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public async Task MatchCoverFallsBackToAppCoverWhenWriterUnsupported()
    {
        using var test = new TestDatabase();
        string root = TempRoot("batch-cover-unsupported");
        try
        {
            string file = CreateWav(root, "song.wav");
            int songId = SeedSong(test, "歌", "艺人", file);
            var tags = new FakeTagEditor();
            var source = new FakeCoverSource();
            source.Candidates.Add(new CoverCandidate("p", "P", "https://img/1.jpg"));
            var writer = new FakeEmbeddedWriter
            {
                Result = CoverEmbedResult.Unsupported("该格式不支持内嵌封面"),
            };
            BatchCoverService service = CoverService(
                test, tags, source, new FakeDownloader { Bytes = PngBytes() }, writer);

            BatchItemResult result = await service.MatchAsync(
                Request(songId, "歌", "艺人", "", file), new BatchOptions());

            Assert.Equal(BatchItemOutcome.Success, result.Outcome);
            Assert.Contains("应用内封面", result.Message);
            string? coverPath = ReadCoverPath(test, songId);
            Assert.NotNull(coverPath);
            Assert.True(File.Exists(coverPath));
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public async Task MatchCoverFallsBackWhenWriterFailed()
    {
        using var test = new TestDatabase();
        string root = TempRoot("batch-cover-writefail");
        try
        {
            string file = CreateDummyFile(root, "song.mp3");
            int songId = SeedSong(test, "歌", "艺人", file);
            var source = new FakeCoverSource();
            source.Candidates.Add(new CoverCandidate("p", "P", "https://img/1.jpg"));
            var writer = new FakeEmbeddedWriter { Result = CoverEmbedResult.Failed("文件只读") };
            BatchCoverService service = CoverService(
                test, new FakeTagEditor(), source, new FakeDownloader { Bytes = PngBytes() }, writer);

            BatchItemResult result = await service.MatchAsync(
                Request(songId, "歌", "艺人", "", file), new BatchOptions());

            Assert.Equal(BatchItemOutcome.Success, result.Outcome);
            Assert.Contains("应用内封面", result.Message);
            Assert.NotNull(ReadCoverPath(test, songId));
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public async Task MatchCoverFailsWhenDownloadFailed()
    {
        using var test = new TestDatabase();
        string root = TempRoot("batch-cover-download");
        try
        {
            string file = CreateDummyFile(root, "song.mp3");
            int songId = SeedSong(test, "歌", "艺人", file);
            var source = new FakeCoverSource();
            source.Candidates.Add(new CoverCandidate("p", "P", "https://img/1.jpg"));
            var writer = new FakeEmbeddedWriter();
            BatchCoverService service = CoverService(
                test, new FakeTagEditor(), source, new FakeDownloader { Bytes = null }, writer);

            BatchItemResult result = await service.MatchAsync(
                Request(songId, "歌", "艺人", "", file), new BatchOptions());

            Assert.Equal(BatchItemOutcome.Failed, result.Outcome);
            Assert.Contains("封面下载失败", result.Message);
            Assert.Null(writer.LastFilePath);
            Assert.Null(ReadCoverPath(test, songId));
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public async Task MatchCoverFailsWhenNoCandidateOrNotImage()
    {
        using var test = new TestDatabase();
        string root = TempRoot("batch-cover-empty");
        try
        {
            string file = CreateDummyFile(root, "song.mp3");
            int songId = SeedSong(test, "歌", "艺人", file);
            var emptySource = new FakeCoverSource();
            BatchCoverService noCandidate = CoverService(
                test, new FakeTagEditor(), emptySource, new FakeDownloader(), new FakeEmbeddedWriter());

            BatchItemResult none = await noCandidate.MatchAsync(
                Request(songId, "歌", "艺人", "", file), new BatchOptions());
            Assert.Equal(BatchItemOutcome.Failed, none.Outcome);
            Assert.Contains("没找到匹配封面", none.Message);

            var source = new FakeCoverSource();
            source.Candidates.Add(new CoverCandidate("p", "P", "https://img/1.jpg"));
            var downloader = new FakeDownloader { Bytes = Encoding.UTF8.GetBytes("<html>error page</html>") };
            BatchCoverService notImage = CoverService(
                test, new FakeTagEditor(), source, downloader, new FakeEmbeddedWriter());
            BatchItemResult bad = await notImage.MatchAsync(
                Request(songId, "歌", "艺人", "", file), new BatchOptions());
            Assert.Equal(BatchItemOutcome.Failed, bad.Outcome);
            Assert.Contains("不是图片", bad.Message);
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public async Task MatchCoverSkipsRemotePath()
    {
        using var test = new TestDatabase();
        var source = new FakeCoverSource();
        BatchCoverService service = CoverService(
            test, new FakeTagEditor(), source, new FakeDownloader(), new FakeEmbeddedWriter());

        BatchItemResult result = await service.MatchAsync(
            Request(1, "歌", "艺人", "", "https://remote/song.mp3"), new BatchOptions());

        Assert.Equal(BatchItemOutcome.Skipped, result.Outcome);
        Assert.Contains("远程曲目", result.Message);
        Assert.Equal(0, source.Calls);
    }

    [Fact]
    public async Task MatchCoverReturnsFailureWhenWriterAndAppCoverBothFail()
    {
        using var test = new TestDatabase();
        string root = TempRoot("batch-cover-bothfail");
        try
        {
            string file = CreateDummyFile(root, "song.mp3");
            var source = new FakeCoverSource();
            source.Candidates.Add(new CoverCandidate("p", "P", "https://img/1.jpg"));
            var writer = new FakeEmbeddedWriter { Result = CoverEmbedResult.Failed("标签写入炸了") };
            BatchCoverService service = CoverService(
                test, new FakeTagEditor(), source, new FakeDownloader { Bytes = PngBytes() }, writer);

            // SongId=0 无法写应用内封面路径 → 两条路都失败
            BatchItemResult result = await service.MatchAsync(
                Request(0, "歌", "艺人", "", file), new BatchOptions());

            Assert.Equal(BatchItemOutcome.Failed, result.Outcome);
            Assert.Contains("标签写入炸了", result.Message);
        }
        finally
        {
            Cleanup(root);
        }
    }

    // ── 真实 TagLibSharp 封面写入 ───────────────────────────────────────────

    [Fact]
    public async Task TagLibWriterRejectsWavAsUnsupportedAndLeavesFileUntouched()
    {
        string root = TempRoot("batch-taglib-wav");
        try
        {
            string file = CreateWav(root, "song.wav");
            byte[] before = await File.ReadAllBytesAsync(file);
            var writer = new TagLibEmbeddedCoverWriter();

            CoverEmbedResult result = await writer.WriteAsync(file, PngBytes(), "image/png");

            Assert.Equal(CoverEmbedOutcome.Unsupported, result.Outcome);
            Assert.Contains("不支持内嵌封面", result.Message);
            Assert.Equal(before, await File.ReadAllBytesAsync(file));
            Assert.Empty(Directory.GetFiles(root, "*.catclaw-cover-*"));
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public async Task TagLibWriterWritesFrontCoverToMp3AndReadsItBack()
    {
        string root = TempRoot("batch-taglib-mp3");
        try
        {
            string file = CreateMp3(root, "song.mp3");
            var writer = new TagLibEmbeddedCoverWriter();

            CoverEmbedResult result = await writer.WriteAsync(file, PngBytes(), "image/png");

            Assert.Equal(CoverEmbedOutcome.Success, result.Outcome);
            using TagLib.File parsed = TagLib.File.Create(file);
            Assert.NotEmpty(parsed.Tag.Pictures);
            Assert.Equal("image/png", parsed.Tag.Pictures[0].MimeType);
            Assert.Empty(Directory.GetFiles(root, "*.catclaw-cover-*")); // 临时副本已清理
        }
        finally
        {
            Cleanup(root);
        }
    }

    // ── 匹配元数据 ──────────────────────────────────────────────────────────

    [Fact]
    public async Task MatchMetadataFillsMissingFieldsAndSyncsDatabase()
    {
        using var test = new TestDatabase();
        string root = TempRoot("batch-metadata");
        try
        {
            string file = CreateDummyFile(root, "song.mp3");
            int songId = SeedSong(test, "夜航西飞", "陈粒", file);
            var tags = new FakeTagEditor
            {
                ReadResult = TagReadResult.Success(new EditableTags()), // 文件标签全空
                WriteResult = TagEditResult.Success("ok", new[] { "TITLE", "ARTIST", "ALBUM" }),
            };
            var search = new FakeSongSearch();
            search.Hits.Add(new LyricoSongHit("1", "夜航西飞", "陈粒 / 其他", "洄游", 180_000, "", "{}"));
            BatchMetadataService service = MetadataService(test, tags, search);

            BatchItemResult result = await service.MatchAsync(
                Request(songId, "夜航西飞", "陈粒", "", file), new BatchOptions { OnlyFillMissing = false });

            Assert.Equal(BatchItemOutcome.Success, result.Outcome);
            Assert.Contains("补全", result.Message);
            Assert.Contains("TITLE", result.Message);
            Assert.NotNull(tags.Written);
            Assert.Equal("夜航西飞", tags.Written!.Title);
            Assert.Equal("陈粒 / 其他", tags.Written.Artist);
            Assert.Equal("洄游", tags.Written.Album);
            Assert.Equal(false, tags.WrittenOnlyFillMissing);
            Assert.Equal("夜航西飞", ReadTitle(test, songId)); // 曲库行同步
            Assert.Equal("陈粒 / 其他", ReadArtist(test, songId)); // 艺人也回写曲库
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public async Task MatchMetadataOnlyFillMissingKeepsExistingValues()
    {
        using var test = new TestDatabase();
        string root = TempRoot("batch-metadata-fill");
        try
        {
            string file = CreateDummyFile(root, "song.mp3");
            int songId = SeedSong(test, "夜航西飞", "陈粒", file);
            var tags = new FakeTagEditor
            {
                ReadResult = TagReadResult.Success(new EditableTags
                {
                    Title = "夜航西飞",
                    Artist = "陈粒",
                    Album = "",
                }),
                WriteResult = TagEditResult.Success("ok", new[] { "ALBUM" }),
            };
            var search = new FakeSongSearch();
            search.Hits.Add(new LyricoSongHit("1", "夜航西飞", "陈粒 / 其他", "洄游", 180_000, "", "{}"));
            BatchMetadataService service = MetadataService(test, tags, search);

            BatchItemResult result = await service.MatchAsync(
                Request(songId, "夜航西飞", "陈粒", "", file), new BatchOptions { OnlyFillMissing = true });

            Assert.Equal(BatchItemOutcome.Success, result.Outcome);
            Assert.Contains("ALBUM", result.Message);
            Assert.DoesNotContain("TITLE", result.Message);
            Assert.Equal("夜航西飞", tags.Written!.Title); // 原值非空 → 保持
            Assert.Equal("陈粒", tags.Written.Artist);
            Assert.Equal("洄游", tags.Written.Album); // 原值为空 → 补上
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public async Task MatchMetadataCandidateBlankKeepsCurrentEvenWithoutOnlyFillMissing()
    {
        using var test = new TestDatabase();
        string root = TempRoot("batch-metadata-blank");
        try
        {
            string file = CreateDummyFile(root, "song.mp3");
            int songId = SeedSong(test, "标题", "原艺人", file);
            var tags = new FakeTagEditor
            {
                ReadResult = TagReadResult.Success(new EditableTags
                {
                    Title = "标题",
                    Artist = "原艺人",
                    Album = "原专辑",
                }),
                WriteResult = TagEditResult.Success("ok", new[] { "TITLE" }),
            };
            var search = new FakeSongSearch();
            search.Hits.Add(new LyricoSongHit("1", "新标题", "", "", 180_000, "", "{}"));
            BatchMetadataService service = MetadataService(test, tags, search);

            BatchItemResult result = await service.MatchAsync(
                Request(songId, "标题", "原艺人", "原专辑", file), new BatchOptions { OnlyFillMissing = false });

            Assert.Equal(BatchItemOutcome.Success, result.Outcome);
            Assert.Equal("新标题", tags.Written!.Title);
            Assert.Equal("原艺人", tags.Written.Artist); // 候选空 → 保持原值
            Assert.Equal("原专辑", tags.Written.Album);
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public async Task MatchMetadataSkipsWhenNothingChanged()
    {
        using var test = new TestDatabase();
        string root = TempRoot("batch-metadata-same");
        try
        {
            string file = CreateDummyFile(root, "song.mp3");
            int songId = SeedSong(test, "歌", "艺人", file);
            var tags = new FakeTagEditor
            {
                ReadResult = TagReadResult.Success(new EditableTags
                {
                    Title = "歌",
                    Artist = "艺人",
                    Album = "专辑",
                }),
            };
            var search = new FakeSongSearch();
            search.Hits.Add(new LyricoSongHit("1", "歌", "艺人", "专辑", 180_000, "", "{}"));
            BatchMetadataService service = MetadataService(test, tags, search);

            BatchItemResult result = await service.MatchAsync(
                Request(songId, "歌", "艺人", "专辑", file), new BatchOptions());

            Assert.Equal(BatchItemOutcome.Skipped, result.Outcome);
            Assert.Equal("元数据已完整", result.Message);
            Assert.Equal(0, tags.WriteCalls);
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public async Task MatchMetadataFailsWhenNoHitOrReadWriteFails()
    {
        using var test = new TestDatabase();
        string root = TempRoot("batch-metadata-fail");
        try
        {
            string file = CreateDummyFile(root, "song.mp3");
            int songId = SeedSong(test, "歌", "艺人", file);

            var emptySearch = new FakeSongSearch();
            BatchItemResult noHit = await MetadataService(test, new FakeTagEditor(), emptySearch)
                .MatchAsync(Request(songId, "歌", "艺人", "", file), new BatchOptions());
            Assert.Equal(BatchItemOutcome.Failed, noHit.Outcome);
            Assert.Contains("没找到匹配的元数据", noHit.Message);

            var readFailedTags = new FakeTagEditor { ReadResult = TagReadResult.Failed("标签读不了") };
            var search = new FakeSongSearch();
            search.Hits.Add(new LyricoSongHit("1", "歌", "艺人", "专辑", 180_000, "", "{}"));
            BatchItemResult readFailed = await MetadataService(test, readFailedTags, search)
                .MatchAsync(Request(songId, "歌", "艺人", "", file), new BatchOptions());
            Assert.Equal(BatchItemOutcome.Failed, readFailed.Outcome);
            Assert.Contains("标签读不了", readFailed.Message);

            var writeFailedTags = new FakeTagEditor
            {
                ReadResult = TagReadResult.Success(new EditableTags { Title = "旧标题" }),
                WriteResult = TagEditResult.Failed("写不进去"),
            };
            BatchItemResult writeFailed = await MetadataService(test, writeFailedTags, search)
                .MatchAsync(Request(songId, "歌", "艺人", "", file), new BatchOptions { OnlyFillMissing = false });
            Assert.Equal(BatchItemOutcome.Failed, writeFailed.Outcome);
            Assert.Contains("写不进去", writeFailed.Message);
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public async Task MatchMetadataSkipsRemotePath()
    {
        using var test = new TestDatabase();
        var search = new FakeSongSearch();
        BatchItemResult result = await MetadataService(test, new FakeTagEditor(), search)
            .MatchAsync(Request(1, "歌", "艺人", "", "smb://host/song.mp3"), new BatchOptions());

        Assert.Equal(BatchItemOutcome.Skipped, result.Outcome);
        Assert.Contains("远程曲目", result.Message);
        Assert.Equal(0, search.Calls);
    }

    // ── BatchFileService 分派 ───────────────────────────────────────────────

    [Fact]
    public async Task BatchFileServiceDispatchesCoverAndMetadataMatchers()
    {
        using var test = new TestDatabase();
        var cover = new FakeCoverMatcher { Message = "封面来自 fake" };
        var metadata = new FakeMetadataMatcher { Message = "补全 TITLE, ARTIST" };
        var service = new BatchFileService(test.Db, new FakeTagEditor(), new FakeLyricsSearch(), cover, metadata);
        var requests = new[]
        {
            Request(7, "歌", "艺人", "", "/music/a.mp3"),
            Request(8, "歌2", "艺人", "", "/music/b.mp3"),
        };

        IReadOnlyList<BatchItemResult> coverResults = await service.RunAsync(
            BatchOperationKind.MatchCover, requests, new BatchOptions { Overwrite = true });
        IReadOnlyList<BatchItemResult> metadataResults = await service.RunAsync(
            BatchOperationKind.MatchMetadata, requests, new BatchOptions());

        Assert.Equal(2, cover.Calls);
        Assert.Equal(2, metadata.Calls);
        Assert.All(coverResults, result => Assert.Equal(BatchItemOutcome.Success, result.Outcome));
        Assert.Equal("封面来自 fake", coverResults[0].Message);
        Assert.Equal("补全 TITLE, ARTIST", metadataResults[0].Message);
        Assert.True(cover.LastOptions!.Overwrite);
    }

    [Fact]
    public async Task BatchFileServiceWithoutOnlineSourcesKeepsNamedSkip()
    {
        using var test = new TestDatabase();
        var service = new BatchFileService(test.Db, new FakeTagEditor(), new FakeLyricsSearch());

        IReadOnlyList<BatchItemResult> results = await service.RunAsync(
            BatchOperationKind.MatchCover,
            new[] { Request(1, "歌", "艺人", "", "/music/a.mp3") },
            new BatchOptions());

        Assert.Equal(BatchItemOutcome.Skipped, results[0].Outcome);
        Assert.Contains("未接入", results[0].Message);
    }

    // ── HTTP 下载器（不联网） ───────────────────────────────────────────────

    [Fact]
    public async Task HttpCoverDownloaderRejectsNonHttpUrlsWithoutNetwork()
    {
        var downloader = new HttpCoverDownloader();
        Assert.Null(await downloader.DownloadAsync("file:///c:/cover.png"));
        Assert.Null(await downloader.DownloadAsync("ftp://example.com/cover.png"));
        Assert.Null(await downloader.DownloadAsync(""));
    }

    // ── 插件封面源（假 runtime/host；网易云回落） ───────────────────────────

    private sealed class FakePluginRuntime : IPluginRuntime
    {
        public List<PluginDescriptor> Descriptors { get; } = new();
        public Dictionary<string, IPluginHost> Hosts { get; } = new(StringComparer.OrdinalIgnoreCase);
        public IReadOnlyList<PluginDescriptor> Plugins => Descriptors;
        public string? LastError => null;
        public int ScanCalls { get; private set; }

        public Task<IReadOnlyList<PluginDescriptor>> ScanAsync(CancellationToken ct = default)
        {
            ScanCalls++;
            return Task.FromResult<IReadOnlyList<PluginDescriptor>>(Descriptors);
        }

        public Task<IPluginHost?> StartAsync(string pluginId, CancellationToken ct = default) =>
            Task.FromResult(Hosts.TryGetValue(pluginId, out IPluginHost? host) ? host : null);

        public IPluginHost? GetHost(string pluginId) =>
            Hosts.TryGetValue(pluginId, out IPluginHost? host) ? host : null;

        public Task<bool> HealthAsync(string pluginId, CancellationToken ct = default) =>
            Task.FromResult(Hosts.ContainsKey(pluginId));

        public Task StopAsync(string pluginId, CancellationToken ct = default) => Task.CompletedTask;
        public Task StopAllAsync(CancellationToken ct = default) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class FakePluginHost : IPluginHost
    {
        public PluginManifest Manifest { get; init; } = CreateManifest();
        public bool IsInitialized => true;
        public string? LastError => null;
        public List<PluginRpcSong> Songs { get; } = new();

        public bool Supports(string capability) => true;

        public Task<bool> InitializeAsync(CancellationToken ct = default) => Task.FromResult(true);

        public Task<bool> HealthAsync(CancellationToken ct = default) => Task.FromResult(true);

        public Task<IReadOnlyList<PluginRpcSong>> SearchAsync(
            string keyword, int page = PluginPayloads.FirstPage, int pageSize = PluginPayloads.DefaultSearchPageSize,
            CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<PluginRpcSong>>(Songs);

        public Task<string?> GetPlayUrlAsync(PluginRpcSong song, int quality = 0, CancellationToken ct = default) =>
            Task.FromResult<string?>(null);

        public Task<PluginPayloads.LyricsStreams?> GetLyricsAsync(PluginRpcSong song, CancellationToken ct = default) =>
            Task.FromResult<PluginPayloads.LyricsStreams?>(null);

        public Task<IReadOnlyList<PluginPayloads.PluginRpcPlaylist>> GetPlaylistsAsync(
            string? category = null, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<PluginPayloads.PluginRpcPlaylist>>(
                Array.Empty<PluginPayloads.PluginRpcPlaylist>());

        public Task<IReadOnlyList<PluginRpcSong>> GetPlaylistSongsAsync(
            string playlistId, int page = PluginPayloads.FirstPage,
            int pageSize = PluginPayloads.DefaultPlaylistPageSize, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<PluginRpcSong>>(Array.Empty<PluginRpcSong>());

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        public static PluginManifest CreateManifest(string id = "plug-a", string name = "插件 A") => new(
            ProtocolVersion: 2,
            Id: id,
            Name: name,
            Version: "1.0.0",
            Platforms: Array.Empty<string>(),
            Capabilities: new[] { "search", "lyrics" },
            Entrypoint: "echo plugin",
            TimeoutMs: 2_000);
    }

    private sealed class FakeNeteaseService : INeteaseService
    {
        public List<OnlineTrack> Songs { get; } = new();
        public int SearchCalls { get; private set; }

        public string? LastError => null;
        public OnlineQuality Quality => OnlineQuality.Standard;
        public bool IsLoggedIn => false;

        public Task<OnlineAccount?> RestoreSessionAsync(CancellationToken ct = default) =>
            Task.FromResult<OnlineAccount?>(null);

        public Task<NeteaseLoginResult> LoginWithCookieAsync(string cookie, CancellationToken ct = default) =>
            Task.FromResult(new NeteaseLoginResult(false, null, null));

        public Task<NeteaseLoginResult> LoginWithPasswordAsync(
            string account, string password, string countryCode = "86", CancellationToken ct = default) =>
            Task.FromResult(new NeteaseLoginResult(false, null, null));

        public Task<NeteaseActionResult> SendSmsCodeAsync(
            string phone, string countryCode = "86", CancellationToken ct = default) =>
            Task.FromResult(new NeteaseActionResult(false));

        public Task<NeteaseLoginResult> LoginWithSmsAsync(
            string phone, string captcha, string countryCode = "86", CancellationToken ct = default) =>
            Task.FromResult(new NeteaseLoginResult(false, null, null));

        public Task LogoutAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task<NeteaseActionResult> RefreshSessionAsync(CancellationToken ct = default) =>
            Task.FromResult(new NeteaseActionResult(false));

        public Task<IReadOnlyList<OnlineTrack>?> SearchSongsAsync(
            string keyword, int page = 1, int pageSize = 20, CancellationToken ct = default)
        {
            SearchCalls++;
            return Task.FromResult<IReadOnlyList<OnlineTrack>?>(Songs);
        }

        public Task<IReadOnlyList<OnlinePlaylist>> SearchPlaylistsAsync(
            string keyword, int limit = 20, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<OnlinePlaylist>>(Array.Empty<OnlinePlaylist>());

        public Task<IReadOnlyList<OnlinePlaylist>> GetRecommendedPlaylistsAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<OnlinePlaylist>>(Array.Empty<OnlinePlaylist>());

        public Task<IReadOnlyList<OnlinePlaylist>> GetUserPlaylistsAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<OnlinePlaylist>>(Array.Empty<OnlinePlaylist>());

        public Task<IReadOnlyList<OnlineTrack>> GetPlaylistTracksAsync(string playlistId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<OnlineTrack>>(Array.Empty<OnlineTrack>());

        public Task<IReadOnlyList<OnlineTrack>> GetLikedSongsAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<OnlineTrack>>(Array.Empty<OnlineTrack>());

        public Task<IReadOnlyList<OnlineTrack>> GetPrivateFmAsync(int count = 20, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<OnlineTrack>>(Array.Empty<OnlineTrack>());

        public Task<IReadOnlyList<OnlineTrack>> GetPrivateFmAsync(
            string mode, string? subMode, int count = 20, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<OnlineTrack>>(Array.Empty<OnlineTrack>());

        public Task<string> ResolveStreamAsync(string trackId, CancellationToken ct = default) =>
            Task.FromResult("");

        public Task<string?> GetLyricsFileAsync(string trackId, CancellationToken ct = default) =>
            Task.FromResult<string?>(null);

        public OnlineQuality CycleQuality() => OnlineQuality.Standard;

        public Task<NeteaseActionResult> LikeSongAsync(string trackId, bool like, CancellationToken ct = default) =>
            Task.FromResult(new NeteaseActionResult(false));

        public Task<NeteaseActionResult> FmLikeAsync(string trackId, bool like, CancellationToken ct = default) =>
            Task.FromResult(new NeteaseActionResult(false));

        public Task<NeteaseActionResult> FmTrashAsync(string trackId, CancellationToken ct = default) =>
            Task.FromResult(new NeteaseActionResult(false));

        public Task<NeteaseActionResult> ScrobbleAsync(
            string trackId, int durationSeconds, CancellationToken ct = default) =>
            Task.FromResult(new NeteaseActionResult(false));
    }

    [Fact]
    public async Task CoverSourcePrefersPluginHitsOverNeteaseFallback()
    {
        var runtime = new FakePluginRuntime();
        var host = new FakePluginHost();
        host.Songs.Add(new PluginRpcSong("1", "plug-a", "夜航西飞", "陈粒", CoverUrl: "https://img/plugin.png"));
        runtime.Descriptors.Add(new PluginDescriptor("plug-a", FakePluginHost.CreateManifest(), null));
        runtime.Hosts["plug-a"] = host;
        var netease = new FakeNeteaseService();
        netease.Songs.Add(new OnlineTrack("9", "夜航西飞", "陈粒", "", 180, "https://img/netease.png", false, false));
        var service = new PluginCoverSearchService(runtime, netease);

        IReadOnlyList<CoverCandidate> candidates = await service.SearchCoversAsync(
            new LyricsSearchTarget("夜航西飞", "陈粒"));

        CoverCandidate candidate = Assert.Single(candidates);
        Assert.Equal("plug-a", candidate.SourceId);
        Assert.Equal("插件 A", candidate.SourceName);
        Assert.Equal("https://img/plugin.png", candidate.Url);
        Assert.Equal(1, runtime.ScanCalls);
        Assert.Equal(0, netease.SearchCalls);
    }

    [Fact]
    public async Task CoverSourceFallsBackToNeteaseWhenPluginsAreEmpty()
    {
        var runtime = new FakePluginRuntime();
        var netease = new FakeNeteaseService();
        netease.Songs.Add(new OnlineTrack("9", "夜航西飞", "陈粒", "", 180, "https://img/netease.png", false, false));
        var service = new PluginCoverSearchService(runtime, netease);

        IReadOnlyList<CoverCandidate> candidates = await service.SearchCoversAsync(
            new LyricsSearchTarget("夜航西飞", "陈粒"));

        CoverCandidate candidate = Assert.Single(candidates);
        Assert.Equal(PluginCoverSearchService.NeteaseSourceId, candidate.SourceId);
        Assert.Equal("网易云音乐", candidate.SourceName);
        Assert.Equal(1, netease.SearchCalls);
    }

    [Fact]
    public async Task CoverSourceMetadataHitsComeFromPluginSongs()
    {
        var runtime = new FakePluginRuntime();
        var host = new FakePluginHost();
        host.Songs.Add(new PluginRpcSong("1", "plug-a", "夜航西飞", "陈粒", Album: "洄游", DurationMs: 240_000));
        runtime.Descriptors.Add(new PluginDescriptor("plug-a", FakePluginHost.CreateManifest(), null));
        runtime.Hosts["plug-a"] = host;
        var service = new PluginCoverSearchService(runtime);

        IReadOnlyList<LyricoSongHit> hits = await service.SearchHitsAsync(new LyricsSearchTarget("夜航西飞", "陈粒"));

        LyricoSongHit hit = Assert.Single(hits);
        Assert.Equal("夜航西飞", hit.Title);
        Assert.Equal("陈粒", hit.Artist);
        Assert.Equal(240_000, hit.DurationMs);
    }
}
