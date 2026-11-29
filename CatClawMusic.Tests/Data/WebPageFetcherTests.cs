using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using CatClawMusic.Core.Abstractions;
using CatClawMusic.Data.AI;
using Xunit;

namespace CatClawMusic.Tests.Data;

/// <summary>
/// WebPageFetcher + fetch_web_page 工具：请求口径、状态码/类型/超限/网络错误收敛、正文截断、
/// 工具 JSON 形状。全部走本地 HttpMessageHandler，不联网。
/// </summary>
public sealed class WebPageFetcherTests
{
    private const string SampleHtml = """
        <html><head>
          <title>示例页面</title>
          <meta name="description" content="页面简介">
        </head><body>
          <nav>导航</nav>
          <p>网页正文内容</p>
        </body></html>
        """;

    private sealed record Captured(string Url, string? UserAgent, string? Accept);

    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly Func<int, HttpResponseMessage> _respond;
        private int _calls;

        public StubHandler(Func<int, HttpResponseMessage> respond) => _respond = respond;

        public List<Captured> Requests { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Requests.Add(new Captured(
                request.RequestUri!.AbsoluteUri,
                request.Headers.TryGetValues("User-Agent", out IEnumerable<string>? agents)
                    ? string.Join(" ", agents)
                    : null,
                request.Headers.TryGetValues("Accept", out IEnumerable<string>? accept)
                    ? string.Join(",", accept)
                    : null));
            return Task.FromResult(_respond(_calls++));
        }
    }

    // 注意：StringContent 的 mediaType 不能带参数（charset 由 Encoding 自动补）
    private static HttpResponseMessage Html(string html, string contentType = "text/html") =>
        new(HttpStatusCode.OK) { Content = new StringContent(html, Encoding.UTF8, contentType) };

    private static WebPageFetcher Fetcher(HttpMessageHandler handler, TimeSpan? timeout = null) =>
        new(new HttpClient(handler), timeout);

    // ---------- 成功路径 ----------

    [Fact]
    public async Task FetchAsyncReturnsTitleAndTextAndSendsAlignedRequest()
    {
        var handler = new StubHandler(_ => Html(SampleHtml));
        using var fetcher = Fetcher(handler);

        WebPageContent page = await fetcher.FetchAsync("  https://example.com/a  ");

        Assert.True(page.IsSuccess);
        Assert.Equal("https://example.com/a", page.Url);
        Assert.Equal("示例页面", page.Title);
        Assert.Contains("简介：页面简介", page.Text);
        Assert.Contains("网页正文内容", page.Text);
        Assert.DoesNotContain("导航", page.Text);
        Assert.Contains("text/html", page.ContentType);
        Assert.False(page.Truncated);
        Assert.Null(page.Error);
        Assert.Null(fetcher.LastError);

        Captured request = Assert.Single(handler.Requests);
        Assert.Equal("https://example.com/a", request.Url);
        Assert.Equal(WebPageFetcher.UserAgent, request.UserAgent);
        Assert.Contains("text/html", request.Accept);
    }

    [Fact]
    public async Task FetchAsyncMarksLongBodyAsTruncated()
    {
        string html = "<html><body><p>" + new string('字', 9_000) + "</p></body></html>";
        var handler = new StubHandler(_ => Html(html));
        using var fetcher = Fetcher(handler);

        WebPageContent page = await fetcher.FetchAsync("https://example.com/long");

        Assert.True(page.IsSuccess);
        Assert.True(page.Truncated);
        Assert.EndsWith("…（正文已截断）", page.Text);
    }

    [Fact]
    public async Task FetchAsyncCapsOversizedBodyWithoutContentLength()
    {
        // 无 Content-Length 的 3 MB 流：读满 2 MB 后标记截断，仍给出可用正文
        byte[] body = Encoding.UTF8.GetBytes(
            "<html><body><p>" + new string('a', 3 * 1024 * 1024) + "</p></body></html>");
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new UnknownLengthContent(body),
        });
        using var fetcher = Fetcher(handler);

        WebPageContent page = await fetcher.FetchAsync("https://example.com/big");

        Assert.True(page.IsSuccess);
        Assert.True(page.Truncated);
    }

    // ---------- 状态码 / 类型 / 超限 ----------

    [Fact]
    public async Task FetchAsyncHttpErrorIsConverged()
    {
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
        using var fetcher = Fetcher(handler);

        WebPageContent page = await fetcher.FetchAsync("https://example.com/missing");

        Assert.False(page.IsSuccess);
        Assert.Contains("HTTP 404", page.Error!);
        Assert.Contains("HTTP 404", fetcher.LastError!);
        Assert.Equal("", page.Text);
    }

    [Fact]
    public async Task FetchAsyncRejectsNonHtmlContentType()
    {
        var handler = new StubHandler(_ => Html("""{"a":1}""", "application/json"));
        using var fetcher = Fetcher(handler);

        WebPageContent page = await fetcher.FetchAsync("https://api.example.com/json");

        Assert.False(page.IsSuccess);
        Assert.Contains("Content-Type", page.Error!);
        Assert.Contains("application/json", page.ContentType);
    }

    [Fact]
    public async Task FetchAsyncRejectsOversizedDeclaredContentLength()
    {
        var handler = new StubHandler(_ =>
        {
            var content = new StringContent("<html><body>x</body></html>", Encoding.UTF8, "text/html");
            content.Headers.ContentLength = 3 * 1024 * 1024;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        });
        using var fetcher = Fetcher(handler);

        WebPageContent page = await fetcher.FetchAsync("https://example.com/huge");

        Assert.False(page.IsSuccess);
        Assert.Contains("过大", page.Error!);
    }

    [Theory]
    [InlineData("text/html", true)]
    [InlineData("text/html; charset=utf-8", true)]
    [InlineData("application/xhtml+xml", true)]
    [InlineData("application/json", false)]
    [InlineData("text/plain", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsHtmlContentTypeOnlyAcceptsHtml(string? contentType, bool expected) =>
        Assert.Equal(expected, WebPageFetcher.IsHtmlContentType(contentType));

    // ---------- 网络 / 超时 / 参数 / 取消 ----------

    [Fact]
    public async Task FetchAsyncNetworkFailureIsConverged()
    {
        var handler = new StubHandler(_ => throw new HttpRequestException("DNS 解析失败"));
        using var fetcher = Fetcher(handler);

        WebPageContent page = await fetcher.FetchAsync("https://example.com/");

        Assert.False(page.IsSuccess);
        Assert.Contains("抓取失败", page.Error!);
        Assert.NotNull(fetcher.LastError);
    }

    [Fact]
    public async Task FetchAsyncTimeoutIsConverged()
    {
        var handler = new SlowHandler();
        using var fetcher = Fetcher(handler, TimeSpan.FromMilliseconds(1));

        WebPageContent page = await fetcher.FetchAsync("https://example.com/slow");

        Assert.False(page.IsSuccess);
        Assert.Contains("超时", page.Error!);
        Assert.NotNull(fetcher.LastError);
    }

    [Theory]
    [InlineData("", "请提供要抓取的 URL")]
    [InlineData("   ", "请提供要抓取的 URL")]
    [InlineData("not a url", "URL 必须以 http:// 或 https:// 开头")]
    [InlineData("ftp://example.com/x", "URL 必须以 http:// 或 https:// 开头")]
    public async Task FetchAsyncRejectsInvalidUrlsWithoutRequesting(string url, string expectedError)
    {
        var handler = new StubHandler(_ => Html(SampleHtml));
        using var fetcher = Fetcher(handler);

        WebPageContent page = await fetcher.FetchAsync(url);

        Assert.False(page.IsSuccess);
        Assert.Equal(expectedError, page.Error);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task FetchAsyncPropagatesCallerCancellation()
    {
        var handler = new StubHandler(_ => Html(SampleHtml));
        using var fetcher = Fetcher(handler);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => fetcher.FetchAsync("https://example.com/", cts.Token));
    }

    [Fact]
    public async Task LastErrorClearsAfterSuccessfulFetch()
    {
        var handler = new StubHandler(call => call == 0
            ? new HttpResponseMessage(HttpStatusCode.InternalServerError)
            : Html(SampleHtml));
        using var fetcher = Fetcher(handler);

        Assert.False((await fetcher.FetchAsync("https://example.com/")).IsSuccess);
        Assert.NotNull(fetcher.LastError);

        Assert.True((await fetcher.FetchAsync("https://example.com/")).IsSuccess);
        Assert.Null(fetcher.LastError);
    }

    // ---------- fetch_web_page 工具 ----------

    private sealed class FakeFetcher(WebPageContent content) : IWebPageFetcher
    {
        public List<string> Urls { get; } = new();

        public Task<WebPageContent> FetchAsync(string url, CancellationToken ct = default)
        {
            Urls.Add(url);
            return Task.FromResult(content);
        }
    }

    private static JsonElement ToolResult(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    [Fact]
    public void FetchWebPageToolMetadataMatchesAndroid()
    {
        var tool = new FetchWebPageTool(new FakeFetcher(WebPageContent.Fail("", "x")));

        Assert.Equal("fetch_web_page", tool.Name);
        Assert.True(tool.IsReadOnly);
        Assert.Equal(new[] { "url" }, tool.Required);
        Assert.Equal("string", tool.Properties["url"].Type);
        Assert.Contains("正文", tool.Description);
    }

    [Fact]
    public async Task FetchWebPageToolReturnsAndroidShapedJson()
    {
        var fake = new FakeFetcher(WebPageContent.Ok(
            "https://example.com/a", "标题", "正文", "text/html", truncated: false));
        var tool = new FetchWebPageTool(fake);

        JsonElement result = ToolResult(await tool.ExecuteAsync("""{"url":" https://example.com/a "}"""));

        Assert.True(result.GetProperty("success").GetBoolean());
        Assert.Equal("https://example.com/a", result.GetProperty("url").GetString());
        Assert.Equal("标题", result.GetProperty("title").GetString());
        Assert.Equal("正文", result.GetProperty("text").GetString());
        Assert.False(result.GetProperty("truncated").GetBoolean());
        Assert.Equal(new[] { "https://example.com/a" }, fake.Urls); // 参数已 trim
    }

    [Fact]
    public async Task FetchWebPageToolKeepsTruncatedFlag()
    {
        var tool = new FetchWebPageTool(new FakeFetcher(
            WebPageContent.Ok("https://x/", "", "截断正文", "text/html", truncated: true)));

        JsonElement result = ToolResult(await tool.ExecuteAsync("""{"url":"https://x/"}"""));

        Assert.True(result.GetProperty("truncated").GetBoolean());
        Assert.Equal("截断正文", result.GetProperty("text").GetString());
        Assert.Equal("", result.GetProperty("title").GetString());
    }

    [Fact]
    public async Task FetchWebPageToolReturnsErrorJson()
    {
        var tool = new FetchWebPageTool(new FakeFetcher(
            WebPageContent.Fail("https://x/", "抓取失败: HTTP 403")));

        JsonElement result = ToolResult(await tool.ExecuteAsync("""{"url":"https://x/"}"""));

        Assert.Equal("抓取失败: HTTP 403", result.GetProperty("error").GetString());
    }

    [Fact]
    public async Task FetchWebPageToolRejectsBlankAndAcceptsLinkAlias()
    {
        var fake = new FakeFetcher(WebPageContent.Ok("https://x/", "", "正文", "text/html", false));
        var tool = new FetchWebPageTool(fake);

        JsonElement blank = ToolResult(await tool.ExecuteAsync("{}"));
        Assert.Equal("请提供要抓取的 URL", blank.GetProperty("error").GetString());

        JsonElement invalid = ToolResult(await tool.ExecuteAsync("not json"));
        Assert.Equal("请提供要抓取的 URL", invalid.GetProperty("error").GetString());

        await tool.ExecuteAsync("""{"link":"https://x/"}""");
        Assert.Equal(new[] { "https://x/" }, fake.Urls);
    }

    [Fact]
    public async Task FetchWebPageToolWrapsFetcherException()
    {
        var tool = new FetchWebPageTool(new ThrowingFetcher());

        JsonElement result = ToolResult(await tool.ExecuteAsync("""{"url":"https://x/"}"""));

        Assert.Contains("抓取失败", result.GetProperty("error").GetString());
    }

    /// <summary>无 Content-Length 的响应体（验证「流超 2 MB 就截断」路径）。</summary>
    private sealed class UnknownLengthContent : HttpContent
    {
        private readonly byte[] _bytes;

        public UnknownLengthContent(byte[] bytes)
        {
            _bytes = bytes;
            Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("text/html");
        }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            stream.WriteAsync(_bytes).AsTask();

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    private sealed class SlowHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            await Task.Delay(300, cancellationToken).ConfigureAwait(false);
            return Html(SampleHtml);
        }
    }

    private sealed class ThrowingFetcher : IWebPageFetcher
    {
        public Task<WebPageContent> FetchAsync(string url, CancellationToken ct = default) =>
            throw new HttpRequestException("boom");
    }
}
