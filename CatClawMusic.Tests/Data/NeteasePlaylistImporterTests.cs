using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Models;
using CatClawMusic.Data;
using CatClawMusic.Data.Netease;
using CatClawMusic.Data.Repositories;
using Xunit;

namespace CatClawMusic.Tests.Data;

/// <summary>
/// 网易云歌单导入器测试：TestDatabase 真库 + 假歌单源（<see cref="NeteasePlaylistSnapshot"/> 委托），
/// 覆盖本地命中优先、在线曲入库与 remoteId 去重、三种具名失败、同名后缀、进度节奏、
/// 以及「中途失败/取消 → 事务整体回滚不留半成品」。
/// </summary>
public sealed class NeteasePlaylistImporterTests
{
    // ── 数据播种 ────────────────────────────────────────────────────────────

    private static long Scalar(TestDatabase test, string sql, Action<Microsoft.Data.Sqlite.SqliteCommand>? bind = null)
    {
        using var connection = test.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        bind?.Invoke(cmd);
        return Convert.ToInt64(cmd.ExecuteScalar());
    }

    private static long Count(TestDatabase test, string table) => Scalar(test, $"SELECT COUNT(*) FROM {table}");

    private static int SeedLocalSong(TestDatabase test, string title, string artist, int durationSeconds = 180)
    {
        using var connection = test.Open();
        int artistId;
        using (var find = connection.CreateCommand())
        {
            find.CommandText = "SELECT Id FROM Artists WHERE Name = $name LIMIT 1";
            find.Parameters.AddWithValue("$name", artist);
            object? found = find.ExecuteScalar();
            artistId = found is null or DBNull ? 0 : Convert.ToInt32(found);
        }
        if (artistId == 0)
        {
            using var insertArtist = connection.CreateCommand();
            insertArtist.CommandText = "INSERT INTO Artists (Name) VALUES ($name)";
            insertArtist.Parameters.AddWithValue("$name", artist);
            insertArtist.ExecuteNonQuery();
            artistId = Convert.ToInt32(Scalar(connection, "SELECT last_insert_rowid()"));
        }

        using var insertSong = connection.CreateCommand();
        insertSong.CommandText = """
            INSERT INTO Songs (Title, ArtistId, Duration, FilePath, FileSize, Bitrate, DateAdded, DateModified,
                               Source, Protocol, MediaStoreId)
            VALUES ($title, $artistId, $duration, $path, 1024, 320, 1000, 1000, 0, 0, 0)
            """;
        insertSong.Parameters.AddWithValue("$title", title);
        insertSong.Parameters.AddWithValue("$artistId", artistId);
        insertSong.Parameters.AddWithValue("$duration", durationSeconds);
        insertSong.Parameters.AddWithValue("$path", "/music/" + Guid.NewGuid().ToString("N") + ".mp3");
        insertSong.ExecuteNonQuery();
        return Convert.ToInt32(Scalar(connection, "SELECT last_insert_rowid()"));
    }

    private static int SeedOnlineSong(TestDatabase test, string remoteId, string title, string artist)
    {
        using var connection = test.Open();
        int artistId = 0;
        if (!string.IsNullOrWhiteSpace(artist))
        {
            using var insertArtist = connection.CreateCommand();
            insertArtist.CommandText = "INSERT INTO Artists (Name) VALUES ($name)";
            insertArtist.Parameters.AddWithValue("$name", artist);
            insertArtist.ExecuteNonQuery();
            artistId = Convert.ToInt32(Scalar(connection, "SELECT last_insert_rowid()"));
        }
        using var insertSong = connection.CreateCommand();
        insertSong.CommandText = """
            INSERT INTO Songs (Title, ArtistId, AlbumId, Duration, FilePath, FileSize, Bitrate,
                               DateAdded, DateModified, Source, Protocol, RemoteId, MediaStoreId)
            VALUES ($title, $artistId, 0, 180, $path, 0, 0, 1000, 1000, 1, 0, $remoteId, 0)
            """;
        insertSong.Parameters.AddWithValue("$title", title);
        insertSong.Parameters.AddWithValue("$artistId", artistId);
        insertSong.Parameters.AddWithValue("$path", NeteasePlaylistImporter.PlayUrlFallback(remoteId["netease:".Length..]));
        insertSong.Parameters.AddWithValue("$remoteId", remoteId);
        insertSong.ExecuteNonQuery();
        return Convert.ToInt32(Scalar(connection, "SELECT last_insert_rowid()"));
    }

    private static long Scalar(Microsoft.Data.Sqlite.SqliteConnection connection, string sql)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToInt64(cmd.ExecuteScalar());
    }

    // ── 假歌单源 ────────────────────────────────────────────────────────────

    private static OnlineTrack Track(
        string id,
        string title,
        string artist = "某歌手",
        string album = "",
        int durationSeconds = 200,
        string? coverUrl = null) =>
        new(id, title, artist, album, durationSeconds, coverUrl, Vip: false, Blocked: false);

    private static NeteasePlaylistSnapshot Snapshot(
        string name,
        params OnlineTrack[] tracks) =>
        new("3778678", name, "https://cover.example/playlist.jpg", tracks.Length, tracks);

    private static Func<string, CancellationToken, Task<NeteasePlaylistSnapshot?>> Fixed(
        NeteasePlaylistSnapshot? snapshot,
        List<string>? requestedIds = null) =>
        (playlistId, ct) =>
        {
            requestedIds?.Add(playlistId);
            return Task.FromResult(snapshot);
        };

    private static NeteasePlaylistImporter Importer(
        TestDatabase test,
        Func<string, CancellationToken, Task<NeteasePlaylistSnapshot?>> fetch) =>
        new(test.Db, new PlaylistRepository(test.Db), fetch);

    // ── 正常导入 ────────────────────────────────────────────────────────────

    [Fact]
    public async Task ImportsLocalMatchesFirstAndAddsOnlineTracks()
    {
        using var test = new TestDatabase();
        int local1 = SeedLocalSong(test, "夜航西飞", "陈粒", 240);
        int local2 = SeedLocalSong(test, "晴天", "周杰伦", 269);
        var requested = new List<string>();
        var importer = Importer(test, Fixed(
            Snapshot(
                "热歌榜",
                Track("1001", "夜航西飞", "陈粒", durationSeconds: 240),
                Track("1002", "晴天", "周杰伦", durationSeconds: 269),
                Track("1003", "新歌", "某歌手", "某专辑", 200, "https://cover.example/1.jpg")),
            requested));

        NeteasePlaylistImportResult result = await importer.ImportAsync(
            "分享歌单《热歌榜》: https://music.163.com/playlist?id=3778678 (来自@网易云音乐)");

        Assert.True(result.IsSuccess);
        Assert.Equal(new[] { "3778678" }, requested); // 链接解析后只请求一次
        Assert.Equal("热歌榜", result.PlaylistName);
        Assert.True(result.PlaylistId > 0);
        Assert.Equal(3, result.Imported);
        Assert.Equal(2, result.LocalMatched);
        Assert.Equal(1, result.Online);
        Assert.Equal(1, result.OnlineAdded);
        Assert.Equal(0, result.Skipped);

        var library = new LibraryRepository(test.Db);
        IReadOnlyList<Song> songs = await library.GetSongsAsync();
        Assert.Equal(3, songs.Count);

        Song local = songs.Single(song => song.Id == local1);
        Assert.Equal(SongSource.Local, local.Source);
        Assert.Equal(local1, local.Id);

        Song online = Assert.Single(songs, song => song.RemoteId == "netease:1003");
        Assert.Equal("新歌", online.Title);
        Assert.Equal("某歌手", online.Artist);
        Assert.Equal("某专辑", online.Album);
        Assert.Equal(200, online.DurationSeconds);
        Assert.Equal(SongSource.WebDAV, online.Source);
        Assert.Equal(ProtocolType.WebDAV, online.Protocol);
        Assert.Equal(NeteasePlaylistImporter.PlayUrlFallback("1003"), online.FilePath);
        Assert.Equal("https://cover.example/1.jpg", online.RemoteCoverPath);
        Assert.Null(online.CoverArtPath);

        var playlists = new PlaylistRepository(test.Db);
        Playlist playlist = (await playlists.GetPlaylistAsync(result.PlaylistId))!;
        Assert.Equal("热歌榜", playlist.Name);
        Assert.Equal(3, playlist.SongCount);
        List<int> order = (await playlists.GetSongsAsync(result.PlaylistId)).Select(song => song.Id).ToList();
        Assert.Equal(new[] { local1, local2, online.Id }, order);
    }

    [Fact]
    public async Task ReusesExistingOnlineSongAndDedupesWithinOneImport()
    {
        using var test = new TestDatabase();
        int existing = SeedOnlineSong(test, "netease:42", "老在线曲", "某歌手");

        var importer = Importer(test, Fixed(Snapshot(
            "去重歌单",
            Track("42", "老在线曲", durationSeconds: 180),
            Track("42", "老在线曲", durationSeconds: 180),
            Track("77", "新在线曲"),
            Track("77", "新在线曲"))));

        NeteasePlaylistImportResult result = await importer.ImportAsync("3778678");

        Assert.True(result.IsSuccess);
        Assert.Equal(2, result.Imported); // 42 已存在、77 只入库一次
        Assert.Equal(4, result.Online);
        Assert.Equal(1, result.OnlineAdded);
        Assert.Equal(2, Count(test, "Songs"));

        var playlists = new PlaylistRepository(test.Db);
        List<int> songIds = (await playlists.GetSongsAsync(result.PlaylistId)).Select(song => song.Id).ToList();
        Assert.Equal(2, songIds.Count);
        Assert.Contains(existing, songIds);
        Assert.Contains(songIds, id => id != existing);
        Assert.Equal(2, (await playlists.GetPlaylistAsync(result.PlaylistId))!.SongCount);
    }

    [Fact]
    public async Task ArtistAndAlbumRowsAreReusedAcrossTracks()
    {
        using var test = new TestDatabase();
        var importer = Importer(test, Fixed(Snapshot(
            "同专辑歌单",
            Track("1", "第一首", "同歌手", "同专辑"),
            Track("2", "第二首", "同歌手", "同专辑"))));

        NeteasePlaylistImportResult result = await importer.ImportAsync("3778678");

        Assert.True(result.IsSuccess);
        Assert.Equal(2, result.OnlineAdded);
        Assert.Equal(1, Count(test, "Artists"));
        Assert.Equal(1, Count(test, "Albums"));
        Assert.Equal(2, Count(test, "Songs"));
    }

    [Fact]
    public async Task PrimaryArtistMatchUsesLevelTwoRule()
    {
        using var test = new TestDatabase();
        int local = SeedLocalSong(test, "夜航西飞", "陈粒", 240);
        var importer = Importer(test, Fixed(Snapshot(
            "多艺术家",
            Track("1", "夜航西飞", "陈粒 / 其他", durationSeconds: 240))));

        NeteasePlaylistImportResult result = await importer.ImportAsync("3778678");

        Assert.True(result.IsSuccess);
        Assert.Equal(1, result.LocalMatched);
        Assert.Equal(0, result.OnlineAdded);
        List<int> songIds = (await new PlaylistRepository(test.Db).GetSongsAsync(result.PlaylistId))
            .Select(song => song.Id).ToList();
        Assert.Equal(new[] { local }, songIds);
    }

    [Fact]
    public async Task OnlineTracksAreNotLocalMatchCandidates()
    {
        using var test = new TestDatabase();
        SeedOnlineSong(test, "netease:42", "夜航西飞", "陈粒");
        var importer = Importer(test, Fixed(Snapshot(
            "不再重复匹配在线曲",
            Track("1001", "夜航西飞", "陈粒", durationSeconds: 240))));

        NeteasePlaylistImportResult result = await importer.ImportAsync("3778678");

        Assert.True(result.IsSuccess);
        Assert.Equal(0, result.LocalMatched); // 在线曲不应被当成"本地已有"
        Assert.Equal(1, result.OnlineAdded);
        Assert.Equal(2, Count(test, "Songs"));
    }

    [Fact]
    public async Task CoverFallsBackToPlaylistCover()
    {
        using var test = new TestDatabase();
        var importer = Importer(test, Fixed(Snapshot("封面回落", Track("1", "无封面曲"))));

        NeteasePlaylistImportResult result = await importer.ImportAsync("3778678");

        Assert.True(result.IsSuccess);
        Song online = Assert.Single(await new LibraryRepository(test.Db).GetSongsAsync());
        Assert.Equal("https://cover.example/playlist.jpg", online.RemoteCoverPath);
    }

    // ── 失败分类 ────────────────────────────────────────────────────────────

    [Fact]
    public async Task InvalidLinkIsNamedFailure()
    {
        using var test = new TestDatabase();
        var importer = Importer(test, Fixed(Snapshot("x", Track("1", "歌"))));

        NeteasePlaylistImportResult result = await importer.ImportAsync("来点周杰伦的歌");

        Assert.False(result.IsSuccess);
        Assert.Equal(NeteasePlaylistImportStatus.InvalidLink, result.Status);
        Assert.Contains("歌单 ID", result.Error);
        Assert.Equal(0, Count(test, "Playlists"));
    }

    [Fact]
    public async Task FetchFailureAndEmptyPlaylistAreNamedFailures()
    {
        using var test = new TestDatabase();

        NeteasePlaylistImportResult missing = await Importer(test, Fixed(null)).ImportAsync("3778678");
        Assert.Equal(NeteasePlaylistImportStatus.FetchFailed, missing.Status);
        Assert.Contains("取不到歌单", missing.Error);

        var throwing = Importer(test,
            (_, _) => Task.FromException<NeteasePlaylistSnapshot?>(new IOException("网络断了")));
        NeteasePlaylistImportResult failed = await throwing.ImportAsync("3778678");
        Assert.Equal(NeteasePlaylistImportStatus.FetchFailed, failed.Status);
        Assert.Contains("网络断了", failed.Error);

        NeteasePlaylistImportResult empty = await Importer(
            test,
            Fixed(new NeteasePlaylistSnapshot("3778678", "空歌单", null, 10, Array.Empty<OnlineTrack>())))
            .ImportAsync("3778678");
        Assert.Equal(NeteasePlaylistImportStatus.EmptyPlaylist, empty.Status);
        Assert.Equal(0, Count(test, "Playlists"));
    }

    // ── 同名 / 跳过 / 进度 ──────────────────────────────────────────────────

    [Fact]
    public async Task SameNamePlaylistGetsNumericSuffix()
    {
        using var test = new TestDatabase();
        var playlists = new PlaylistRepository(test.Db);
        await playlists.CreateAsync("我的歌单");
        await playlists.CreateAsync("我的歌单（2）");
        var importer = Importer(test, Fixed(Snapshot("我的歌单", Track("1", "歌"))));

        NeteasePlaylistImportResult first = await importer.ImportAsync("3778678");
        Assert.True(first.IsSuccess);
        Assert.Equal("我的歌单（3）", first.PlaylistName);

        NeteasePlaylistImportResult second = await importer.ImportAsync("3778678");
        Assert.True(second.IsSuccess);
        Assert.Equal("我的歌单（4）", second.PlaylistName);
        Assert.Equal(4, Count(test, "Playlists"));
    }

    [Fact]
    public async Task SkipsMalformedTracksAndCountsApiCap()
    {
        using var test = new TestDatabase();
        // 歌单自称 5 首，接口只给 3 首（超长歌单截断），其中 1 首缺标题
        var snapshot = new NeteasePlaylistSnapshot(
            "3778678",
            "残缺歌单",
            null,
            5,
            new[]
            {
                Track("1", "正常一"),
                new OnlineTrack("2", "", "歌手", "", 100, null, false, false),
                Track("3", "正常二"),
            });
        var importer = Importer(test, Fixed(snapshot));

        NeteasePlaylistImportResult result = await importer.ImportAsync("3778678");

        Assert.True(result.IsSuccess);
        Assert.Equal(2, result.Imported);
        Assert.Equal(3, result.Skipped); // (5-3) + 1 条缺标题
    }

    [Fact]
    public async Task ProgressReportsEvery20AndFinalTrack()
    {
        using var test = new TestDatabase();
        var tracks = Enumerable.Range(0, 45)
            .Select(index => Track(index.ToString(), "歌" + index))
            .ToArray();
        var calls = new List<(int Done, int Total)>();
        var importer = Importer(test, Fixed(Snapshot("进度歌单", tracks)));

        NeteasePlaylistImportResult result = await importer.ImportAsync(
            "3778678", (done, total) => calls.Add((done, total)));

        Assert.True(result.IsSuccess);
        Assert.Equal(45, result.Imported);
        Assert.Equal(new[] { (20, 45), (40, 45), (45, 45) }, calls);
    }

    // ── 事务性（注入失败 / 取消） ────────────────────────────────────────────

    [Fact]
    public async Task MidwayFailureRollsBackPlaylistSongsAndArtists()
    {
        using var test = new TestDatabase();
        var tracks = Enumerable.Range(0, 25)
            .Select(index => Track(index.ToString(), "歌" + index, "歌手" + index))
            .ToArray();
        var importer = Importer(test, Fixed(Snapshot("失败歌单", tracks)));

        NeteasePlaylistImportResult result = await importer.ImportAsync("3778678", (done, total) =>
        {
            if (done == 20) throw new InvalidOperationException("注入失败");
        });

        Assert.False(result.IsSuccess);
        Assert.Equal(NeteasePlaylistImportStatus.Failed, result.Status);
        Assert.Contains("已回滚", result.Error);

        // 歌单、关联、在线曲、艺人、专辑全部回滚：不会留下"建了歌单但只有一半歌"的半成品。
        Assert.Equal(0, Count(test, "Playlists"));
        Assert.Equal(0, Count(test, "PlaylistSongs"));
        Assert.Equal(0, Count(test, "Songs"));
        Assert.Equal(0, Count(test, "Artists"));
        Assert.Equal(0, Count(test, "Albums"));
    }

    [Fact]
    public async Task CancellationMidwayRollsBackEverything()
    {
        using var test = new TestDatabase();
        var tracks = Enumerable.Range(0, 25)
            .Select(index => Track(index.ToString(), "歌" + index))
            .ToArray();
        var importer = Importer(test, Fixed(Snapshot("取消歌单", tracks)));
        using var cts = new CancellationTokenSource();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await importer.ImportAsync("3778678", (done, _) =>
            {
                if (done == 20) cts.Cancel();
            }, cts.Token));

        Assert.Equal(0, Count(test, "Playlists"));
        Assert.Equal(0, Count(test, "Songs"));
        Assert.Equal(0, Count(test, "PlaylistSongs"));
    }
}
