namespace CatClawMusic.Core.AI;

public enum MarkdownBlockKind
{
    Paragraph,
    Heading1,
    Heading2,
    Heading3,
    Bullet,
    Quote,
    Code,
}

public sealed record MarkdownInline(string Text, bool Bold = false, bool Italic = false, bool Code = false, string? LinkUrl = null);

public sealed record MarkdownBlock(MarkdownBlockKind Kind, IReadOnlyList<MarkdownInline> Inlines, string RawText);

/// <summary>
/// 轻量 Markdown 解析（对齐 Android ChatMarkdown 的最小可用子集）：
/// 标题、段落、无序列表、引用、围栏代码块，行内粗体/斜体/行内代码/链接。
/// 只做「把模型输出排版成可读文本」，不追求完整 CommonMark；解析结果给 View 层渲染。
/// </summary>
public static class MarkdownLite
{
    public static IReadOnlyList<MarkdownBlock> Parse(string? text)
    {
        var blocks = new List<MarkdownBlock>();
        if (string.IsNullOrWhiteSpace(text)) return blocks;

        string normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');
        string[] lines = normalized.Split('\n');

        var paragraph = new List<string>();
        var codeLines = new List<string>();
        bool inCode = false;

        void FlushParagraph()
        {
            if (paragraph.Count == 0) return;
            string raw = string.Join("\n", paragraph);
            blocks.Add(new MarkdownBlock(MarkdownBlockKind.Paragraph, ParseInlines(string.Join(" ", paragraph)), raw));
            paragraph.Clear();
        }

        foreach (string line in lines)
        {
            string trimmedStart = line.TrimStart();

            if (trimmedStart.StartsWith("```", StringComparison.Ordinal))
            {
                if (inCode)
                {
                    blocks.Add(new MarkdownBlock(
                        MarkdownBlockKind.Code,
                        new[] { new MarkdownInline(string.Join("\n", codeLines)) },
                        string.Join("\n", codeLines)));
                    codeLines.Clear();
                    inCode = false;
                }
                else
                {
                    FlushParagraph();
                    inCode = true;
                }
                continue;
            }

            if (inCode)
            {
                codeLines.Add(line);
                continue;
            }

            if (string.IsNullOrWhiteSpace(line))
            {
                FlushParagraph();
                continue;
            }

            if (trimmedStart.StartsWith("### ", StringComparison.Ordinal))
            {
                FlushParagraph();
                blocks.Add(Heading(MarkdownBlockKind.Heading3, trimmedStart[4..]));
                continue;
            }
            if (trimmedStart.StartsWith("## ", StringComparison.Ordinal))
            {
                FlushParagraph();
                blocks.Add(Heading(MarkdownBlockKind.Heading2, trimmedStart[3..]));
                continue;
            }
            if (trimmedStart.StartsWith("# ", StringComparison.Ordinal))
            {
                FlushParagraph();
                blocks.Add(Heading(MarkdownBlockKind.Heading1, trimmedStart[2..]));
                continue;
            }
            if (trimmedStart.StartsWith("> ", StringComparison.Ordinal))
            {
                FlushParagraph();
                string quote = trimmedStart[2..].Trim();
                blocks.Add(new MarkdownBlock(MarkdownBlockKind.Quote, ParseInlines(quote), quote));
                continue;
            }
            if (trimmedStart.StartsWith("- ", StringComparison.Ordinal)
                || trimmedStart.StartsWith("* ", StringComparison.Ordinal)
                || trimmedStart.StartsWith("• ", StringComparison.Ordinal))
            {
                FlushParagraph();
                string bullet = trimmedStart[2..].Trim();
                blocks.Add(new MarkdownBlock(MarkdownBlockKind.Bullet, ParseInlines(bullet), bullet));
                continue;
            }

            paragraph.Add(trimmedStart.TrimEnd());
        }

        if (inCode && codeLines.Count > 0)
        {
            blocks.Add(new MarkdownBlock(
                MarkdownBlockKind.Code,
                new[] { new MarkdownInline(string.Join("\n", codeLines)) },
                string.Join("\n", codeLines)));
        }

        FlushParagraph();
        return blocks;
    }

    private static MarkdownBlock Heading(MarkdownBlockKind kind, string text)
    {
        string value = text.Trim();
        return new MarkdownBlock(kind, ParseInlines(value), value);
    }

    public static IReadOnlyList<MarkdownInline> ParseInlines(string? text)
    {
        var result = new List<MarkdownInline>();
        if (string.IsNullOrEmpty(text)) return result;

        var buffer = new System.Text.StringBuilder();

        void Flush()
        {
            if (buffer.Length == 0) return;
            result.Add(new MarkdownInline(buffer.ToString()));
            buffer.Clear();
        }

        int i = 0;
        while (i < text.Length)
        {
            char c = text[i];

            // 行内代码
            if (c == '`')
            {
                int end = text.IndexOf('`', i + 1);
                if (end > i + 1)
                {
                    Flush();
                    result.Add(new MarkdownInline(text[(i + 1)..end], Code: true));
                    i = end + 1;
                    continue;
                }
            }

            // 粗体 **text**
            if (c == '*' && i + 2 < text.Length && text[i + 1] == '*')
            {
                int end = text.IndexOf("**", i + 2, StringComparison.Ordinal);
                if (end > i + 2)
                {
                    Flush();
                    result.Add(new MarkdownInline(text[(i + 2)..end], Bold: true));
                    i = end + 2;
                    continue;
                }
            }

            // 斜体 *text*（排除 ** 与列表符号）
            if (c == '*' && (i == 0 || text[i - 1] != '*'))
            {
                int end = text.IndexOf('*', i + 1);
                if (end > i + 1)
                {
                    Flush();
                    result.Add(new MarkdownInline(text[(i + 1)..end], Italic: true));
                    i = end + 1;
                    continue;
                }
            }

            // 链接 [text](url)
            if (c == '[')
            {
                int close = text.IndexOf(']', i + 1);
                if (close > i + 1 && close + 1 < text.Length && text[close + 1] == '(')
                {
                    int urlEnd = text.IndexOf(')', close + 2);
                    if (urlEnd > close + 2)
                    {
                        Flush();
                        result.Add(new MarkdownInline(
                            text[(i + 1)..close],
                            LinkUrl: text[(close + 2)..urlEnd]));
                        i = urlEnd + 1;
                        continue;
                    }
                }
            }

            buffer.Append(c);
            i++;
        }

        Flush();
        return result;
    }
}
