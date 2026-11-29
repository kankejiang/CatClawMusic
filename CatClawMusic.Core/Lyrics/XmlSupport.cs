using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace CatClawMusic.Core.Lyrics;

/// <summary>
/// 歌词 XML 的安全解析。歌词文件是不可信输入：
/// 禁 DTD/外部实体防 XXE，限制文档大小，并按 Unicode 码点清掉 XML 1.0 非法字符
/// （按 char 过滤会把 emoji 的代理对拆坏）。
/// </summary>
public static class XmlSupport
{
    public const int MaxParseBytes = 1_000_000;

    public static XDocument? Parse(string? xml)
    {
        if (string.IsNullOrWhiteSpace(xml)) return null;

        string sanitized = Sanitize(xml);
        if (sanitized.Length == 0) return null;

        // 声明里的 encoding 与真实字节无关：一律按 UTF-16 字符串喂给 XmlReader。
        sanitized = System.Text.RegularExpressions.Regex.Replace(
            sanitized, "encoding=\"[^\"]*\"", "encoding=\"UTF-8\"", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (Encoding.UTF8.GetByteCount(sanitized) > MaxParseBytes) return null;

        try
        {
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                IgnoreComments = false,
                IgnoreProcessingInstructions = false,
                MaxCharactersInDocument = MaxParseBytes,
            };
            using var reader = XmlReader.Create(new StringReader(sanitized), settings);
            return XDocument.Load(reader, LoadOptions.PreserveWhitespace);
        }
        catch
        {
            return null;
        }
    }

    public static string Sanitize(string text)
    {
        if (text.Length == 0) return text;
        var builder = new StringBuilder(text.Length);
        foreach (Rune rune in text.EnumerateRunes())
        {
            int cp = rune.Value;
            bool valid = cp is 0x9 or 0xA or 0xD ||
                         cp is >= 0x20 and <= 0xD7FF ||
                         cp is >= 0xE000 and <= 0xFFFD ||
                         cp is >= 0x10000 and <= 0x10FFFF;
            if (valid) builder.Append(rune.ToString());
        }
        return builder.ToString();
    }
}
