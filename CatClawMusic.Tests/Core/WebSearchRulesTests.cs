using System.Text.Json;
using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.AI;
using Xunit;

namespace CatClawMusic.Tests.Core;

/// <summary>
/// WebSearch 纯规则：三源 HTML 解析、DDG 跳转解包、MCP 剥壳、查询构造、跨源去重排序、摘要截断。
/// 用例 HTML 与 Android <c>WebSearchTest.kt</c> 同源，便于两端结果对照。
/// </summary>
public sealed class WebSearchRulesTests
{
    private const string BingPage = """
        <ol><li class="b_algo">
          <h2><a href="//cn.bing.com/a/1">猫爪<em>音乐</em> 官网</a></h2>
          <p>一个 &quot;本地&quot; 播放器</p>
        </li>
        <li class="b_algo"><h2><a href="https://m.example/x">第二条</a></h2><p>摘要二</p></li>
        <li class="b_algo"><h2><a href="https://m.example/y">第三条</a></h2></li>
        </ol>
        """;

    private const string BaiduPage = """
        <h3 class="t"><a href="/s?wd=x&real=1">百度结果 &amp; 更多</a></h3>
        <h3 class="t"><a href="https://other.site/p">另一条</a></h3>
        """;

    private const string DuckDuckGoPage = """
        <a class="result__a" href="//duckduckgo.com/l/?uddg=https%3A%2F%2Freal.site%2Fpage&rut=abc">DDG 标题</a>
        <a class="result__snippet" href="#">摘要 <b>三</b></a>
        <a class="result__a" href="https://direct.site/">直链结果</a>
        """;

    // ---------- Bing ----------

    [Fact]
    public void ParseBingYieldsTitleUrlAndSnippet()
    {
        IReadOnlyList<WebSearchHit> hits = WebSearchRules.ParseBing(BingPage);

        Assert.Equal(3, hits.Count);
        Assert.Equal("猫爪 音乐 官网", hits[0].Title);
        Assert.Equal("https://cn.bing.com/a/1", hits[0].Url);
        Assert.Equal("一个 \"本地\" 播放器", hits[0].Snippet);
        Assert.Equal("摘要二", hits[1].Snippet);
        Assert.Equal("", hits[2].Snippet);
    }

    [Fact]
    public void ParseBingCapsAtEightAndToleratesGarbage()
    {
        string many = string.Concat(Enumerable.Range(1, 12)
            .Select(i => $"""<li class="b_algo"><h2><a href="https://s/{i}">r{i}</a></h2></li>"""));

        Assert.Equal(WebSearchRules.MaxResults, WebSearchRules.ParseBing(many).Count);
        Assert.Empty(WebSearchRules.ParseBing(null));
        Assert.Empty(WebSearchRules.ParseBing("<html>验证码</html>"));
    }

    // ---------- 百度 ----------

    [Fact]
    public void ParseBaiduPrefixesRelativeLinks()
    {
        IReadOnlyList<WebSearchHit> hits = WebSearchRules.ParseBaidu(BaiduPage);

        Assert.Equal(2, hits.Count);
        Assert.Equal("https://www.baidu.com/s?wd=x&real=1", hits[0].Url);
        Assert.Equal("https://other.site/p", hits[1].Url);
        Assert.Equal("百度结果 & 更多", hits[0].Title);
    }

    // ---------- DuckDuckGo ----------

    [Fact]
    public void ParseDuckDuckGoUnwrapsRedirectsAndPairsSnippets()
    {
        IReadOnlyList<WebSearchHit> hits = WebSearchRules.ParseDuckDuckGo(DuckDuckGoPage);

        Assert.Equal(2, hits.Count);
        Assert.Equal("https://real.site/page", hits[0].Url);
        Assert.Equal("摘要 三", hits[0].Snippet);
        Assert.Equal("https://direct.site/", hits[1].Url);
        Assert.Equal("", hits[1].Snippet);
    }

    [Fact]
    public void UnwrapDuckDuckGoHandlesPlusAndNonRedirect()
    {
        Assert.Equal(
            "https://real.site/a b",
            WebSearchRules.UnwrapDuckDuckGo("//duckduckgo.com/l/?uddg=https%3A%2F%2Freal.site%2Fa+b"));
        Assert.Equal(
            "https://plain.site/x",
            WebSearchRules.UnwrapDuckDuckGo("https://plain.site/x"));
        Assert.Equal("", WebSearchRules.UnwrapDuckDuckGo(""));
    }

    // ---------- MCP ----------

    [Fact]
    public void ParseMcpTextHandlesBareJsonAndSse()
    {
        const string bare = """
            {"result":{"content":[{"type":"text","text":"第一段"},{"type":"text","text":"第二段"}]}}
            """;
        Assert.Equal("第一段\n第二段", WebSearchRules.ParseMcpText(bare));

        const string sse = "event: message\ndata: {\"result\":{\"content\":[{\"text\":\"SSE 正文\"}]}}\ndata: [DONE]\n";
        Assert.Equal("SSE 正文", WebSearchRules.ParseMcpText(sse));

        Assert.Null(WebSearchRules.ParseMcpText("not json"));
        Assert.Null(WebSearchRules.ParseMcpText("""{"result":{"content":[]}}"""));
        Assert.Null(WebSearchRules.ParseMcpText(null));
    }

    // ---------- 清洗 / 查询构造 ----------

    [Fact]
    public void CleanTextStripsTagsEntitiesAndCollapsesWhitespace() =>
        Assert.Equal("a b & c", WebSearchRules.CleanText("  <em>a</em>&nbsp;b &amp; <b>c</b>  "));

    [Theory]
    [InlineData(null, null)]
    [InlineData("   ", null)]
    [InlineData("  猫爪   音乐  ", "猫爪 音乐")]
    [InlineData("cat claw", "cat claw")]
    public void NormalizeQueryCollapsesWhitespace(string? input, string? expected) =>
        Assert.Equal(expected, WebSearchRules.NormalizeQuery(input));

    [Fact]
    public void BuildUrlsEncodeQueryAndKeepAndroidShape()
    {
        string bing = WebSearchRules.BuildBingUrl("猫爪音乐");
        Assert.StartsWith("https://cn.bing.com/search?q=", bing);
        Assert.Contains("q=%E7%8C%AB%E7%88%AA%E9%9F%B3%E4%B9%90", bing);
        Assert.Contains("mkt=zh-CN", bing);

        Assert.Contains("wd=%E7%8C%AB%E7%88%AA", WebSearchRules.BuildBaiduUrl("猫爪"));
        Assert.StartsWith("https://html.duckduckgo.com/html/?q=", WebSearchRules.BuildDuckDuckGoUrl("猫爪"));
        Assert.Equal("a%20b", WebSearchRules.EncodeQuery("a b"));
    }

    [Fact]
    public void BuildExaPayloadIsValidJsonRpc()
    {
        string payload = WebSearchRules.BuildExaRequestPayload("猫爪\"音乐");
        using JsonDocument document = JsonDocument.Parse(payload);
        JsonElement root = document.RootElement;

        Assert.Equal("2.0", root.GetProperty("jsonrpc").GetString());
        Assert.Equal("tools/call", root.GetProperty("method").GetString());
        JsonElement parameters = root.GetProperty("params");
        Assert.Equal("web_search_exa", parameters.GetProperty("name").GetString());
        Assert.Equal("猫爪\"音乐", parameters.GetProperty("arguments").GetProperty("query").GetString());
        Assert.Equal(8, parameters.GetProperty("arguments").GetProperty("numResults").GetInt32());
        Assert.Equal(10000, parameters.GetProperty("arguments").GetProperty("contextMaxCharacters").GetInt32());
        Assert.Equal("fallback", parameters.GetProperty("arguments").GetProperty("livecrawl").GetString());
    }

    // ---------- 跨源合并 ----------

    [Fact]
    public void MergeSourcesKeepsPriorityOrderAndDedupesCaseInsensitively()
    {
        var bing = new[] { new WebSearchHit("A", "https://Site.A/") };
        var baidu = new[]
        {
            new WebSearchHit("a 重复", "https://site.a/"),
            new WebSearchHit("B", "https://b.site/"),
        };

        IReadOnlyList<WebSearchHit> merged = WebSearchRules.MergeSources(bing, baidu);

        Assert.Equal(new[] { "https://Site.A/", "https://b.site/" }, merged.Select(hit => hit.Url));
    }

    [Fact]
    public void MergeSourcesDropsBlankRowsAndCapsAtEight()
    {
        var blanks = new[]
        {
            new WebSearchHit("", "https://a/"),
            new WebSearchHit("标题", ""),
            new WebSearchHit("有效", "https://ok/"),
        };
        Assert.Single(WebSearchRules.MergeSources(blanks));

        var many = Enumerable.Range(1, 12)
            .Select(i => new WebSearchHit("r" + i, $"https://s/{i}"))
            .ToArray();
        Assert.Equal(WebSearchRules.MaxResults, WebSearchRules.MergeSources(many).Count);
    }

    [Fact]
    public void MergeSourcesTruncatesLongSnippets()
    {
        var hit = new WebSearchHit("标题", "https://x/", new string('摘', 300));
        WebSearchHit merged = Assert.Single(WebSearchRules.MergeSources(new[] { hit }));

        Assert.Equal(WebSearchRules.MaxSnippetChars + 1, merged.Snippet.Length); // 含省略号
        Assert.EndsWith("…", merged.Snippet);
    }

    [Fact]
    public void FormatResultLineMatchesAndroidToolShape() =>
        Assert.Equal(
            "标题|https://x/|摘要",
            WebSearchRules.FormatResultLine(new WebSearchHit("标题", "https://x/", "摘要")));
}
