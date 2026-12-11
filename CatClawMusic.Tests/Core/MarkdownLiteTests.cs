using CatClawMusic.Core.AI;
using Xunit;

namespace CatClawMusic.Tests.Core;

public class MarkdownLiteTests
{
    [Fact]
    public void Parse_EmptyReturnsEmpty()
    {
        Assert.Empty(MarkdownLite.Parse(null));
        Assert.Empty(MarkdownLite.Parse("   "));
    }

    [Fact]
    public void Parse_PlainParagraph()
    {
        IReadOnlyList<MarkdownBlock> blocks = MarkdownLite.Parse("给你找到了 3 首歌");
        MarkdownBlock block = Assert.Single(blocks);
        Assert.Equal(MarkdownBlockKind.Paragraph, block.Kind);
        Assert.Equal("给你找到了 3 首歌", Assert.Single(block.Inlines).Text);
    }

    [Fact]
    public void Parse_Headings()
    {
        IReadOnlyList<MarkdownBlock> blocks = MarkdownLite.Parse("# 标题一\n## 标题二\n### 标题三");
        Assert.Equal(3, blocks.Count);
        Assert.Equal(MarkdownBlockKind.Heading1, blocks[0].Kind);
        Assert.Equal(MarkdownBlockKind.Heading2, blocks[1].Kind);
        Assert.Equal(MarkdownBlockKind.Heading3, blocks[2].Kind);
        Assert.Equal("标题一", blocks[0].Inlines[0].Text);
    }

    [Fact]
    public void Parse_Bullets()
    {
        IReadOnlyList<MarkdownBlock> blocks = MarkdownLite.Parse("- 第一首\n- 第二首\n* 第三首");
        Assert.Equal(3, blocks.Count);
        Assert.All(blocks, block => Assert.Equal(MarkdownBlockKind.Bullet, block.Kind));
        Assert.Equal("第二首", blocks[1].Inlines[0].Text);
    }

    [Fact]
    public void Parse_InlineBoldItalicCode()
    {
        IReadOnlyList<MarkdownInline> inlines = MarkdownLite.ParseInlines("这是 **重点** 和 *斜体*，还有 `code`");
        Assert.Contains(inlines, item => item.Bold && item.Text == "重点");
        Assert.Contains(inlines, item => item.Italic && item.Text == "斜体");
        Assert.Contains(inlines, item => item.Code && item.Text == "code");
    }

    [Fact]
    public void Parse_InlineLink()
    {
        IReadOnlyList<MarkdownInline> inlines = MarkdownLite.ParseInlines("看 [这里](https://example.com) 吧");
        MarkdownInline link = Assert.Single(inlines, item => item.LinkUrl is not null);
        Assert.Equal("这里", link.Text);
        Assert.Equal("https://example.com", link.LinkUrl);
    }

    [Fact]
    public void Parse_CodeFenceKeepsRawLines()
    {
        IReadOnlyList<MarkdownBlock> blocks = MarkdownLite.Parse("说明：\n```csharp\nvar a = 1;\nvar b = 2;\n```\n结束");
        Assert.Equal(3, blocks.Count);
        Assert.Equal(MarkdownBlockKind.Code, blocks[1].Kind);
        Assert.Contains("var b = 2;", blocks[1].RawText);
    }

    [Fact]
    public void Parse_Quote()
    {
        IReadOnlyList<MarkdownBlock> blocks = MarkdownLite.Parse("> 引用一句话");
        MarkdownBlock block = Assert.Single(blocks);
        Assert.Equal(MarkdownBlockKind.Quote, block.Kind);
        Assert.Equal("引用一句话", block.Inlines[0].Text);
    }

    [Fact]
    public void Parse_UnclosedBoldFallsBackToPlainText()
    {
        IReadOnlyList<MarkdownInline> inlines = MarkdownLite.ParseInlines("这是 **没闭合的粗体");
        Assert.Contains(inlines, item => item.Text.Contains("没闭合的粗体"));
    }

    [Fact]
    public void Parse_ParagraphGluesWrappedLines()
    {
        IReadOnlyList<MarkdownBlock> blocks = MarkdownLite.Parse("第一行\n第二行");
        MarkdownBlock block = Assert.Single(blocks);
        Assert.Equal("第一行 第二行", block.Inlines[0].Text);
    }
}
