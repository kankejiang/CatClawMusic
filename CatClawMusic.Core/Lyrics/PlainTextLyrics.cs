using System.Text.RegularExpressions;

namespace CatClawMusic.Core.Lyrics;

/// <summary>
/// 没有时间戳的歌词怎么显示：每行合成 5 秒，让一篇纯文本也跟着播放往下走，
/// 而不是整篇糊在 00:00。对应 Android <c>PlainTextLyrics.kt</c>。
/// </summary>
public static class PlainTextLyrics
{
    private const long LineStepMs = 5_000;
    private static readonly Regex TagLine = new(@"\[(ti|ar|al|by|re|ve):(.+)\]",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly string[] Placeholders = { "纯音乐", "暂无歌词", "还没有歌词" };

    public static Lyrics? Parse(string content)
    {
        if (LooksLikeBinaryText(content)) return null;
        var lyrics = new Lyrics();
        int lineIndex = 0;
        string normalized = content.Replace("\r\n", "\n").Replace("\r", "\n");
        foreach (string raw in normalized.Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length == 0) continue;
            if (line.StartsWith("//", StringComparison.Ordinal)) continue;
            if (TagLine.IsMatch(line))
            {
                lineIndex++;
                continue;
            }
            if (Placeholders.Any(p => line.Contains(p, StringComparison.Ordinal))) continue;
            lyrics.Lines.Add(new LyricLine { StartMs = lineIndex * LineStepMs, Text = line });
            lineIndex++;
        }
        return lyrics.Lines.Count == 0 ? null : lyrics;
    }

    /// <summary>二进制内容被编码回退链侥幸解出字符串时的最后一道闸。</summary>
    public static bool LooksLikeBinaryText(string content)
    {
        if (content.Length == 0) return false;
        int junk = content.Count(ch => char.IsControl(ch) && ch != '\t' && ch != '\n' && ch != '\r');
        return junk * 4 > content.Length;
    }

    /// <summary>非歌词内容防御：错误页 / JSON 响应不是歌词。</summary>
    public static bool LooksLikeMarkup(string content)
    {
        string trimmed = content.Trim();
        return (trimmed.StartsWith('<') && trimmed.Contains('>')) ||
               (trimmed.StartsWith('{') && trimmed.EndsWith('}')) ||
               trimmed.StartsWith("<!DOCTYPE", StringComparison.OrdinalIgnoreCase) ||
               trimmed.Contains("<html", StringComparison.OrdinalIgnoreCase) ||
               trimmed.Contains("<body", StringComparison.OrdinalIgnoreCase);
    }
}
