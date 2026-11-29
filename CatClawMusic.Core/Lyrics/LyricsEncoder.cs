using System.Globalization;
using System.Text;

namespace CatClawMusic.Core.Lyrics;

/// <summary>
/// 把 <see cref="Lyrics"/> 编码成可写入标签的文本。
/// 逐行对齐 Android <c>lyrico/lyrics/LyricoLyricsEncoder.kt</c>：
/// 四种格式的时间精度统一到毫秒，输出时按 LRC 习惯保留两位小数（10ms 粒度），
/// 与 <see cref="LrcParser"/> 的解析粒度一致——写完再读回来能对上。
/// </summary>
public static class LyricsEncoder
{
    /// <summary>无逐字时间戳时的行时长估算：每字 120ms，夹在 1s..8s。</summary>
    private const long CharsPerMsEstimate = 120;

    public static string Encode(Lyrics lyrics, LyricsExportFormat format) => format switch
    {
        LyricsExportFormat.Plain => Plain(lyrics),
        LyricsExportFormat.Enhanced => Enhanced(lyrics),
        LyricsExportFormat.Verbatim => Verbatim(lyrics),
        LyricsExportFormat.Ttml => Ttml(lyrics),
        _ => Plain(lyrics),
    };

    // ───────────────────────────── 普通 LRC ─────────────────────────────

    private static string Plain(Lyrics lyrics)
    {
        var sb = new StringBuilder();
        AppendLrcTags(sb, lyrics);
        foreach (LyricLine line in lyrics.Lines)
        {
            sb.Append(LineTag(line.StartMs)).Append(line.Text).Append('\n');
            // 译文/罗马音按 Lyrico 习惯作为同时间戳的独立行
            string? translation = TranslationOf(lyrics, line);
            if (!string.IsNullOrWhiteSpace(translation))
                sb.Append(LineTag(line.StartMs)).Append(translation).Append('\n');
            string? roma = RomaOf(lyrics, line);
            if (!string.IsNullOrWhiteSpace(roma))
                sb.Append(LineTag(line.StartMs)).Append(roma).Append('\n');
        }
        return sb.ToString().TrimEnd('\n');
    }

    // ─────────────────────────── 增强 LRC（逐字） ───────────────────────────

    private static string Enhanced(Lyrics lyrics)
    {
        var sb = new StringBuilder();
        AppendLrcTags(sb, lyrics);
        foreach (LyricLine line in lyrics.Lines)
        {
            if (line.WordTimestamps is not { Count: > 0 } words)
            {
                sb.Append(LineTag(line.StartMs)).Append(line.Text).Append('\n');
                continue;
            }
            sb.Append(LineTag(line.StartMs));
            foreach (WordTimestamp word in words)
                sb.Append(WordTag(word.StartMs)).Append(word.Word);
            sb.Append('\n');
        }
        return sb.ToString().TrimEnd('\n');
    }

    // ───────────────────────── Verbatim（每词方括号） ─────────────────────────

    private static string Verbatim(Lyrics lyrics)
    {
        var sb = new StringBuilder();
        AppendLrcTags(sb, lyrics);
        foreach (LyricLine line in lyrics.Lines)
        {
            if (line.WordTimestamps is not { Count: > 0 } words)
            {
                sb.Append(LineTag(line.StartMs)).Append(line.Text).Append('\n');
                continue;
            }
            foreach (WordTimestamp word in words)
                sb.Append(LineTag(word.StartMs)).Append(word.Word);
            sb.Append('\n');
        }
        return sb.ToString().TrimEnd('\n');
    }

    // ─────────────────────────────── TTML ────────────────────────────────

    private static string Ttml(Lyrics lyrics)
    {
        var sb = new StringBuilder();
        sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n");
        sb.Append("<tt xmlns=\"http://www.w3.org/ns/ttml\" ");
        sb.Append("xmlns:tts=\"http://www.w3.org/ns/ttml#styling\" ");
        sb.Append("xmlns:ttm=\"http://www.w3.org/ns/ttml#metadata\" ");
        sb.Append("xmlns:itunes=\"http://music.apple.com/lyric-ttml-internal\">\n");
        sb.Append("  <head>\n");
        string? title = lyrics.Metadata.Title;
        if (!string.IsNullOrWhiteSpace(title))
            sb.Append("    <metadata><ttm:title>").Append(Escape(title)).Append("</ttm:title></metadata>\n");
        sb.Append("  </head>\n");
        sb.Append("  <body>\n    <div>\n");
        for (int index = 0; index < lyrics.Lines.Count; index++)
        {
            LyricLine line = lyrics.Lines[index];
            long end = index + 1 < lyrics.Lines.Count
                ? lyrics.Lines[index + 1].StartMs
                : line.StartMs + EstimateDuration(line);
            if (end <= line.StartMs) end = line.StartMs + 1000;
            sb.Append("      <p begin=\"").Append(TtmlTime(line.StartMs))
                .Append("\" end=\"").Append(TtmlTime(end)).Append("\">");
            if (line.WordTimestamps is not { Count: > 0 } words)
            {
                sb.Append(Escape(line.Text));
            }
            else
            {
                foreach (WordTimestamp word in words)
                {
                    long wordEnd = Math.Max(word.StartMs + word.DurationMs, word.StartMs + 1);
                    sb.Append("<span begin=\"").Append(TtmlTime(word.StartMs))
                        .Append("\" end=\"").Append(TtmlTime(wordEnd)).Append("\">")
                        .Append(Escape(word.Word)).Append("</span>");
                }
            }
            sb.Append("</p>\n");
        }
        sb.Append("    </div>\n  </body>\n</tt>\n");
        return sb.ToString();
    }

    private static long EstimateDuration(LyricLine line)
    {
        if (line.WordTimestamps is { Count: > 0 } words)
        {
            WordTimestamp last = words[^1];
            return Math.Max(last.StartMs + last.DurationMs - line.StartMs, 1000);
        }
        long estimate = line.Text.Length * CharsPerMsEstimate;
        return Math.Clamp(estimate, 1000, 8000);
    }

    // ─────────────────────────────── 工具 ─────────────────────────────────

    private static string? TranslationOf(Lyrics lyrics, LyricLine line)
        => !string.IsNullOrWhiteSpace(line.Translation)
            ? line.Translation
            : FindAt(lyrics.TranslationLines, line.StartMs)?.Text;

    private static string? RomaOf(Lyrics lyrics, LyricLine line)
        => !string.IsNullOrWhiteSpace(line.Roma)
            ? line.Roma
            : FindAt(lyrics.RomaLines, line.StartMs)?.Text;

    private static LyricLine? FindAt(IReadOnlyList<LyricLine>? lines, long startMs)
    {
        if (lines is null || lines.Count == 0) return null;
        LyricLine? best = null;
        long bestDelta = long.MaxValue;
        foreach (LyricLine candidate in lines)
        {
            long delta = Math.Abs(candidate.StartMs - startMs);
            if (delta <= 300 && delta < bestDelta)
            {
                best = candidate;
                bestDelta = delta;
            }
        }
        return best;
    }

    private static void AppendLrcTags(StringBuilder sb, Lyrics lyrics)
    {
        LyricsMetadata meta = lyrics.Metadata;
        if (!string.IsNullOrWhiteSpace(meta.Title)) sb.Append("[ti:").Append(meta.Title).Append("]\n");
        if (!string.IsNullOrWhiteSpace(meta.Artist)) sb.Append("[ar:").Append(meta.Artist).Append("]\n");
        if (!string.IsNullOrWhiteSpace(meta.Album)) sb.Append("[al:").Append(meta.Album).Append("]\n");
        if (!string.IsNullOrWhiteSpace(meta.Author)) sb.Append("[by:").Append(meta.Author).Append("]\n");
    }

    /// <summary><c>[mm:ss.xx]</c></summary>
    private static string LineTag(long ms) => $"[{TimePart(ms)}]";

    /// <summary><c>&lt;mm:ss.xx&gt;</c></summary>
    private static string WordTag(long ms) => $"<{TimePart(ms)}>";

    private static string TimePart(long ms)
    {
        long safe = Math.Max(0, ms);
        long minutes = safe / 60_000;
        long seconds = safe % 60_000 / 1000;
        long centis = safe % 1000 / 10;
        return string.Format(CultureInfo.InvariantCulture, "{0:00}:{1:00}.{2:00}", minutes, seconds, centis);
    }

    /// <summary>TTML 时间：<c>mm:ss.mmm</c>。</summary>
    private static string TtmlTime(long ms)
    {
        long safe = Math.Max(0, ms);
        long minutes = safe / 60_000;
        long seconds = safe % 60_000 / 1000;
        long millis = safe % 1000;
        return string.Format(CultureInfo.InvariantCulture, "{0:00}:{1:00}.{2:000}", minutes, seconds, millis);
    }

    private static string Escape(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (char c in text)
        {
            switch (c)
            {
                case '&': sb.Append("&amp;"); break;
                case '<': sb.Append("&lt;"); break;
                case '>': sb.Append("&gt;"); break;
                case '"': sb.Append("&quot;"); break;
                case '\'': sb.Append("&apos;"); break;
                default: sb.Append(c); break;
            }
        }
        return sb.ToString();
    }
}
