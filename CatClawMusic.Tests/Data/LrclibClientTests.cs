using System.Net;
using System.Text;
using CatClawMusic.Core.Abstractions;
using CatClawMusic.Data.Lyrics;
using Xunit;

namespace CatClawMusic.Tests.Data;

/// <summary>
/// LrclibClient 的请求参数 / JSON 解析 / 错误收敛，全部走本地 HttpMessageHandler，不联网。
/// 契约：网络或解析失败返回空结果 + LastError，不抛异常。
/// </summary>
public sealed class LrclibClientTests
{
    private const string SearchBody = """
        [
          {"id":1,"trackName":"晴天","artistName":"周杰伦","albumName":"叶惠美","duration":269.5,
           "syncedLyrics":"[00:01.00]第一行\n[00:02.00]第二行","plainLyrics":"第一行\n第二行","instrumental":false},
          {"id":2,"trackName":"晴天","artistName":"周杰伦","albumName":"","duration":300,
           "syncedLyrics":"","plainLyrics":"纯文本歌词","instrumental":false},
          {"id":3,"trackName":"晴天","artistName":"周杰伦","duration":269,
           "syncedLyrics":"","plainLyrics":"","instrumental":true}
        ]
        """;

    private static LyricsSearchTarget Target(long durationMs = 269_500) =>
        new("晴天", "周杰伦", "叶惠美", durationMs);

    [Fact]
    public async Task SearchAsync_SendsAlignedQueryAndUserAgent()
    {
        var handler = new CapturingHandler(_ => Json("[]"));
        using var client = new LrclibClient(new HttpClient(handler));

        await client.SearchAsync(new LyricsSearchTarget("Hello World", "周杰伦", ""));

        Assert.Single(handler.Requests);
        string uri = handler.Requests[0].Uri;
        Assert.StartsWith("https://lrclib.net/api/search?", uri);
        Assert.Contains("track_name=Hello%20World", uri);
        Assert.Contains("artist_name=%E5%91%A8%E6%9D%B0%E4%BC%A6", uri);
        Assert.DoesNotContain("album_name=", uri);
        Assert.Equal(LrclibClient.UserAgent, handler.Requests[0].UserAgent);
    }

    [Fact]
    public async Task SearchAsync_ParsesAndRanksCandidates()
    {
        var handler = new CapturingHandler(_ => Json(SearchBody));
        using var client = new LrclibClient(new HttpClient(handler));

        IReadOnlyList<LyricsSearchCandidate> candidates = await client.SearchAsync(Target());

        Assert.Equal(2, candidates.Count); // 纯音乐条目在客户端就被丢掉
        LyricsSearchCandidate first = candidates[0];
        Assert.Equal("lrclib", first.SourceId);
        Assert.Equal("LRCLIB", first.SourceName);
        Assert.Equal("晴天", first.TrackTitle);
        Assert.Equal("叶惠美", first.Album);
        Assert.Equal(269_500L, first.DurationMs);
        Assert.True(first.HasSyncedLyrics);
        Assert.Equal("[00:01.00]第一行\n[00:02.00]第二行", first.LyricsText);
        Assert.Contains("album_name=%E5%8F%B6%E6%83%A0%E7%BE%8E", handler.Requests[0].Uri);

        LyricsSearchCandidate second = candidates[1];
        Assert.False(second.HasSyncedLyrics);
        Assert.Equal("纯文本歌词", second.LyricsText);
        Assert.Equal(300_000L, second.DurationMs);
        Assert.True(first.Score > second.Score);
    }

    [Fact]
    public async Task SearchAsync_RespectsLimit()
    {
        const string body = """
            [
              {"trackName":"晴天","artistName":"周杰伦","albumName":"叶惠美","duration":269.5,"plainLyrics":"一"},
              {"trackName":"晴天","artistName":"周杰伦","albumName":"叶惠美","duration":269.5,"plainLyrics":"二"},
              {"trackName":"晴天","artistName":"周杰伦","albumName":"叶惠美","duration":269.5,"plainLyrics":"三"}
            ]
            """;
        var handler = new CapturingHandler(_ => Json(body));
        using var client = new LrclibClient(new HttpClient(handler));

        IReadOnlyList<LyricsSearchCandidate> candidates = await client.SearchAsync(Target(), limit: 2);

        Assert.Equal(2, candidates.Count);
    }

    [Fact]
    public async Task SearchAsync_HttpErrorConvergesWithoutThrowing()
    {
        var handler = new CapturingHandler(_ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        using var client = new LrclibClient(new HttpClient(handler));

        IReadOnlyList<LyricsSearchCandidate> candidates = await client.SearchAsync(Target());

        Assert.Empty(candidates);
        Assert.NotNull(client.LastError);
        Assert.Contains("503", client.LastError!);
    }

    [Fact]
    public async Task SearchAsync_InvalidJsonConvergesWithoutThrowing()
    {
        var handler = new CapturingHandler(_ => Json("这不是 JSON"));
        using var client = new LrclibClient(new HttpClient(handler));

        IReadOnlyList<LyricsSearchCandidate> candidates = await client.SearchAsync(Target());

        Assert.Empty(candidates);
        Assert.Contains("解析失败", client.LastError!);
    }

    [Fact]
    public async Task SearchAsync_NetworkFailureConvergesWithoutThrowing()
    {
        var handler = new CapturingHandler(_ => throw new HttpRequestException("DNS 不通"));
        using var client = new LrclibClient(new HttpClient(handler));

        IReadOnlyList<LyricsSearchCandidate> candidates = await client.SearchAsync(Target());

        Assert.Empty(candidates);
        Assert.Contains("请求失败", client.LastError!);
    }

    [Fact]
    public async Task SearchAsync_TimeoutConvergesWithoutThrowing()
    {
        var handler = new SlowHandler();
        using var client = new LrclibClient(
            new HttpClient(handler),
            timeout: TimeSpan.FromMilliseconds(1));

        IReadOnlyList<LyricsSearchCandidate> candidates = await client.SearchAsync(Target());

        Assert.Empty(candidates);
        Assert.Contains("超时", client.LastError!);
    }

    [Fact]
    public async Task SearchAsync_ClearsLastErrorAfterSuccess()
    {
        int calls = 0;
        var handler = new CapturingHandler(_ => ++calls == 1
            ? new HttpResponseMessage(HttpStatusCode.InternalServerError)
            : Json(SearchBody));
        using var client = new LrclibClient(new HttpClient(handler));

        await client.SearchAsync(Target());
        Assert.NotNull(client.LastError);

        await client.SearchAsync(Target());
        Assert.Null(client.LastError);
    }

    [Fact]
    public async Task GetExactAsync_UsesDurationSecondsAndReturnsSyncedLyrics()
    {
        const string body = """
            {"trackName":"晴天","artistName":"周杰伦","albumName":"叶惠美","duration":269.5,
             "syncedLyrics":"[00:01.00]第一行","plainLyrics":"第一行","instrumental":false}
            """;
        var handler = new CapturingHandler(_ => Json(body));
        using var client = new LrclibClient(new HttpClient(handler));

        LyricsSearchCandidate? candidate = await client.GetExactAsync(Target());

        Assert.NotNull(candidate);
        Assert.Equal("[00:01.00]第一行", candidate!.LyricsText);
        Assert.True(candidate.HasSyncedLyrics);
        Assert.Contains("/api/get?", handler.Requests[0].Uri);
        Assert.Contains("duration=269", handler.Requests[0].Uri);
        Assert.Contains("track_name=%E6%99%B4%E5%A4%A9", handler.Requests[0].Uri);
    }

    [Fact]
    public async Task GetExactAsync_SkipsRequestWhenDurationMissing()
    {
        var handler = new CapturingHandler(_ => Json("{}"));
        using var client = new LrclibClient(new HttpClient(handler));

        LyricsSearchCandidate? candidate = await client.GetExactAsync(Target(durationMs: 0));

        Assert.Null(candidate);
        Assert.Empty(handler.Requests);
        Assert.Null(client.LastError);
    }

    [Fact]
    public async Task GetExactAsync_ReturnsNullWhenLyricsEmpty()
    {
        const string body = """{"trackName":"晴天","syncedLyrics":"","plainLyrics":"","instrumental":false}""";
        var handler = new CapturingHandler(_ => Json(body));
        using var client = new LrclibClient(new HttpClient(handler));

        Assert.Null(await client.GetExactAsync(Target()));
    }

    [Fact]
    public async Task AutoMatchAsync_FallsBackToSearchWhenGetMisses()
    {
        var handler = new CapturingHandler(request => request.Uri.Contains("/api/get", StringComparison.Ordinal)
            ? new HttpResponseMessage(HttpStatusCode.NotFound)
            : Json(SearchBody));
        using var client = new LrclibClient(new HttpClient(handler));
        // AutoMatchAsync 是接口默认实现，必须通过接口调用。
        ILyricsSearchService service = client;

        LyricsSearchCandidate? candidate = await service.AutoMatchAsync(Target());

        Assert.NotNull(candidate);
        Assert.Equal("晴天", candidate!.TrackTitle);
        Assert.Equal(2, handler.Requests.Count);
        Assert.Contains("/api/get", handler.Requests[0].Uri);
        Assert.Contains("/api/search", handler.Requests[1].Uri);
    }

    // ---------- stubs ----------

    private static HttpResponseMessage Json(string json) =>
        new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private sealed record CapturedRequest(string Uri, string? UserAgent);

    /// <summary>记录请求并按回调返回响应；回调抛异常即模拟网络失败。</summary>
    private sealed class CapturingHandler : HttpMessageHandler
    {
        private readonly Func<CapturedRequest, HttpResponseMessage> _respond;

        public CapturingHandler(Func<CapturedRequest, HttpResponseMessage> respond) => _respond = respond;

        public List<CapturedRequest> Requests { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var captured = new CapturedRequest(
                // AbsoluteUri 保留百分号转义；Uri.ToString() 会把 %20/中文还原成字面量，不适合断言请求参数。
                request.RequestUri!.AbsoluteUri,
                request.Headers.TryGetValues("User-Agent", out IEnumerable<string>? values)
                    ? string.Join(" ", values)
                    : null);
            Requests.Add(captured);
            return Task.FromResult(_respond(captured));
        }
    }

    /// <summary>永不返回，用来触发客户端自己的超时预算。</summary>
    private sealed class SlowHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }
    }
}
