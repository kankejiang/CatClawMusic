namespace CatClawMusic.Core.AI;

/// <summary>聊天附件（当前只支持文本类文件）：只带文件名与文本内容，图片/二进制不进入模型上下文。</summary>
public sealed record ChatAttachment(string Name, string Text);

/// <summary>
/// 聊天附件规则：允许的扩展名、单文件/总量上限、附件内容如何拼进用户消息。
/// 对齐 Android <c>ChatAttachmentLoader</c> 的「文本附件」子集。
/// </summary>
public static class ChatAttachmentRules
{
    public const int MaxCount = 3;
    public const int MaxCharsPerFile = 12_000;
    public const int MaxPromptChars = 24_000;
    public const string AttachmentOnlyDefault = "请阅读这些附件并回答。";

    /// <summary>允许的文本类扩展名（小写，含点）。</summary>
    public static IReadOnlyList<string> TextExtensions { get; } = Array.AsReadOnly(new[]
    {
        ".txt", ".md", ".markdown", ".json", ".csv", ".log", ".xml", ".yaml", ".yml",
        ".ini", ".cfg", ".conf", ".cs", ".kt", ".java", ".js", ".ts", ".py", ".sql",
        ".html", ".css", ".lrc", ".srt", ".ttml",
    });

    public static bool IsSupportedExtension(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        string ext = Path.GetExtension(path);
        return ext.Length > 0 && TextExtensions.Contains(ext, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>读盘后规整：空内容返回 null；超长截断并标注。</summary>
    public static ChatAttachment? Normalize(string? name, string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        string trimmed = text.Trim();
        if (trimmed.Length == 0) return null;

        string label = string.IsNullOrWhiteSpace(name) ? "附件.txt" : Path.GetFileName(name.Trim());
        if (trimmed.Length > MaxCharsPerFile)
        {
            trimmed = trimmed[..MaxCharsPerFile] + "\n…（附件过长，已截断）";
        }
        return new ChatAttachment(label, trimmed);
    }

    /// <summary>
    /// 把用户输入与附件拼成一条要发给模型的消息：先说明、后逐个用围栏代码块包住附件内容。
    /// 没有附件时原样返回用户输入。
    /// </summary>
    public static string BuildPrompt(string? userText, IReadOnlyList<ChatAttachment>? attachments)
    {
        string text = (userText ?? "").Trim();
        if (attachments is null || attachments.Count == 0) return text;

        var builder = new System.Text.StringBuilder();
        builder.AppendLine(text.Length > 0 ? text : AttachmentOnlyDefault);
        foreach (ChatAttachment attachment in attachments.Take(MaxCount))
        {
            builder.AppendLine();
            builder.AppendLine($"【附件：{attachment.Name}】");
            builder.AppendLine("```");
            builder.AppendLine(attachment.Text);
            builder.AppendLine("```");
        }

        string combined = builder.ToString().TrimEnd();
        return combined.Length <= MaxPromptChars
            ? combined
            : combined[..MaxPromptChars] + "\n…（附件内容过长，已截断）";
    }
}
