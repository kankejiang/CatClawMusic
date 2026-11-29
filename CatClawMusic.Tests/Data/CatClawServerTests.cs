using System.Net;
using System.Text;
using CatClawMusic.Core.Abstractions;
using CatClawMusic.Data;
using CatClawMusic.Data.Remote;
using Xunit;

namespace CatClawMusic.Tests.Data;

/// <summary>
/// CatClaw Server 客户端（状态/分页歌曲/搜索/流地址/鉴权头/错误收敛）+ 导入器
/// （RemoteId 前缀、Source/Protocol、字段映射、去重/增量、分页上限、坏数据跳过）。
/// </summary>
public sealed class CatClawServerTests
{
    // ── HTTP 桩 ─────────────────────────────────────────────────────────────

    private sealed class StubHandler : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = new();
        public Func<HttpRequestMessage, HttpResponseMessage> Responder { get; set; } =
            _ => new HttpResponseMessage(HttpStatusCode.NotFound);

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(Responder(request));
        }
    }

    private static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK)
        => new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static CatClawServerClient Client(
        StubHandler handler,
        string baseUrl = "http://nas:8080/music",
        string? apiKey = null,
        TimeSpan? timeout = null)
        => new(baseUrl, apiKey, new HttpClient(handler), timeout);

    private const string TwoSongsJson = """
        [
          {
            "id": 1,
            "title": "夜航西飞",
            "artist": "陈粒",
            "album": "洄游",
            "durationSeconds": 181,
            "filePath": "/music/a.flac",
            "fileSize": 12345678,
            "bitrate": 999,
            "trackNumber": 3,
            "year": 2023,
            "genre": "Indie",
            "artistId": 11,
            "albumId": 22,
            "coverArtPath": "covers/1.jpg",
            "dateModified": 1712345678000,
            "lyricsPath": "lyrics/1.lrc"
          },
          {
            "id": 2,
            "title": "第二首",
            "artist": "陈粒",
            "album": "洄游",
            "duration": 200,
            "file_path": "/music/b.flac",
            "file_size": 999,
            "bitrate": 320,
            "track_number": 4,
            "year": 2023,
            "genre": null,
            "cover_art_path": null,
            "date_modified": 0
          }
        ]
        """;

    // ── 一、客户端 ─────────────────────────────────────────────────────────

    [Fact]
    public async Task StatusParsesCaseInsensitiveAndSnakeCaseKeys()
    {
        var handler = new StubHandler
        {
            Responder = _ => Json("""
                {"Songs":12,"artists":3,"ALBUMS":4,"dht_peers":5,"rate_limit":6,"device":"nas-01"}
                """),
        };
        CatClawServerClient client = Client(handler);

        CatClawServerStatus? status = await client.GetStatusAsync();

        Assert.NotNull(status);
        Assert.Equal(12, status!.Songs);
        Assert.Equal(3, status.Artists);
        Assert.Equal(4, status.Albums);
        Assert.Equal(5, status.DhtPeers);
        Assert.Equal(6, status.RateLimit);
        Assert.Equal("nas-01", status.Device);
        Assert.Equal("/music/api/status", handler.Requests[0].RequestUri!.AbsolutePath);
        Assert.Null(client.LastError);
    }

    [Fact]
    public async Task BadJsonAndHttpErrorConvergeToNullWithLastError()
    {
        var handler = new StubHandler { Responder = _ => Json("{ not json") };
        CatClawServerClient client = Client(handler);
        Assert.Null(await client.GetStatusAsync());
        Assert.Contains("JSON", client.LastError);

        handler.Responder = _ => new HttpResponseMessage(HttpStatusCode.InternalServerError);
        Assert.Null(await client.GetStatusAsync());
        Assert.Contains("HTTP 500", client.LastError);

        handler.Responder = _ => throw new HttpRequestException("connection refused");
        Assert.Null(await client.GetStatusAsync());
        Assert.Contains("连接失败", client.LastError);
    }

    [Fact]
    public async Task SongsSendsPagingAndMapsAllFields()
    {
        var handler = new StubHandler { Responder = _ => Json(TwoSongsJson) };
        CatClawServerClient client = Client(handler);

        IReadOnlyList<CatClawServerSong> songs = await client.GetSongsAsync(page: 2, pageSize: 50);

        Assert.Equal(2, songs.Count);
        Assert.Contains("page=2", handler.Requests[0].RequestUri!.Query);
        Assert.Contains("pageSize=50", handler.Requests[0].RequestUri!.Query);

        CatClawServerSong first = songs[0];
        Assert.Equal(1, first.Id);
        Assert.Equal("夜航西飞", first.Title);
        Assert.Equal("陈粒", first.Artist);
        Assert.Equal("洄游", first.Album);
        Assert.Equal(181, first.DurationSeconds);
        Assert.Equal("/music/a.flac", first.FilePath);
        Assert.Equal(12345678, first.FileSize);
        Assert.Equal(999, first.Bitrate);
        Assert.Equal(3, first.TrackNumber);
        Assert.Equal(2023, first.Year);
        Assert.Equal("Indie", first.Genre);
        Assert.Equal(11, first.ArtistId);
        Assert.Equal(22, first.AlbumId);
        Assert.Equal("covers/1.jpg", first.CoverArtPath);
        Assert.Equal(1712345678000, first.DateModified);
        Assert.Equal("lyrics/1.lrc", first.LyricsPath);

        // 第二种写入风格：file_path / file_size / track_number / duration / duration_seconds
        CatClawServerSong second = songs[1];
        Assert.Equal(200, second.DurationSeconds);
        Assert.Equal("/music/b.flac", second.FilePath);
        Assert.Equal(999, second.FileSize);
        Assert.Equal(4, second.TrackNumber);
        Assert.Null(second.Genre);
        Assert.Null(second.CoverArtPath);
    }

    [Fact]
    public async Task SongsSupportsObjectWrapperAndSingleObject()
    {
        var handler = new StubHandler
        {
            Responder = _ => Json("""{"songs":[{"id":7,"title":"单曲"}],"total":1}"""),
        };
        CatClawServerClient client = Client(handler);
        IReadOnlyList<CatClawServerSong> wrapped = await client.GetSongsAsync();
        Assert.Single(wrapped);
        Assert.Equal(7, wrapped[0].Id);

        handler.Responder = _ => Json("""{"id":8,"title":"单对象"}""");
        IReadOnlyList<CatClawServerSong> single = await client.GetSongsAsync();
        Assert.Single(single);
        Assert.Equal(8, single[0].Id);
    }

    [Fact]
    public async Task SearchEscapesKeywordLikeEscapeDataString()
    {
        var handler = new StubHandler { Responder = _ => Json(TwoSongsJson) };
        CatClawServerClient client = Client(handler);

        IReadOnlyList<CatClawServerSong> songs = await client.SearchAsync("夜航 西飞&x");

        Assert.Equal(2, songs.Count);
        string query = handler.Requests[0].RequestUri!.Query;
        Assert.Contains("q=%E5%A4%9C%E8%88%AA%20%E8%A5%BF%E9%A3%9E%26x", query);
        Assert.DoesNotContain("+", query);
    }

    [Fact]
    public async Task StreamAndAssetUrlsResolveAgainstServerRoot()
    {
        CatClawServerClient client = Client(new StubHandler());
        Assert.Equal("http://nas:8080/music/api/stream/7", client.ResolveStreamUrl(7));
        Assert.Equal("http://nas:8080/music/api/stream/7", await client.ResolveStreamUrlAsync(7));
        Assert.Equal("http://nas:8080/music/covers/1.jpg", client.CoverUrl("covers/1.jpg"));
        Assert.Equal("http://nas:8080/music/covers/1.jpg", client.CoverUrl("/covers/1.jpg"));
        Assert.Equal("https://cdn.example/1.jpg", client.CoverUrl("https://cdn.example/1.jpg"));
        Assert.Null(client.CoverUrl(null));
        Assert.Null(client.CoverUrl("  "));

        CatClawServerClient unconfigured = new("", null, new HttpClient(new StubHandler()));
        Assert.False(unconfigured.IsConfigured);
        Assert.Equal("", unconfigured.ResolveStreamUrl(7));
        Assert.Null(unconfigured.CoverUrl("covers/1.jpg"));
    }

    [Fact]
    public async Task ApiKeyHeaderIsOptional()
    {
        var handler = new StubHandler { Responder = _ => Json("""{"songs":0}""") };
        CatClawServerClient withKey = Client(handler, apiKey: " secret-key ");
        await withKey.GetStatusAsync();
        Assert.True(handler.Requests[0].Headers.TryGetValues("X-Api-Key", out var values));
        Assert.Equal("secret-key", values!.Single());

        handler.Requests.Clear();
        CatClawServerClient withoutKey = Client(handler);
        await withoutKey.GetStatusAsync();
        Assert.False(handler.Requests[0].Headers.Contains("X-Api-Key"));
    }

    [Fact]
    public async Task UnconfiguredClientSendsNoRequests()
    {
        var handler = new StubHandler();
        var client = new CatClawServerClient("ftp://bad-host", null, new HttpClient(handler));

        Assert.False(client.IsConfigured);
        Assert.Null(await client.GetStatusAsync());
        Assert.Empty(await client.GetSongsAsync());
        Assert.Empty(await client.SearchAsync("x"));
        Assert.Empty(handler.Requests);
        Assert.False(string.IsNullOrWhiteSpace(client.LastError));

        CatClawServerClient empty = new("", null, new HttpClient(handler));
        Assert.Null(await empty.GetStatusAsync());
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task CallerCancellationThrowsInsteadOfSwallowing()
    {
        var handler = new StubHandler { Responder = _ => Json("""{"songs":0}""") };
        CatClawServerClient client = Client(handler);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.GetStatusAsync(cts.Token));
    }

    // ── 二、导入器 ─────────────────────────────────────────────────────────

    private sealed class FakeServerClient : ICatClawServerClient
    {
        public bool Configured { get; set; } = true;
        public List<CatClawServerSong> Songs { get; } = new();
        public List<int> PageRequests { get; } = new();
        public bool IgnorePaging { get; set; }
        public string? LastError => null;
        public bool IsConfigured => Configured;
        public string BaseUrl => "http://server";

        public Task<bool> TestConnectionAsync(CancellationToken ct = default) =>
            Task.FromResult(Configured);

        public Task<CatClawServerStatus?> GetStatusAsync(CancellationToken ct = default) =>
            Task.FromResult<CatClawServerStatus?>(new CatClawServerStatus(Songs.Count, 0, 0));

        public Task<IReadOnlyList<CatClawServerSong>> GetSongsAsync(
            int page = 1, int pageSize = CatClawServerRules.DefaultPageSize, CancellationToken ct = default)
        {
            PageRequests.Add(page);
            if (!Configured) return Task.FromResult<IReadOnlyList<CatClawServerSong>>(Array.Empty<CatClawServerSong>());
            IReadOnlyList<CatClawServerSong> pageSongs = IgnorePaging
                ? Songs
                : Songs.Skip((Math.Max(1, page) - 1) * pageSize).Take(pageSize).ToList();
            return Task.FromResult(pageSongs);
        }

        public Task<IReadOnlyList<CatClawServerSong>> SearchAsync(
            string keyword, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<CatClawServerSong>>(Songs);

        public Task<string?> ResolveStreamUrlAsync(int songId, CancellationToken ct = default) =>
            Task.FromResult<string?>(ResolveStreamUrl(songId));

        public string ResolveStreamUrl(int songId) => $"http://server/api/stream/{songId}";

        public string? CoverUrl(string? coverArtPath) => AssetUrl(coverArtPath);

        public string? AssetUrl(string? path) =>
            string.IsNullOrWhiteSpace(path) ? null : "http://server/" + path.TrimStart('/');
    }

    private static CatClawServerSong Song(
        int id,
        string title,
        string artist = "陈粒",
        string album = "洄游",
        string? cover = "covers/1.jpg",
        string? lyrics = "lyrics/1.lrc",
        long dateModified = 1_712_345_678_000)
        => new(
            Id: id,
            Title: title,
            Artist: artist,
            Album: album,
            DurationSeconds: 180,
            FilePath: $"/music/{id}.flac",
            FileSize: 1234 + id,
            Bitrate: 999,
            TrackNumber: 1,
            Year: 2023,
            Genre: "Indie",
            ArtistId: 11,
            AlbumId: 22,
            CoverArtPath: cover,
            DateModified: dateModified,
            LyricsPath: lyrics);

    private static int Count(TestDatabase test, string table)
    {
        using var connection = test.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = $"SELECT COUNT(*) FROM {table}";
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    private sealed record ImportedSong(
        int Id,
        string Title,
        string FilePath,
        long FileSize,
        int Bitrate,
        string? Genre,
        string? RemoteId,
        int Source,
        int Protocol,
        string? CoverArtPath,
        string? RemoteCoverPath,
        string? LyricsPath,
        long DateAdded,
        long DateModified,
        int ArtistId,
        int AlbumId);

    private static ImportedSong? ReadImported(TestDatabase test, string remoteId)
    {
        using var connection = test.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT Id, Title, FilePath, COALESCE(FileSize, 0), COALESCE(Bitrate, 0), Genre,
                   RemoteId, COALESCE(Source, 0), COALESCE(Protocol, 0), CoverArtPath,
                   RemoteCoverPath, LyricsPath, COALESCE(DateAdded, 0), COALESCE(DateModified, 0),
                   COALESCE(ArtistId, 0), COALESCE(AlbumId, 0)
            FROM Songs WHERE RemoteId = $remoteId
            """;
        cmd.Parameters.AddWithValue("$remoteId", remoteId);
        using var reader = cmd.ExecuteReader();
        if (!reader.Read()) return null;
        return new ImportedSong(
            reader.GetInt32(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetInt64(3),
            reader.GetInt32(4),
            reader.IsDBNull(5) ? null : reader.GetString(5),
            reader.IsDBNull(6) ? null : reader.GetString(6),
            reader.GetInt32(7),
            reader.GetInt32(8),
            reader.IsDBNull(9) ? null : reader.GetString(9),
            reader.IsDBNull(10) ? null : reader.GetString(10),
            reader.IsDBNull(11) ? null : reader.GetString(11),
            reader.GetInt64(12),
            reader.GetInt64(13),
            reader.GetInt32(14),
            reader.GetInt32(15));
    }

    [Fact]
    public async Task ImporterInsertsSongsWithRemoteConventions()
    {
        using var test = new TestDatabase();
        var server = new FakeServerClient();
        server.Songs.Add(Song(1, "夜航西飞"));
        server.Songs.Add(Song(2, "第二首", cover: null, lyrics: null));
        var importer = new CatClawServerImporter(test.Db);

        RemoteImportResult result = await importer.ImportAsync(server);

        Assert.Equal(2, result.Tracks);
        Assert.Equal(2, result.Inserted);
        Assert.Equal(0, result.Updated);
        Assert.Equal(2, Count(test, "Songs"));
        Assert.Equal(1, Count(test, "Artists"));
        Assert.Equal(1, Count(test, "Albums"));

        ImportedSong first = Assert.IsType<ImportedSong>(ReadImported(test, "catclaw:1"));
        Assert.Equal("夜航西飞", first.Title);
        Assert.Equal("http://server/api/stream/1", first.FilePath);
        Assert.Equal(1235, first.FileSize);
        Assert.Equal(999, first.Bitrate);
        Assert.Equal("Indie", first.Genre);
        Assert.Equal((int)CatClawMusic.Core.Models.SongSource.WebDAV, first.Source);
        Assert.Equal((int)CatClawMusic.Core.Models.ProtocolType.WebDAV, first.Protocol);
        Assert.Equal("http://server/covers/1.jpg", first.RemoteCoverPath);
        Assert.Equal("http://server/lyrics/1.lrc", first.LyricsPath);
        Assert.Null(first.CoverArtPath); // 远程封面只写 RemoteCoverPath（UI 自动回落）
        Assert.True(first.ArtistId > 0);
        Assert.True(first.AlbumId > 0);
        Assert.True(first.DateModified > 0);
        Assert.Equal(1712345678, first.DateModified); // 服务端毫秒 → 本地秒

        ImportedSong second = Assert.IsType<ImportedSong>(ReadImported(test, "catclaw:2"));
        Assert.Null(second.RemoteCoverPath);
        Assert.Null(second.LyricsPath);

        using (var connection = test.Open())
        using (var cmd = connection.CreateCommand())
        {
            cmd.CommandText = "SELECT COALESCE(SongCount, 0) FROM Albums WHERE Id = $id";
            cmd.Parameters.AddWithValue("$id", first.AlbumId);
            Assert.Equal(2, Convert.ToInt32(cmd.ExecuteScalar()));
        }
    }

    [Fact]
    public async Task ImporterSecondRunUpdatesExistingRowsInsteadOfDuplicating()
    {
        using var test = new TestDatabase();
        var server = new FakeServerClient();
        server.Songs.Add(Song(1, "夜航西飞"));
        var importer = new CatClawServerImporter(test.Db);
        await importer.ImportAsync(server);
        ImportedSong before = Assert.IsType<ImportedSong>(ReadImported(test, "catclaw:1"));

        server.Songs[0] = Song(1, "夜航西飞（新版）") with { FileSize = 777 };
        RemoteImportResult second = await importer.ImportAsync(server);

        Assert.Equal(0, second.Inserted);
        Assert.Equal(1, second.Updated);
        Assert.Equal(1, Count(test, "Songs"));
        ImportedSong after = Assert.IsType<ImportedSong>(ReadImported(test, "catclaw:1"));
        Assert.Equal("夜航西飞（新版）", after.Title);
        Assert.Equal(777, after.FileSize);
        Assert.Equal(before.DateAdded, after.DateAdded); // 增量更新不重置添加时间
        Assert.Equal(before.Id, after.Id);
    }

    [Fact]
    public async Task ImporterDedupesRepeatedPagesAndDuplicateIds()
    {
        using var test = new TestDatabase();
        var server = new FakeServerClient { IgnorePaging = true };
        server.Songs.Add(Song(1, "夜航西飞"));
        server.Songs.Add(Song(2, "第二首"));
        server.Songs.Add(Song(2, "重复 ID"));
        var importer = new CatClawServerImporter(test.Db);

        RemoteImportResult result = await importer.ImportAsync(
            server, new CatClawServerImportOptions(PageSize: 10, MaxSongs: 100));

        Assert.Equal(2, result.Inserted);
        Assert.Equal(2, Count(test, "Songs"));
        // 服务端忽略分页时：第一页有新歌、第二页全是重复 → 停在第二页
        Assert.True(server.PageRequests.Count <= 3, $"page 请求次数异常：{server.PageRequests.Count}");
    }

    [Fact]
    public async Task ImporterRespectsMaxSongsCap()
    {
        using var test = new TestDatabase();
        var server = new FakeServerClient();
        for (int id = 1; id <= 10; id++) server.Songs.Add(Song(id, $"歌{id}"));
        var importer = new CatClawServerImporter(test.Db);

        RemoteImportResult result = await importer.ImportAsync(
            server, new CatClawServerImportOptions(PageSize: 3, MaxSongs: 3));

        Assert.Equal(3, result.Tracks);
        Assert.Equal(3, result.Inserted);
        Assert.Equal(3, Count(test, "Songs"));
    }

    [Fact]
    public async Task ImporterUpdateExistingFalseKeepsOldRows()
    {
        using var test = new TestDatabase();
        var server = new FakeServerClient();
        server.Songs.Add(Song(1, "旧标题"));
        var importer = new CatClawServerImporter(test.Db);
        await importer.ImportAsync(server);

        server.Songs[0] = Song(1, "新标题");
        RemoteImportResult second = await importer.ImportAsync(
            server, new CatClawServerImportOptions(UpdateExisting: false));

        Assert.Equal(0, second.Inserted);
        Assert.Equal(0, second.Updated);
        ImportedSong row = Assert.IsType<ImportedSong>(ReadImported(test, "catclaw:1"));
        Assert.Equal("旧标题", row.Title);
    }

    [Fact]
    public async Task ImporterSkipsBlankTitleAndBadIds()
    {
        using var test = new TestDatabase();
        var server = new FakeServerClient();
        server.Songs.Add(Song(1, "正常"));
        server.Songs.Add(Song(0, "坏 ID"));
        server.Songs.Add(Song(2, "  "));
        var importer = new CatClawServerImporter(test.Db);

        RemoteImportResult result = await importer.ImportAsync(server);

        Assert.Equal(1, result.Tracks);
        Assert.Equal(1, result.Inserted);
        Assert.Equal(1, Count(test, "Songs"));
    }

    [Fact]
    public async Task ImporterReturnsZeroWhenUnconfiguredOrEmpty()
    {
        using var test = new TestDatabase();
        var importer = new CatClawServerImporter(test.Db);

        var unconfigured = new FakeServerClient { Configured = false };
        unconfigured.Songs.Add(Song(1, "歌"));
        RemoteImportResult none = await importer.ImportAsync(unconfigured);
        Assert.Equal(0, none.Tracks);
        Assert.Equal(0, Count(test, "Songs"));

        RemoteImportResult empty = await importer.ImportAsync(new FakeServerClient());
        Assert.Equal(0, empty.Tracks);
    }
}
