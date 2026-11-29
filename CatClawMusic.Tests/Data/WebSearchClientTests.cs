using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using CatClawMusic.Core.Abstractions;
using CatClawMusic.Data.AI;
using Xunit;

namespace CatClawMusic.Tests.Data;

/// <summary>
/// 联网搜索客户端与 web_search 工具：三源并发抓取、优先级合并、Exa 短路、错误/超时收敛。
/// 全部走本地 HttpMessageHandler 返回固定 HTML 片段，不联网。
/// </summary>
public sealed class WebSearchClientTests
{
    private const string BingPage = """
        <li class="b_algo"><h2><a href="https://b1.example/1">B1</a></h2><p>bing 摘要</p></li>
        """;

    private const string BaiduPage = """
        <h3 class="t"><a href="https://d1.example/2">D1</a></h3>
        """;

    private const string DuckDuckGoPage = """
        <a class="result__a" href="https://d2.example/3">G1</a>
        <a class="result__snippet">ddg 摘要</a>
        """;

    private static HttpResponseMessage Html(string page) =>
        new(HttpStatusCode.OK) { Content = new StringContent(page, Encoding.UTF8, "text/html") };

    private static HttpResponseMessage Json(string json) =>
        new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private sealed record Captured(string Url, string Host, string? UserAgent, string? AcceptLanguage, string Body);

    private sealed class SearchStub : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, string, HttpResponseMessage> _respond;

        public SearchStub(Func<HttpRequestMessage, string, HttpResponseMessage> respond) => _respond = respond;

        public List<Captured> Requests { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            string body = request.Content is null
                ? ""
                : await request.Content.ReadAsStringAsync(cancellationToken);
            string? userAgent = request.Headers.TryGetValues("User-Agent", out IEnumerable<string>? agents)
                ? string.Join(" ", agents)
                : null;
            string? language = request.Headers.TryGetValues("Accept-Language", out IEnumerable<string>? languages)
                ? string.Join(" ", languages)
                : null;
            Requests.Add(new Captured(
                request.RequestUri!.AbsoluteUri,
                request.RequestUri.Host,
                userAgent,
                language,
                body));
            return _respond(request, body);
        }
    }

    private static WebSearchClient Client(HttpMessageHandler stub, WebSearchOptions? options = null) =>
        new(new HttpClient(stub), options);

    private static HttpResponseMessage DefaultRouter(HttpRequestMessage request) => request.RequestUri!.Host switch
    {
        "cn.bing.com" => Html(BingPage),
        "www.baidu.com" => Html(BaiduPage),
        "html.duckduckgo.com" => Html(DuckDuckGoPage),
        _ => new HttpResponseMessage(HttpStatusCode.NotFound),
    };

    // ---------- 三源解析与排序 ----------

    [Fact]
    public async Task SearchAsyncParsesSourcesInPriorityOrder()
    {
        var stub = new SearchStub((request, _) => DefaultRouter(request));
        using WebSearchClient client = Client(stub);

        WebSearchOutcome outcome = await client.SearchAsync("猫爪 音乐");

        Assert.Equal(WebSearchKind.Hits, outcome.Kind);
        Assert.Equal(3, outcome.Results.Count);
        Assert.Equal(new[] { "https://b1.example/1", "https://d1.example/2", "https://d2.example/3" },
            outcome.Results.Select(hit => hit.Url));
        Assert.Null(client.LastError);

        Captured bing = stub.Requests.Single(r => r.Host == "cn.bing.com");
        Assert.Contains("q=%E7%8C%AB%E7%88%AA%20%E9%9F%B3%E4%B9%90", bing.Url);
        Assert.Contains("Mozilla/5.0", bing.UserAgent);
        Assert.StartsWith("zh-CN", bing.AcceptLanguage);
        Assert.Contains("q=0.9", bing.AcceptLanguage);
    }

    [Fact]
    public async Task SearchAsyncDedupesAcrossSourcesCaseInsensitively()
    {
        var stub = new SearchStub((request, _) => request.RequestUri!.Host switch
        {
            "cn.bing.com" => Html("""<li class="b_algo"><h2><a href="https://Site.A/">A</a></h2></li>"""),
            "www.baidu.com" => Html("""
                <h3><a href="https://site.a/">a 重复</a></h3>
                <h3><a href="https://b.site/">B</a></h3>
                """),
            _ => Html("<html></html>"),
        });
        using WebSearchClient client = Client(stub);

        WebSearchOutcome outcome = await client.SearchAsync("x");

        Assert.Equal(new[] { "https://Site.A/", "https://b.site/" },
            outcome.Results.Select(hit => hit.Url));
    }

    [Fact]
    public async Task SearchAsyncCapsAtEightResults()
    {
        string many = string.Concat(Enumerable.Range(1, 12)
            .Select(i => $"""<li class="b_algo"><h2><a href="https://s/{i}">r{i}</a></h2></li>"""));
        var stub = new SearchStub((request, _) => request.RequestUri!.Host == "cn.bing.com"
            ? Html(many)
            : Html("<html></html>"));
        using WebSearchClient client = Client(stub);

        WebSearchOutcome outcome = await client.SearchAsync("x");

        Assert.Equal(8, outcome.Results.Count); // Android MAX_RESULTS
    }

    [Fact]
    public async Task SearchAsyncReturnsNoneWhenPagesHaveNoResults()
    {
        var stub = new SearchStub((_, _) => Html("<html><body>没有结果</body></html>"));
        using WebSearchClient client = Client(stub);

        WebSearchOutcome outcome = await client.SearchAsync("x");

        Assert.Equal(WebSearchKind.None, outcome.Kind);
        Assert.Empty(outcome.Results);
        Assert.Null(client.LastError);
    }

    // ---------- 失败 / 超时 ----------

    [Fact]
    public async Task SearchAsyncAllSourcesFailingReportsUnavailable()
    {
        var stub = new SearchStub((_, _) => throw new IOException("connection reset"));
        using WebSearchClient client = Client(stub);

        WebSearchOutcome outcome = await client.SearchAsync("x");

        Assert.Equal(WebSearchKind.Failed, outcome.Kind);
        Assert.Contains("所有搜索源都无法访问", outcome.Error!);
    }

    [Fact]
    public async Task SearchAsyncHttpErrorOnOneSourceKeepsOthers()
    {
        var stub = new SearchStub((request, _) => request.RequestUri!.Host == "cn.bing.com"
            ? new HttpResponseMessage(HttpStatusCode.Forbidden)
            : request.RequestUri.Host == "www.baidu.com" ? Html(BaiduPage) : Html("<html></html>"));
        using WebSearchClient client = Client(stub);

        WebSearchOutcome outcome = await client.SearchAsync("x");

        Assert.Equal(WebSearchKind.Hits, outcome.Kind);
        Assert.Single(outcome.Results);
        Assert.NotNull(client.LastError);
        Assert.Contains("bing", client.LastError!);
        Assert.Contains("403", client.LastError);
    }

    [Fact]
    public async Task SearchAsyncTimeoutsConvergeWithoutThrowing()
    {
        var stub = new SlowStub();
        using WebSearchClient client = Client(stub,
            new WebSearchOptions { PerSourceTimeout = TimeSpan.FromMilliseconds(1) });

        WebSearchOutcome outcome = await client.SearchAsync("x");

        Assert.Equal(WebSearchKind.Failed, outcome.Kind);
        Assert.Contains("超时", outcome.Error!);
    }

    // ---------- 查询与开关 ----------

    [Fact]
    public async Task BlankQueryNeverTouchesNetwork()
    {
        var stub = new SearchStub((_, _) => Html("<html></html>"));
        using WebSearchClient client = Client(stub);

        WebSearchOutcome outcome = await client.SearchAsync("   ");

        Assert.Equal(WebSearchKind.Failed, outcome.Kind);
        Assert.Contains("请提供搜索关键词", outcome.Error!);
        Assert.Empty(stub.Requests);
    }

    [Fact]
    public async Task DisabledSourcesAreNotRequested()
    {
        var stub = new SearchStub((request, _) => DefaultRouter(request));
        using WebSearchClient client = Client(stub, new WebSearchOptions
        {
            EnableBaidu = false,
            EnableDuckDuckGo = false,
        });

        WebSearchOutcome outcome = await client.SearchAsync("x");

        Assert.Equal(WebSearchKind.Hits, outcome.Kind);
        Captured request = Assert.Single(stub.Requests);
        Assert.Equal("cn.bing.com", request.Host);
    }

    // ---------- Exa ----------

    private static string LongExaText() => string.Concat(Enumerable.Repeat("Exa 内容。", 20));

    [Fact]
    public async Task ExaHitShortCircuitsHtmlSources()
    {
        var stub = new SearchStub((request, body) => request.RequestUri!.Host == "mcp.exa.ai"
            ? Json("{\"result\":{\"content\":[{\"text\":\"" + LongExaText() + "\"}]}}")
            : Html(BingPage));
        using WebSearchClient client = Client(stub, new WebSearchOptions { EnableExa = true });

        WebSearchOutcome outcome = await client.SearchAsync("猫爪音乐");

        Assert.Equal(WebSearchKind.Exa, outcome.Kind);
        Assert.Equal(LongExaText(), outcome.ExaContent);
        Captured exa = Assert.Single(stub.Requests);
        Assert.Contains("web_search_exa", exa.Body);
        Assert.Contains("猫爪音乐", exa.Body);
        Assert.Null(client.LastError);
    }

    [Fact]
    public async Task ShortExaFallsThroughToEngines()
    {
        var stub = new SearchStub((request, _) => request.RequestUri!.Host == "mcp.exa.ai"
            ? Json("""{"result":{"content":[{"text":"太短"}]}}""")
            : DefaultRouter(request));
        using WebSearchClient client = Client(stub, new WebSearchOptions { EnableExa = true });

        WebSearchOutcome outcome = await client.SearchAsync("猫爪音乐");

        Assert.Equal(WebSearchKind.Hits, outcome.Kind);
        Assert.Equal(4, stub.Requests.Count); // exa + 三源
    }

    [Fact]
    public async Task ExaFailureFallsThroughAndIsNoted()
    {
        var stub = new SearchStub((request, _) => request.RequestUri!.Host == "mcp.exa.ai"
            ? new HttpResponseMessage(HttpStatusCode.InternalServerError)
            : DefaultRouter(request));
        using WebSearchClient client = Client(stub, new WebSearchOptions { EnableExa = true });

        WebSearchOutcome outcome = await client.SearchAsync("猫爪音乐");

        Assert.Equal(WebSearchKind.Hits, outcome.Kind);
        Assert.Contains("exa", client.LastError!);
    }

    [Fact]
    public async Task ExaKeyEnablesExaWithoutExplicitSwitch()
    {
        var stub = new SearchStub((request, _) => request.RequestUri!.Host == "mcp.exa.ai"
            ? Json("{\"result\":{\"content\":[{\"text\":\"" + LongExaText() + "\"}]}}")
            : Html(BingPage));
        using WebSearchClient client = Client(stub, new WebSearchOptions { ExaApiKey = "key-1" });

        WebSearchOutcome outcome = await client.SearchAsync("q");

        Assert.Equal(WebSearchKind.Exa, outcome.Kind);
        Assert.Single(stub.Requests);
    }

    // ---------- web_search 工具 ----------

    private sealed class FakeSearch(WebSearchOutcome outcome) : IWebSearchService
    {
        public string? LastError => null;

        public List<string> Queries { get; } = new();

        public Task<WebSearchOutcome> SearchAsync(string query, CancellationToken ct = default)
        {
            Queries.Add(query);
            return Task.FromResult(outcome);
        }
    }

    private static JsonElement ToolResult(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    [Fact]
    public void WebSearchToolMetadataMatchesAndroid()
    {
        var tool = new WebSearchTool(new FakeSearch(WebSearchOutcome.Empty()));

        Assert.Equal("web_search", tool.Name);
        Assert.True(tool.IsReadOnly);
        Assert.Equal(new[] { "query" }, tool.Required);
        Assert.Equal("string", tool.Properties["query"].Type);
        Assert.Contains("互联网", tool.Description);
    }

    [Fact]
    public async Task WebSearchToolReturnsHitJsonInAndroidShape()
    {
        var hits = new[]
        {
            new WebSearchHit("标题一", "https://a.example/1", "摘要一"),
            new WebSearchHit("标题二", "https://b.example/2", ""),
        };
        var fake = new FakeSearch(WebSearchOutcome.FromHits(hits));
        var tool = new WebSearchTool(fake);

        JsonElement result = ToolResult(await tool.ExecuteAsync("""{"query":" 猫爪 "}"""));

        Assert.True(result.GetProperty("success").GetBoolean());
        Assert.Equal("猫爪", result.GetProperty("query").GetString());
        Assert.Equal(new[] { "标题一|https://a.example/1|摘要一", "标题二|https://b.example/2|" },
            result.GetProperty("results").EnumerateArray().Select(item => item.GetString()));
        Assert.Contains("找到 2 条", result.GetProperty("message").GetString());
        Assert.Equal(new[] { "猫爪" }, fake.Queries); // 参数已 trim
    }

    [Fact]
    public async Task WebSearchToolReturnsExaNoneAndFailedShapes()
    {
        var exaTool = new WebSearchTool(new FakeSearch(WebSearchOutcome.Exa("Exa 正文")));
        JsonElement exa = ToolResult(await exaTool.ExecuteAsync("""{"query":"q"}"""));
        Assert.True(exa.GetProperty("success").GetBoolean());
        Assert.Equal("Exa 正文", exa.GetProperty("content").GetString());
        Assert.Contains("Exa AI 搜索", exa.GetProperty("message").GetString());

        var noneTool = new WebSearchTool(new FakeSearch(WebSearchOutcome.Empty()));
        JsonElement none = ToolResult(await noneTool.ExecuteAsync("""{"query":"q"}"""));
        Assert.False(none.GetProperty("success").GetBoolean());
        Assert.Equal(0, none.GetProperty("results").GetArrayLength());
        Assert.Contains("未找到相关结果", none.GetProperty("message").GetString());

        var failedTool = new WebSearchTool(new FakeSearch(WebSearchOutcome.Failed("全部源不可达")));
        JsonElement failed = ToolResult(await failedTool.ExecuteAsync("""{"query":"q"}"""));
        Assert.Equal("全部源不可达", failed.GetProperty("error").GetString());
    }

    [Fact]
    public async Task WebSearchToolRejectsBlankAndAcceptsKeywordAlias()
    {
        var fake = new FakeSearch(WebSearchOutcome.FromHits(Array.Empty<WebSearchHit>()));
        var tool = new WebSearchTool(fake);

        JsonElement blank = ToolResult(await tool.ExecuteAsync("{}"));
        Assert.Equal("请提供搜索关键词", blank.GetProperty("error").GetString());

        JsonElement invalid = ToolResult(await tool.ExecuteAsync("not json"));
        Assert.Equal("请提供搜索关键词", invalid.GetProperty("error").GetString());

        await tool.ExecuteAsync("""{"keyword":"夜曲"}""");
        Assert.Equal(new[] { "夜曲" }, fake.Queries);
    }


    /// <summary>永不及时返回的 handler：用来触发客户端自己的 per-source 超时。</summary>
    private sealed class SlowStub : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            await Task.Delay(300, cancellationToken).ConfigureAwait(false);
            return Html("<html></html>");
        }
    }
}
