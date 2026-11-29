using System.Text;

namespace CatClawMusic.Core.Lyrics;

/// <summary>
/// 歌词文件解码与格式路由：JSON → AMLL，含 &lt;tt → TTML（解不动不回退纯文本），其余 LRC / 纯文本。
/// KRC/QRC 是二进制，由 <see cref="KrcParser"/> 在文件读取层直接处理。
/// 与 Android 的差异：GBK/GB2312 回退需要额外编码提供程序，这里暂未引入，按 UTF-8 宽松解码。
/// </summary>
public static class LyricsEncoding
{
    public const int MaxLyricsFileBytes = 2_000_000;
    public const int MaxParseBytes = 1_000_000;

    public static string? Decode(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length == 0) return null;
        if (bytes.Length > MaxLyricsFileBytes) return null;

        // ① BOM 优先
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return Encoding.UTF8.GetString(bytes[3..]);
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            return Encoding.Unicode.GetString(bytes[2..]);
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            return Encoding.BigEndianUnicode.GetString(bytes[2..]);

        // ② 严格 UTF-8
        try
        {
            return new UTF8Encoding(false, true).GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            // 继续往下试
        }

        // ③ 无 BOM 的 UTF-16 启发式：长度为偶数 + NUL 占比 > 1/8 + 解出来含尖括号
        if (bytes.Length % 2 == 0 && DenseNulls(bytes))
        {
            string asUtf16 = Encoding.Unicode.GetString(bytes);
            if (asUtf16.Contains('<') && asUtf16.Contains('>')) return asUtf16;
        }

        // ④ 宽松 UTF-8（M1 不做 GBK 回退）
        return Encoding.UTF8.GetString(bytes);
    }

    public static Lyrics? ParseContent(string? content)
    {
        if (string.IsNullOrWhiteSpace(content)) return null;
        string text = content;
        if (text.Contains('\0'))
        {
            text = ReinterpretAsUtf16(text) ?? "";
            if (text.Length == 0) return null;
        }

        var amll = AmllParser.Parse(text);
        if (amll is not null) return amll;
        if (TtmlParser.LooksLike(text))
        {
            // TTML 专用路径：解不动就是解不动，别把 XML 源码当歌词刷出去。
            return TtmlParser.Parse(text);
        }

        var lrc = LrcParser.Parse(text);
        if (lrc is not null) return lrc;
        if (PlainTextLyrics.LooksLikeMarkup(text)) return null;
        return PlainTextLyrics.Parse(text);
    }

    private static string? ReinterpretAsUtf16(string text)
    {
        try
        {
            byte[] bytes = Encoding.Latin1.GetBytes(text);
            if (bytes.Length < 2) return null;
            string result = Encoding.Unicode.GetString(bytes);
            return result.Contains('\0') ? null : result;
        }
        catch
        {
            return null;
        }
    }

    private static bool DenseNulls(ReadOnlySpan<byte> bytes)
    {
        int window = Math.Min(bytes.Length, 4096);
        int zeros = 0;
        for (int i = 0; i < window; i++) if (bytes[i] == 0) zeros++;
        return zeros * 8 > window;
    }
}
