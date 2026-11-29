using CatClawMusic.Core.Net;
using Xunit;

namespace CatClawMusic.Tests.Core;

/// <summary>
/// Core/Net：HTML 实体解码与正文提取（对齐 Android core/net/HtmlText.kt）、
/// URL 内嵌凭据（UrlCredentials.kt）、远程 HTTP 纯规则（RemoteHttp.kt）。
/// </summary>
public sealed class HtmlTextTests
{
    // ---------- 实体解码 ----------

    [Theory]
    [InlineData("&amp;", "&")]
    [InlineData("&lt;", "<")]
    [InlineData("&gt;", ">")]
    [InlineData("&quot;", "\"")]
    [InlineData("&#39;", "'")]
    [InlineData("&apos;", "'")]
    [InlineData("&mdash;", "—")]
    [InlineData("&ndash;", "–")]
    [InlineData("&hellip;", "…")]
    [InlineData("&nbsp;", " ")]
    [InlineData("&#160;", " ")]
    public void DecodeNamedEntities(string input, string expected) =>
        Assert.Equal(expected, HtmlText.DecodeEntities(input));

    [Theory]
    [InlineData("&#65;", "A")]
    [InlineData("&#x41;", "A")]
    [InlineData("&#x4E2D;", "中")]
    public void DecodeNumericEntities(string input, string expected) =>
        Assert.Equal(expected, HtmlText.DecodeEntities(input));

    [Fact]
    public void DecodeNumericEntitiesHandlesAstralPlane()
    {
        string decoded = HtmlText.DecodeEntities("&#x1F600;");
        Assert.Equal("😀", decoded);
        Assert.Equal(2, decoded.Length); // 代理对
    }

    [Theory]
    [InlineData("&unknown;")]
    [InlineData("&#0;")] // 码点 0 非法
    [InlineData("&#x110000;")] // 超出 Unicode 上界
    [InlineData("&#;")]
    [InlineData("&#xZZ;")]
    [InlineData("&amp")] // 没有分号
    [InlineData("&#X41;")] // Android 的实体正则同样不认大写 X → 原样保留
    public void DecodeLeavesInvalidEntitiesUntouched(string input) =>
        Assert.Equal(input, HtmlText.DecodeEntities(input));

    [Fact]
    public void DecodeIsSinglePassSoDoubleEscapesSurvive()
    {
        // 多趟解码会把 &amp;lt; 误解成 "<"，它本来表示字面量 "&lt;"
        Assert.Equal("&lt;", HtmlText.DecodeEntities("&amp;lt;"));
        Assert.Equal("&amp;", HtmlText.DecodeEntities("&amp;amp;"));
        Assert.Equal("a & b < c", HtmlText.DecodeEntities("a &amp; b &lt; c"));
    }

    [Fact]
    public void DecodeHandlesEmptyInput() =>
        Assert.Equal("", HtmlText.DecodeEntities(null));

    // ---------- 标题 / 正文 ----------

    [Fact]
    public void TitleStripsTagsDecodesEntitiesAndCollapsesSpaces()
    {
        Assert.Equal("猫爪 & 音乐", HtmlText.Title("<title> 猫爪 &amp; 音乐 </title>"));
        Assert.Equal("猫爪 音乐", HtmlText.Title("<title>猫爪    音乐</title>"));
        Assert.Equal("", HtmlText.Title("<html><body>无标题</body></html>"));
        Assert.Equal("", HtmlText.Title(null));
    }

    [Fact]
    public void TextConvertsBlocksToNewlinesAndDropsScripts()
    {
        const string html = """
            <html><head><script>var x = 1;</script><style>.a{}</style></head>
            <body><!-- 注释 --><p>第一段</p><p>第二段</p></body></html>
            """;

        string text = HtmlText.Text(html);

        Assert.Equal("第一段\n第二段", text);
        Assert.DoesNotContain("var x", text);
        Assert.DoesNotContain("注释", text);
    }

    [Fact]
    public void TextConvertsBrToNewlineAndDecodesEntitiesAfterTagStrip()
    {
        Assert.Equal("上\n下", HtmlText.Text("<div>上<br>下</div>"));
        // 标签先剥、实体后解：&lt;b&gt; 是正文，不能被当成标签再剥一次
        Assert.Equal("a <b> c", HtmlText.Text("<p>a &lt;b&gt; c</p>"));
    }

    [Fact]
    public void TextTrimsLinesCollapsesBlankLinesAndTruncates()
    {
        Assert.Equal("a\n\nb", HtmlText.Text("<p>  a  </p>\n\n\n\n<p>  b  </p>"));
        Assert.Equal(6_000, HtmlText.Text(new string('x', 7_000)).Length);
        Assert.Equal("abc", HtmlText.Text(new string(' ', 3) + "abc" + new string(' ', 3)));
        Assert.Equal("", HtmlText.Text(null));
    }

    [Fact]
    public void TextKeepsInlineSpacesLikeAndroid()
    {
        // Android 的正文提取只 trim 行、不压行内空格
        Assert.Equal("a  b", HtmlText.Text("<p>a&nbsp;&nbsp;b</p>"));
    }

    [Fact]
    public void ToSingleLineCollapsesWhitespace() =>
        Assert.Equal("a b & c", HtmlText.ToSingleLine("  <em>a</em>&nbsp;b &amp; <b>c</b>  "));

    // ---------- URL 内嵌凭据 ----------

    [Fact]
    public void UrlCredentialsSplitExtractsBasicHeader()
    {
        (string url, string? authorization) = UrlCredentials.Split("http://user:pass@host:8080/music/a.mp3");

        Assert.Equal("http://host:8080/music/a.mp3", url);
        Assert.Equal("Basic " + Convert.ToBase64String("user:pass"u8.ToArray()), authorization);
    }

    [Fact]
    public void UrlCredentialsSplitHandlesNoPasswordPercentEncodingAndColons()
    {
        (_, string? noPassword) = UrlCredentials.Split("http://user@host/x");
        Assert.Equal("Basic " + Convert.ToBase64String("user:"u8.ToArray()), noPassword);

        (_, string? encoded) = UrlCredentials.Split("http://user%40name:p%40ss@host/x");
        Assert.Equal(
            "Basic " + Convert.ToBase64String("user@name:p@ss"u8.ToArray()),
            encoded);

        // 密码里的冒号不能被截断
        (_, string? colonPassword) = UrlCredentials.Split("http://u:p:q@host/x");
        Assert.Equal("Basic " + Convert.ToBase64String("u:p:q"u8.ToArray()), colonPassword);
    }

    [Theory]
    [InlineData("http://host/x")]
    [InlineData("https://host/x")]
    [InlineData("user:pass@host/x")]
    [InlineData("")]
    public void UrlCredentialsSplitReturnsNullWhenNoUserInfo(string url)
    {
        (string clean, string? authorization) = UrlCredentials.Split(url);
        Assert.Equal(url, clean);
        Assert.Null(authorization);
    }

    [Theory]
    [InlineData("abc%20def", "abc def")]
    [InlineData("%E4%B8%AD%E6%96%87", "中文")]
    [InlineData("a+b", "a+b")] // 加号不是空格
    [InlineData("100%", "100%")] // 残缺转义原样保留
    [InlineData("plain", "plain")]
    public void UrlCredentialsPercentDecode(string input, string expected) =>
        Assert.Equal(expected, UrlCredentials.PercentDecode(input));

    [Fact]
    public void UrlCredentialsBasicHeaderAndEmbedding()
    {
        Assert.Equal(
            "Basic " + Convert.ToBase64String("u:p"u8.ToArray()),
            UrlCredentials.BasicHeader("u", "p"));
        Assert.Null(UrlCredentials.BasicHeader(null, null));

        Assert.True(UrlCredentials.HasEmbeddedCredentials("http://u:p@host/x"));
        Assert.False(UrlCredentials.HasEmbeddedCredentials("http://host/x"));

        string embedded = UrlCredentials.Embed("http://host/music/a.mp3", "admin", "p@ss");
        Assert.True(UrlCredentials.HasEmbeddedCredentials(embedded));
        Assert.Contains("admin:", embedded);
        (string cleaned, string? authorization) = UrlCredentials.Split(embedded);
        Assert.Equal("http://host/music/a.mp3", cleaned);
        Assert.Equal("Basic " + Convert.ToBase64String("admin:p@ss"u8.ToArray()), authorization);
    }

    // ---------- 远程 HTTP 纯规则 ----------

    [Theory]
    [InlineData(301, true)]
    [InlineData(302, true)]
    [InlineData(303, true)]
    [InlineData(307, true)]
    [InlineData(308, true)]
    [InlineData(200, false)]
    [InlineData(404, false)]
    public void RemoteHttpRedirectStatuses(int statusCode, bool expected) =>
        Assert.Equal(expected, RemoteHttp.IsRedirect(statusCode));

    [Fact]
    public void RemoteHttpResolveRedirectHandlesAbsoluteRelativeAndProtocolRelative()
    {
        Assert.Equal(
            "https://other.site/a",
            RemoteHttp.ResolveRedirect("https://host/x", "https://other.site/a"));
        Assert.Equal(
            "https://host/next/page",
            RemoteHttp.ResolveRedirect("https://host/start", "/next/page"));
        Assert.Equal(
            "https://host/next",
            RemoteHttp.ResolveRedirect("https://host/start", "next"));
        // 协议相对链接继承当前 scheme（与 RFC 3986 一致）
        Assert.Equal(
            "http://cdn.site/p",
            RemoteHttp.ResolveRedirect("http://host/x", "//cdn.site/p"));
        Assert.Equal(
            "https://host/x",
            RemoteHttp.ResolveRedirect("https://host/x", null));
        // fragment 不进请求
        Assert.Equal(
            "https://other.site/a",
            RemoteHttp.ResolveRedirect("https://host/x", "https://other.site/a#section"));
    }

    [Fact]
    public void RemoteHttpExposesAlignedConstants()
    {
        Assert.Equal(10, RemoteHttp.ConnectTimeoutSeconds);
        Assert.Equal(30, RemoteHttp.ReadTimeoutSeconds);
        Assert.Equal(15, RemoteHttp.SearchCallTimeoutSeconds);
        Assert.Equal(400 * 1024, RemoteHttp.MaxHtmlBytes);
        Assert.Contains("Mozilla/5.0", RemoteHttp.BrowserUserAgent);
        Assert.Equal("zh-CN,zh;q=0.9,en;q=0.8", RemoteHttp.HtmlHeaders["Accept-Language"]);
        Assert.Equal("application/json, text/event-stream", RemoteHttp.JsonPostHeaders["Accept"]);
    }
}
