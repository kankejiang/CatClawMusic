using CatClawMusic.Core.AI;
using Xunit;

namespace CatClawMusic.Tests.Core;

/// <summary>
/// 网页正文抽取：噪音块剔除、实体解码、title/description、空白折叠、截断、坏输入容错。
/// 原则是「宁少勿脏」：抽不到要返回空文本 + 原因，不能把脚本/导航碎片当正文。
/// </summary>
public sealed class PageExtractionTests
{
    // ---------- 噪音块剔除 ----------

    [Fact]
    public void ExtractDropsScriptStyleNoscriptAndTemplate()
    {
        const string html = """
            <html><head><title>标题</title></head><body>
            <script>var evil = "<p>假正文</p>";</script>
            <style>.x { color: red; }</style>
            <noscript>请启用 JavaScript</noscript>
            <template>模板内容</template>
            <p>真正文</p>
            </body></html>
            """;

        ExtractedPage page = PageExtraction.Extract(html);

        Assert.True(page.IsSuccess);
        Assert.Equal("标题", page.Title);
        Assert.Equal("真正文", page.Text);
        Assert.DoesNotContain("假正文", page.Text);
        Assert.DoesNotContain("请启用 JavaScript", page.Text);
        Assert.DoesNotContain("模板内容", page.Text);
    }

    [Fact]
    public void ExtractDropsNavigationFurnitureAndHead()
    {
        const string html = """
            <html><head><meta charset="utf-8"><title>T</title></head><body>
            <nav>导航菜单</nav><header>页头</header>
            <p>正文</p>
            <footer>页脚</footer><aside>侧栏</aside><form>表单</form>
            <iframe>框</iframe><svg>图</svg>
            </body></html>
            """;

        ExtractedPage page = PageExtraction.Extract(html);

        Assert.True(page.IsSuccess);
        Assert.Equal("正文", page.Text);
        Assert.DoesNotContain("导航", page.Text);
        Assert.DoesNotContain("页脚", page.Text);
        Assert.DoesNotContain("侧栏", page.Text);
        Assert.DoesNotContain("表单", page.Text);
    }

    [Fact]
    public void ExtractDropsCommentsAndUnclosedNoiseBlockToEnd()
    {
        const string html = """
            <body><!-- 注释不该出现 --><p>正文</p><script>var evil = 1;
            """;

        ExtractedPage page = PageExtraction.Extract(html);

        Assert.True(page.IsSuccess);
        Assert.Equal("正文", page.Text);
        Assert.DoesNotContain("注释", page.Text);
        Assert.DoesNotContain("evil", page.Text);
    }

    // ---------- 实体解码 ----------

    [Fact]
    public void ExtractDecodesEntitiesSinglePass()
    {
        ExtractedPage page = PageExtraction.Extract(
            "<p>a &amp; b &lt;c&gt; &nbsp; d &#x4E2D;</p>");

        Assert.Equal("a & b <c> d 中", page.Text);
    }

    [Fact]
    public void ExtractDoesNotDoubleDecodeEscapedMarkup()
    {
        // &amp;lt; 表示字面量 "&lt;"，解一次就够；解两次会变成 "<" 再被当成标签
        ExtractedPage page = PageExtraction.Extract("<p>&amp;lt;b&amp;gt;</p>");
        Assert.Equal("&lt;b&gt;", page.Text);
    }

    // ---------- title / description ----------

    [Fact]
    public void ExtractTitleStripsTagsDecodesEntitiesAndCollapsesSpaces()
    {
        ExtractedPage page = PageExtraction.Extract("<html><head><title> 猫爪 <em>音乐</em> &amp; 播放器 </title></head><body><p>x</p></body></html>");
        Assert.Equal("猫爪 音乐 & 播放器", page.Title);

        Assert.Equal("", PageExtraction.ExtractTitle("<html><body>无标题</body></html>"));
        Assert.Equal("", PageExtraction.ExtractTitle(null));
    }

    [Fact]
    public void ExtractPrependsMetaDescription()
    {
        const string html = """
            <html><head>
              <meta name="description" content="一个 &quot;本地&quot; 播放器">
              <title>标题</title>
            </head><body><p>正文</p></body></html>
            """;

        ExtractedPage page = PageExtraction.Extract(html);

        Assert.Equal("标题", page.Title);
        Assert.StartsWith(PageExtraction.DescriptionPrefix, page.Text);
        Assert.Contains("一个 \"本地\" 播放器", page.Text);
        Assert.Contains("正文", page.Text);
    }

    [Fact]
    public void ExtractDescriptionHandlesAttributeOrderQuotesCaseAndOgFallback()
    {
        Assert.Equal("描述一", PageExtraction.ExtractDescription(
            """<meta content="描述一" name="description">"""));
        Assert.Equal("描述二", PageExtraction.ExtractDescription(
            "<meta NAME='DESCRIPTION' CONTENT='描述二'>"));
        Assert.Equal("og 描述", PageExtraction.ExtractDescription(
            """<meta property="og:description" content="og 描述">"""));

        // 没有 description 时不留前缀
        ExtractedPage page = PageExtraction.Extract(
            """<html><head><meta name="keywords" content="k"></head><body><p>正文</p></body></html>""");
        Assert.DoesNotContain(PageExtraction.DescriptionPrefix, page.Text);

        Assert.Equal("", PageExtraction.ExtractDescription(null));
    }

    [Fact]
    public void ExtractKeepsDescriptionWhenBodyIsEmpty()
    {
        ExtractedPage page = PageExtraction.Extract(
            """<html><head><meta name="description" content="只有简介"></head><body></body></html>""");

        Assert.True(page.IsSuccess);
        Assert.Equal("简介：只有简介", page.Text);
    }

    // ---------- 空白折叠 ----------

    [Fact]
    public void ExtractCollapsesSpacesAndBlankLines()
    {
        const string html = """
            <body><p>a    b		c</p>



            <p>d</p></body>
            """;

        Assert.Equal("a b c\n\nd", PageExtraction.Extract(html).Text);
    }

    [Fact]
    public void ExtractConvertsBrAndBlockEndsToNewlines()
    {
        Assert.Equal("上\n下", PageExtraction.Extract("<div>上<br>下</div>").Text);
        Assert.Equal("a\nb", PageExtraction.Extract("<p>a</p><div>b</div>").Text);
    }

    // ---------- 截断 ----------

    [Fact]
    public void ExtractTruncatesBodyAtEightThousandChars()
    {
        string html = "<html><body><p>" + new string('字', PageExtraction.MaxTextChars + 1_000) + "</p></body></html>";

        ExtractedPage page = PageExtraction.Extract(html);

        Assert.True(page.Truncated);
        Assert.Equal(PageExtraction.MaxTextChars + PageExtraction.TruncatedMarker.Length, page.Text.Length);
        Assert.EndsWith(PageExtraction.TruncatedMarker, page.Text);
    }

    [Fact]
    public void ExtractDoesNotMarkShortBodyAsTruncated()
    {
        ExtractedPage page = PageExtraction.Extract("<p>短正文</p>");
        Assert.False(page.Truncated);
        Assert.Equal("短正文", page.Text);
    }

    [Fact]
    public void ExtractHonoursCustomLimit()
    {
        ExtractedPage page = PageExtraction.Extract("<p>0123456789abcdef</p>", maxChars: 5);
        Assert.True(page.Truncated);
        Assert.StartsWith("01234", page.Text);
        Assert.EndsWith(PageExtraction.TruncatedMarker, page.Text);
    }

    // ---------- 错误路径 ----------

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   \r\n\t ")]
    public void ExtractRejectsEmptyInput(string? html)
    {
        ExtractedPage page = PageExtraction.Extract(html);

        Assert.False(page.IsSuccess);
        Assert.Equal("网页内容为空", page.Error);
        Assert.Equal("", page.Text);
    }

    [Fact]
    public void ExtractRejectsNonHtml()
    {
        ExtractedPage page = PageExtraction.Extract("hello world, 这不是网页");

        Assert.False(page.IsSuccess);
        Assert.Equal("内容不是 HTML", page.Error);
        Assert.Equal("", page.Text);
    }

    [Fact]
    public void ExtractToleratesBrokenMarkup()
    {
        ExtractedPage page = PageExtraction.Extract("<div>a<p>b");

        Assert.True(page.IsSuccess);
        Assert.Contains("a", page.Text);
        Assert.Contains("b", page.Text);
    }

    [Fact]
    public void ExtractBodyIsReusableWithoutTitle()
    {
        Assert.Equal("正文", PageExtraction.ExtractBody(
            "<html><head><title>T</title></head><body><p>正文</p></body></html>"));
        Assert.Equal("", PageExtraction.ExtractBody(null));
    }

    [Fact]
    public void ExtractedPageFailHasNoText() =>
        Assert.False(ExtractedPage.Fail("原因").IsSuccess);
}
