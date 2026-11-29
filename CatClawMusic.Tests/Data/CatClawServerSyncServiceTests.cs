using System.Net;
using System.Text;
using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Settings;
using CatClawMusic.Data;
using CatClawMusic.Data.Remote;
using CatClawMusic.Data.Settings;
using Xunit;

namespace CatClawMusic.Tests.Data;

/// <summary>
/// CatClaw Server 同步门面：未配置不发请求、配置读取（URL/Key/分页/上限钳位）、
/// 测试连接/状态、SyncAsync 走真实导入器（HttpMessageHandler stub）、错误收敛到 LastError、配置即时生效。
/// </summary>
public sealed class CatClawServerSyncServiceTests
{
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

    private const string StatusJson = """
        {"songs":5,"artists":2,"albums":1,"dht_peers":3,"rate_limit":0,"device":"nas-01"}
        """;

    private const string SongsJson = """
        [
          {
            "id": 1,
            "title": "夜航西飞",
            "artist": "陈粒",
            "album": "洄游",
            "duration": 181,
            "filePath": "/music/a.flac",
            "fileSize": 12345678,
            "bitrate": 999,
            "trackNumber": 3,
            "year": 2023,
            "genre": "Indie",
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
            "filePath": "/music/b.flac",
            "fileSize": 777,
            "bitrate": 320,
            "trackNumber": 4,
            "year": 2023
          }
        ]
        """;

    private static JsonSettingsStore Json(TestDatabase test) => new(test.Paths);

    private static async Task SaveConfigAsync(
        TestDatabase test,
        string url,
        string? apiKey = null,
        int pageSize = 200,
        int maxSongs = 20000)
    {
        var json = Json(test);
        AppSettings current = await json.LoadAsync();
        await json.SaveAsync(current with
        {
            CatClawServerUrl = url,
            CatClawServerApiKey = apiKey ?? "",
            CatClawServerPageSize = pageSize,
            CatClawServerMaxSongs = maxSongs,
        });
    }

    private static CatClawServerSyncService Service(TestDatabase test, StubHandler handler)
        => new(Json(test), test.Db, new HttpClient(handler));

    // ── 一、未配置 ─────────────────────────────────────────────────────────

    [Fact]
    public async Task UnconfiguredReturnsEmptyWithoutSendingRequests()
    {
        using var test = new TestDatabase();
        var handler = new StubHandler();
        CatClawServerSyncService service = Service(test, handler);

        Assert.False(service.IsConfigured);
        Assert.False(await service.TestConnectionAsync());
        Assert.Null(await service.GetStatusAsync());
        RemoteImportResult result = await service.SyncAsync();
        Assert.Equal(0, result.Tracks);
        Assert.Equal(0, result.Inserted);
        Assert.Equal(0, result.Updated);
        Assert.Empty(handler.Requests);
        Assert.Contains("尚未配置", service.LastError);
    }

    [Fact]
    public async Task InvalidUrlIsTreatedAsUnconfigured()
    {
        using var test = new TestDatabase();
        var handler = new StubHandler();
        await SaveConfigAsync(test, "ftp://bad-host");
        CatClawServerSyncService service = Service(test, handler);

        Assert.False(service.IsConfigured);
        Assert.False(await service.TestConnectionAsync());
        Assert.Empty(handler.Requests);
    }

    // ── 二、测试连接 / 状态 ────────────────────────────────────────────────

    [Fact]
    public async Task ConfiguredTestConnectionReadsStatusAndSendsApiKey()
    {
        using var test = new TestDatabase();
        var handler = new StubHandler { Responder = _ => Json(StatusJson) };
        await SaveConfigAsync(test, "http://nas:8080/music", apiKey: "secret");
        CatClawServerSyncService service = Service(test, handler);

        Assert.True(service.IsConfigured);
        Assert.True(await service.TestConnectionAsync());

        Assert.NotNull(service.LastStatus);
        Assert.Equal(5, service.LastStatus!.Songs);
        Assert.Equal(3, service.LastStatus.DhtPeers);
        Assert.Equal("nas-01", service.LastStatus.Device);
        Assert.Null(service.LastError);
        Assert.Single(handler.Requests);
        Assert.EndsWith("/music/api/status", handler.Requests[0].RequestUri!.AbsolutePath);
        Assert.True(handler.Requests[0].Headers.TryGetValues("X-Api-Key", out var values));
        Assert.Equal("secret", values!.Single());
    }

    [Fact]
    public async Task HttpResponseFailuresPropagateToLastError()
    {
        using var test = new TestDatabase();
        var handler = new StubHandler
        {
            Responder = _ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable),
        };
        await SaveConfigAsync(test, "http://nas:8080");
        CatClawServerSyncService service = Service(test, handler);

        Assert.False(await service.TestConnectionAsync());
        Assert.Null(service.LastStatus);
        Assert.Contains("HTTP 503", service.LastError);

        handler.Responder = _ => Json("{ not json");
        Assert.Null(await service.GetStatusAsync());
        Assert.Contains("JSON", service.LastError);
    }

    // ── 三、同步导入 ───────────────────────────────────────────────────────

    [Fact]
    public async Task SyncCallsRealImporterAndWritesSongs()
    {
        using var test = new TestDatabase();
        var handler = new StubHandler
        {
            Responder = request => request.RequestUri!.AbsolutePath.EndsWith("/api/songs")
                ? Json(SongsJson)
                : Json(StatusJson),
        };
        await SaveConfigAsync(test, "http://nas:8080/music");
        CatClawServerSyncService service = Service(test, handler);

        RemoteImportResult result = await service.SyncAsync();

        Assert.Equal(2, result.Tracks);
        Assert.Equal(2, result.Inserted);
        Assert.Equal(0, result.Updated);
        Assert.Null(service.LastError);
        // 导入器按「每页都有新歌」推进：第一页拿 2 首（<pageSize），第二页重复/空 → 停止。
        Assert.Equal(2, handler.Requests.Count);
        string query = handler.Requests[0].RequestUri!.Query;
        Assert.Contains("page=1", query);
        Assert.Contains("pageSize=200", query);

        using var connection = test.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM Songs WHERE RemoteId LIKE 'catclaw:%'";
        Assert.Equal(2, Convert.ToInt32(cmd.ExecuteScalar()));
        using var first = connection.CreateCommand();
        first.CommandText = "SELECT Title FROM Songs WHERE RemoteId = 'catclaw:1'";
        Assert.Equal("夜航西飞", Convert.ToString(first.ExecuteScalar()));
    }

    [Fact]
    public async Task SyncSecondRunIsIncrementalUpdate()
    {
        using var test = new TestDatabase();
        string songsBody = SongsJson;
        var handler = new StubHandler
        {
            Responder = request => request.RequestUri!.AbsolutePath.EndsWith("/api/songs")
                ? Json(songsBody)
                : Json(StatusJson),
        };
        await SaveConfigAsync(test, "http://nas:8080");
        CatClawServerSyncService service = Service(test, handler);
        await service.SyncAsync();

        songsBody = SongsJson.Replace("夜航西飞", "夜航西飞（新版）");
        RemoteImportResult second = await service.SyncAsync();

        Assert.Equal(2, second.Tracks);
        Assert.Equal(0, second.Inserted); // 已存在 → 只更新
        Assert.Equal(2, second.Updated);
        using var connection = test.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM Songs WHERE RemoteId LIKE 'catclaw:%'";
        Assert.Equal(2, Convert.ToInt32(cmd.ExecuteScalar()));
        using var title = connection.CreateCommand();
        title.CommandText = "SELECT Title FROM Songs WHERE RemoteId = 'catclaw:1'";
        Assert.Equal("夜航西飞（新版）", Convert.ToString(title.ExecuteScalar()));
    }

    [Fact]
    public async Task SyncClampsPageSizeAndMaxSongsFromSettings()
    {
        using var test = new TestDatabase();
        var handler = new StubHandler
        {
            Responder = request => request.RequestUri!.AbsolutePath.EndsWith("/api/songs")
                ? Json(SongsJson)
                : Json(StatusJson),
        };
        await SaveConfigAsync(test, "http://nas:8080", pageSize: 9999, maxSongs: 0);
        CatClawServerSyncService service = Service(test, handler);

        RemoteImportResult result = await service.SyncAsync();

        Assert.Contains("pageSize=1000", handler.Requests[0].RequestUri!.Query); // 9999 → 1000
        Assert.Equal(1, result.Tracks); // maxSongs 0 → 钳到 1
        Assert.Equal(1, result.Inserted);
    }

    [Fact]
    public async Task SyncFetchFailureConvergesToLastError()
    {
        using var test = new TestDatabase();
        var handler = new StubHandler { Responder = _ => Json("{ not json") };
        await SaveConfigAsync(test, "http://nas:8080");
        CatClawServerSyncService service = Service(test, handler);

        RemoteImportResult result = await service.SyncAsync();

        Assert.Equal(0, result.Tracks);
        Assert.Contains("JSON", service.LastError);
        using var connection = test.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM Songs";
        Assert.Equal(0, Convert.ToInt32(cmd.ExecuteScalar()));
    }

    [Fact]
    public async Task ConfigChangeTakesEffectImmediately()
    {
        using var test = new TestDatabase();
        var handler = new StubHandler { Responder = _ => Json(StatusJson) };
        CatClawServerSyncService service = Service(test, handler);
        Assert.False(service.IsConfigured);

        await SaveConfigAsync(test, "http://nas:8080");

        Assert.True(service.IsConfigured); // 属性每次重新读设置，不需要重启
        Assert.True(await service.TestConnectionAsync());
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task CallerCancellationThrowsInsteadOfSwallowing()
    {
        using var test = new TestDatabase();
        var handler = new StubHandler { Responder = _ => Json(StatusJson) };
        await SaveConfigAsync(test, "http://nas:8080");
        CatClawServerSyncService service = Service(test, handler);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.GetStatusAsync(cts.Token));
    }
}
