using CatClawMusic.Core.AI;
using Xunit;

namespace CatClawMusic.Tests.Core;

public class ChatAttachmentRulesTests
{
    [Theory]
    [InlineData("a.txt", true)]
    [InlineData("notes.MD", true)]
    [InlineData("song.lrc", true)]
    [InlineData("pic.png", false)]
    [InlineData("archive.zip", false)]
    [InlineData("", false)]
    public void IsSupportedExtension_ChecksWhitelist(string path, bool expected)
    {
        Assert.Equal(expected, ChatAttachmentRules.IsSupportedExtension(path));
    }

    [Fact]
    public void Normalize_EmptyContentReturnsNull()
    {
        Assert.Null(ChatAttachmentRules.Normalize("a.txt", null));
        Assert.Null(ChatAttachmentRules.Normalize("a.txt", "   "));
    }

    [Fact]
    public void Normalize_TruncatesLongContent()
    {
        string text = new string('x', ChatAttachmentRules.MaxCharsPerFile + 100);
        ChatAttachment? attachment = ChatAttachmentRules.Normalize("long.txt", text);

        Assert.NotNull(attachment);
        Assert.Contains("已截断", attachment!.Text);
        Assert.True(attachment.Text.Length < text.Length);
    }

    [Fact]
    public void BuildPrompt_NoAttachmentsReturnsUserText()
    {
        Assert.Equal("你好", ChatAttachmentRules.BuildPrompt("你好", Array.Empty<ChatAttachment>()));
        Assert.Equal("你好", ChatAttachmentRules.BuildPrompt(" 你好 ", null));
    }

    [Fact]
    public void BuildPrompt_AttachmentOnlyUsesDefaultAsk()
    {
        string prompt = ChatAttachmentRules.BuildPrompt(
            "",
            new[] { new ChatAttachment("a.txt", "内容") });

        Assert.Contains(ChatAttachmentRules.AttachmentOnlyDefault, prompt);
        Assert.Contains("【附件：a.txt】", prompt);
        Assert.Contains("内容", prompt);
    }

    [Fact]
    public void BuildPrompt_CombinesUserTextAndAttachments()
    {
        var attachments = new[]
        {
            new ChatAttachment("a.txt", "第一份"),
            new ChatAttachment("b.md", "第二份"),
        };

        string prompt = ChatAttachmentRules.BuildPrompt("整理这两份资料", attachments);

        Assert.StartsWith("整理这两份资料", prompt);
        Assert.Contains("【附件：a.txt】", prompt);
        Assert.Contains("【附件：b.md】", prompt);
        Assert.Contains("第一份", prompt);
        Assert.Contains("第二份", prompt);
    }

    [Fact]
    public void BuildPrompt_TruncatesOverlongCombinedPrompt()
    {
        var attachments = new List<ChatAttachment>();
        for (int i = 0; i < ChatAttachmentRules.MaxCount; i++)
        {
            attachments.Add(new ChatAttachment($"f{i}.txt", new string('y', ChatAttachmentRules.MaxCharsPerFile)));
        }

        string prompt = ChatAttachmentRules.BuildPrompt("长文", attachments);

        Assert.True(prompt.Length <= ChatAttachmentRules.MaxPromptChars + 30);
        Assert.Contains("已截断", prompt);
    }
}
