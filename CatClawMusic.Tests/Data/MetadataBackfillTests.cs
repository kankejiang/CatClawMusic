using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Library;
using CatClawMusic.Core.Models;
using CatClawMusic.Data;
using CatClawMusic.Data.Remote;
using Xunit;

namespace CatClawMusic.Tests.Data;

/// <summary>
/// 远程元数据回填接线：NeedsBackfill 选行（缺歌手但有时长也要补）、HasUseful/Merge 判据、
/// WebDAV 标题 PercentDecode、Workers=4、每 PersistBatch=50 行一批落库（取消不丢已提交批次）、
/// 进度节流口径、Navidrome 直接跳过。全部用假标签读取委托 + 假缓存，不联网。
/// </summary>
public sealed class MetadataBackfillTests
{
    // ── 假件 ────────────────────────────────────────────────────────────────

    private sealed class FakeTrackCache : IRemoteTrackCache
    {
        public int Calls;
        public Func<Song, Task<string>>? Resolver { get; set; }

        public Task<string> GetLocalPathAsync(Song song, CancellationToken ct = default)
        {
            Interlocked.Increment(ref Calls);
            return Resolver?.Invoke(song) ?? Task.FromResult("/fake/" + song.Id + ".mp3");
        }
    }

    private sealed class FakeArtworkCache : IRemoteArtworkCache
    {
        public Task<string?> GetLocalPathAsync(string cacheKey, string url, CancellationToken ct = default)
            => Task.FromResult<string?>(null);
    }

    private sealed class FakeLyricsCache : IRemoteLyricsCache
    {
        public Task<string?> GetLocalPathAsync(
            string cacheKey, string url, string remotePath, CancellationToken ct = default)
            => Task.FromResult<string?>(null);

        public Task<string?> SaveTextAsync(
            string cacheKey, string remoteId, string text, CancellationToken ct = default)
            => Task.FromResult<string?>(null);
    }

    private sealed class InlineProgress : IProgress<RemoteImportProgress>
    {
        private readonly object _lock = new();
        public List<RemoteImportProgress> Items { get; } = new();
        public Action<RemoteImportProgress>? Handler { get; set; }

        public void Report(RemoteImportProgress value)
        {
            lock (_lock) Items.Add(value);
            Handler?.Invoke(value);
        }

        public List<RemoteImportProgress> Snapshot()
        {
            lock (_lock) return Items.ToList();
        }
    }

    private static RemoteSourceService Service(
        TestDatabase test,
        Func<string, CancellationToken, Task<AudioTagSnapshot?>> reader,
        FakeTrackCache? cache = null)
        => new(test.Db, new FakeArtworkCache(), new FakeLyricsCache(), cache ?? new FakeTrackCache(), reader);

    private static ConnectionProfile Profile(ProtocolType protocol = ProtocolType.WebDAV) => new()
    {
        Protocol = protocol,
    };

    private static AudioTagSnapshot Snapshot(
        string title = "夜航西飞",
        string artist = "陈粒",
        string album = "洄游",
        long durationMs = 180_000,
        int bitrate = 320,
        int year = 2023,
        int track = 3,
        string genre = "Indie") => new(
            Title: title,
            Artist: artist,
            Album: album,
            DurationMs: durationMs,
            BitrateKbps: bitrate,
            Year: year,
            TrackNumber: track,
            Genre: genre);

    // ── DB 播种/读取 ────────────────────────────────────────────────────────

    private static int EnsureArtistRow(TestDatabase test, string name)
    {
        using var connection = test.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "INSERT INTO Artists(Name) VALUES($name); SELECT last_insert_rowid();";
        cmd.Parameters.AddWithValue("$name", name);
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    private static int SeedSong(
        TestDatabase test,
        string title,
        int durationSeconds = 0,
        int artistId = 0,
        SongSource source = SongSource.WebDAV,
        string filePath = "/music/song.mp3",
        long fileSize = 1024,
        int bitrate = 0,
        int year = 0,
        int track = 0,
        string? genre = null)
    {
        using var connection = test.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO Songs (Title, ArtistId, Duration, FilePath, FileSize, Bitrate,
                               TrackNumber, Year, Genre, DateAdded, DateModified, Source, Protocol, MediaStoreId)
            VALUES ($title, $artistId, $duration, $path, $size, $bitrate,
                    $track, $year, $genre, 1000, 1000, $source, $protocol, 0);
            SELECT last_insert_rowid();
            """;
        cmd.Parameters.AddWithValue("$title", title);
        cmd.Parameters.AddWithValue("$artistId", artistId > 0 ? artistId : DBNull.Value);
        cmd.Parameters.AddWithValue("$duration", durationSeconds);
        cmd.Parameters.AddWithValue("$path", filePath + "?id=" + Guid.NewGuid().ToString("N"));
        cmd.Parameters.AddWithValue("$size", fileSize);
        cmd.Parameters.AddWithValue("$bitrate", bitrate);
        cmd.Parameters.AddWithValue("$track", track);
        cmd.Parameters.AddWithValue("$year", year);
        cmd.Parameters.AddWithValue("$genre", (object?)genre ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$source", (int)source);
        cmd.Parameters.AddWithValue("$protocol", (int)ProtocolType.WebDAV);
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    private sealed record SongRow(
        string Title,
        int Duration,
        int ArtistId,
        int AlbumId,
        int Year,
        int TrackNumber,
        int Bitrate,
        string? Genre);

    private static SongRow ReadSong(TestDatabase test, int songId)
    {
        using var connection = test.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT Title, COALESCE(Duration, 0), COALESCE(ArtistId, 0), COALESCE(AlbumId, 0),
                   COALESCE(Year, 0), COALESCE(TrackNumber, 0), COALESCE(Bitrate, 0), Genre
            FROM Songs WHERE Id = $id
            """;
        cmd.Parameters.AddWithValue("$id", songId);
        using var reader = cmd.ExecuteReader();
        Assert.True(reader.Read());
        return new SongRow(
            reader.GetString(0),
            reader.GetInt32(1),
            reader.GetInt32(2),
            reader.GetInt32(3),
            reader.GetInt32(4),
            reader.GetInt32(5),
            reader.GetInt32(6),
            reader.IsDBNull(7) ? null : reader.GetString(7));
    }

    private static int Count(TestDatabase test, string table)
    {
        using var connection = test.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = $"SELECT COUNT(*) FROM {table}";
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    private static int CountBackfilled(TestDatabase test)
    {
        using var connection = test.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM Songs WHERE COALESCE(ArtistId, 0) > 0";
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    // ── 一、选行修复：缺歌手但有时长也要回填 ────────────────────────────────

    [Fact]
    public async Task BackfillPicksRowWithMissingArtistEvenWhenDurationPresent()
    {
        using var test = new TestDatabase();
        int missingArtist = SeedSong(test, "旧标题", durationSeconds: 200);
        int complete = SeedSong(test, "完整", durationSeconds: 200, artistId: EnsureArtistRow(test, "已存在"));
        var cache = new FakeTrackCache();
        RemoteSourceService service = Service(test, (_, _) => Task.FromResult<AudioTagSnapshot?>(Snapshot()), cache);

        RemoteBackfillResult result = await service.BackfillMetadataAsync(Profile());

        Assert.Equal(1, result.Total); // 只选中缺歌手的行；完整的行不进来
        Assert.Equal(1, result.Updated);
        Assert.Equal(0, result.Skipped);
        Assert.Equal(1, cache.Calls);
        SongRow row = ReadSong(test, missingArtist);
        Assert.True(row.ArtistId > 0);
        Assert.True(row.AlbumId > 0);
        Assert.Equal("夜航西飞", row.Title);
        Assert.Equal(180, row.Duration);
        Assert.Equal(2023, row.Year);
        Assert.Equal(3, row.TrackNumber);
        Assert.Equal(320, row.Bitrate);
        Assert.Equal("Indie", row.Genre);
        Assert.Equal(1, Count(test, "Artists") - 1); // 旧“已存在”之外只新增陈粒
        Assert.Equal(1, Count(test, "Albums"));
        Assert.Single(ReadRows(test, complete)); // 完整行原样
        Assert.Equal("完整", ReadSong(test, complete).Title);
    }

    [Fact]
    public async Task BackfillPicksRowWithMissingDuration()
    {
        using var test = new TestDatabase();
        int artistId = EnsureArtistRow(test, "陈粒");
        int songId = SeedSong(test, "歌", durationSeconds: 0, artistId: artistId);
        RemoteSourceService service = Service(
            test, (_, _) => Task.FromResult<AudioTagSnapshot?>(Snapshot(durationMs: 241_000)));

        RemoteBackfillResult result = await service.BackfillMetadataAsync(Profile());

        Assert.Equal(1, result.Total);
        Assert.Equal(1, result.Updated);
        Assert.Equal(241, ReadSong(test, songId).Duration);
    }

    [Fact]
    public async Task BackfillSkipsRowsWhenTagsAreNotUseful()
    {
        using var test = new TestDatabase();
        int songId = SeedSong(test, "旧标题", durationSeconds: 0);
        RemoteSourceService service = Service(
            test,
            (_, _) => Task.FromResult<AudioTagSnapshot?>(new AudioTagSnapshot(
                Title: "旧标题",
                Artist: MediaScanRules.UnknownArtist,
                Album: MediaScanRules.UnknownAlbum,
                DurationMs: 0)));

        RemoteBackfillResult result = await service.BackfillMetadataAsync(Profile());

        Assert.Equal(1, result.Total);
        Assert.Equal(0, result.Updated);
        Assert.Equal(1, result.Skipped);
        SongRow row = ReadSong(test, songId);
        Assert.Equal(0, row.Duration);
        Assert.Equal(0, row.ArtistId);
        Assert.Equal("旧标题", row.Title);
    }

    [Fact]
    public async Task BackfillSkipsCompleteRowsWithoutDownloading()
    {
        using var test = new TestDatabase();
        SeedSong(test, "完整", durationSeconds: 200, artistId: EnsureArtistRow(test, "陈粒"));
        var cache = new FakeTrackCache();
        int tagCalls = 0;
        RemoteSourceService service = Service(
            test,
            (_, _) =>
            {
                Interlocked.Increment(ref tagCalls);
                return Task.FromResult<AudioTagSnapshot?>(Snapshot());
            },
            cache);

        RemoteBackfillResult result = await service.BackfillMetadataAsync(Profile());
        RemoteBackfillResult navidrome = await service.BackfillMetadataAsync(Profile(ProtocolType.Navidrome));

        Assert.Equal(0, result.Total);
        Assert.Equal(0, result.Updated);
        Assert.Equal(0, tagCalls);
        Assert.Equal(0, cache.Calls);
        Assert.Equal(0, navidrome.Total);
        Assert.Equal(0, navidrome.Updated);
    }

    // ── 二、Merge：WebDAV 标题解码，SMB 不解码 ─────────────────────────────

    [Fact]
    public async Task BackfillDecodesPercentEncodedTitleForWebDavOnly()
    {
        using var test = new TestDatabase();
        int webDavSong = SeedSong(test, "骨架", durationSeconds: 0);
        int smbSong = SeedSong(test, "骨架", durationSeconds: 0, source: SongSource.SMB);
        RemoteSourceService service = Service(
            test,
            (_, _) => Task.FromResult<AudioTagSnapshot?>(Snapshot(title: "Night%20Flight", durationMs: 180_000)));

        RemoteBackfillResult webDav = await service.BackfillMetadataAsync(Profile(ProtocolType.WebDAV));
        RemoteBackfillResult smb = await service.BackfillMetadataAsync(Profile(ProtocolType.SMB));

        Assert.Equal(1, webDav.Updated);
        Assert.Equal(1, smb.Updated);
        Assert.Equal("Night Flight", ReadSong(test, webDavSong).Title); // %20→空格
        Assert.Equal("Night%20Flight", ReadSong(test, smbSong).Title); // SMB 不解码
    }

    [Fact]
    public async Task BackfillMergeDoesNotOverwriteRealValuesWithPlaceholders()
    {
        using var test = new TestDatabase();
        // 缺歌手但已有真标题/真时长；标签里专辑是占位词、艺术家具真值
        int songId = SeedSong(test, "真标题", durationSeconds: 200);
        RemoteSourceService service = Service(
            test,
            (_, _) => Task.FromResult<AudioTagSnapshot?>(new AudioTagSnapshot(
                Title: null,
                Artist: "陈粒",
                Album: MediaScanRules.UnknownAlbum,
                DurationMs: 0)));

        RemoteBackfillResult result = await service.BackfillMetadataAsync(Profile());

        Assert.Equal(1, result.Updated);
        SongRow row = ReadSong(test, songId);
        Assert.Equal("真标题", row.Title); // 标签没标题 → 保留现有真标题
        Assert.Equal(200, row.Duration); // 未解到时长 → 保持原值
        Assert.True(row.ArtistId > 0); // 艺术家真值写回
        Assert.Equal(0, row.AlbumId); // 「未知专辑」占位词不算真值，不建专辑
    }

    // ── 三、并发 / 分批 / 进度口径 ──────────────────────────────────────────

    [Fact]
    public async Task BackfillRunsWithConfiguredWorkerCount()
    {
        using var test = new TestDatabase();
        for (int index = 0; index < 8; index++) SeedSong(test, $"歌{index}", durationSeconds: 0);
        int active = 0, maxActive = 0;
        RemoteSourceService service = Service(test, async (_, ct) =>
        {
            int current = Interlocked.Increment(ref active);
            InterlockedMax(ref maxActive, current);
            await Task.Delay(40, ct);
            Interlocked.Decrement(ref active);
            return Snapshot();
        });

        RemoteBackfillResult result = await service.BackfillMetadataAsync(Profile());

        Assert.Equal(8, result.Updated);
        Assert.True(maxActive <= MetadataBackfillRules.Workers, $"并发 {maxActive} 超过 Workers");
        Assert.True(maxActive >= 2, $"并发 {maxActive} 未真正并行");
    }

    [Fact]
    public async Task BackfillPersistsAllRowsAcrossBatches()
    {
        using var test = new TestDatabase();
        for (int index = 0; index < 120; index++) SeedSong(test, $"歌{index}", durationSeconds: 0);
        RemoteSourceService service = Service(test, (_, _) => Task.FromResult<AudioTagSnapshot?>(Snapshot()));

        RemoteBackfillResult result = await service.BackfillMetadataAsync(Profile());

        Assert.Equal(120, result.Total);
        Assert.Equal(120, result.Updated);
        Assert.Equal(120, CountBackfilled(test));
    }

    [Fact]
    public async Task BackfillCancellationKeepsAlreadyCommittedBatches()
    {
        using var test = new TestDatabase();
        for (int index = 0; index < 120; index++) SeedSong(test, $"歌{index}", durationSeconds: 0);
        RemoteSourceService service = Service(test, (_, _) => Task.FromResult<AudioTagSnapshot?>(Snapshot()));
        using var cts = new CancellationTokenSource();
        var progress = new InlineProgress
        {
            Handler = update =>
            {
                if (update.Detail == "补全写入" && update.Done >= MetadataBackfillRules.PersistBatch)
                    cts.Cancel();
            },
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => service.BackfillMetadataAsync(Profile(), progress, cts.Token));

        // PersistBatch=50：取消发生在第一批提交之后，已提交的 50 行必须还在（不白跑一整轮）。
        int committed = CountBackfilled(test);
        Assert.Equal(MetadataBackfillRules.PersistBatch, committed);
    }

    [Fact]
    public async Task BackfillProgressUsesThrottledCadence()
    {
        using var test = new TestDatabase();
        for (int index = 0; index < 25; index++) SeedSong(test, $"歌{index}", durationSeconds: 0);
        RemoteSourceService service = Service(test, (_, _) => Task.FromResult<AudioTagSnapshot?>(Snapshot()));
        var progress = new InlineProgress();

        RemoteBackfillResult result = await service.BackfillMetadataAsync(Profile(), progress);

        Assert.Equal(25, result.Updated);
        List<int> readDones = progress.Snapshot()
            .Where(update => update.Detail == "读取音频元数据")
            .Select(update => update.Done)
            .OrderBy(done => done)
            .ToList();
        Assert.Equal(new[] { 10, 20, 25 }, readDones); // ReportsProgress(每 10 + 最后一个)
        List<int> writeDones = progress.Snapshot()
            .Where(update => update.Detail == "补全写入")
            .Select(update => update.Done)
            .ToList();
        Assert.Equal(new[] { 25 }, writeDones);
        Assert.Contains(progress.Snapshot(), update => update.Detail.StartsWith("补全完成", StringComparison.Ordinal));
    }

    // ── 工具 ────────────────────────────────────────────────────────────────

    private static List<int> ReadRows(TestDatabase test, int songId)
    {
        using var connection = test.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT Id FROM Songs WHERE Id = $id";
        cmd.Parameters.AddWithValue("$id", songId);
        var rows = new List<int>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read()) rows.Add(reader.GetInt32(0));
        return rows;
    }

    private static void InterlockedMax(ref int target, int value)
    {
        int current;
        while (value > (current = Volatile.Read(ref target)))
        {
            if (Interlocked.CompareExchange(ref target, value, current) == current) break;
        }
    }
}
