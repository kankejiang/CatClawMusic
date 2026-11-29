using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace CatClawMusic.Core.Lyrics;

/// <summary>
/// 酷狗 KRC / QQ 音乐 QRC 二进制歌词，行为对齐 Android <c>KrcParser.kt</c>。
/// 两处刻意照抄的不一致：KRC 分支不排序/不对唱合并/不合并译文；
/// QRC 分支的字词 p 直接当绝对时间，不像 KRC 那样加行起始。
/// </summary>
public static class KrcParser
{
    private static readonly byte[] KrcKey =
    {
        0x40, 0x47, 0x61, 0x77, 0x5e, 0x32, 0x74, 0x47, 0x51, 0x36, 0x31, 0x2d,
        0xce, 0xd2, 0x6e, 0x69,
    };

    private static readonly byte[] QrcKey =
    {
        0x3b, 0x44, 0x51, 0x62, 0x3e, 0x58, 0x31, 0x52, 0x34, 0x55, 0x3f, 0x73, 0x42, 0x67, 0x35, 0x6d,
        0x30, 0x6d, 0x36, 0x70, 0x3e, 0x59, 0x31, 0x4c, 0x33, 0x4e, 0x31, 0x52, 0x35, 0x6e, 0x30, 0x6a,
        0x30, 0x71, 0x36, 0x73, 0x3f, 0x5b, 0x31, 0x45, 0x3c, 0x6c, 0x33, 0x55, 0x33, 0x64, 0x30, 0x70,
        0x31, 0x71, 0x36, 0x73, 0x3f, 0x5b, 0x31, 0x45, 0x3c, 0x6c, 0x33, 0x55, 0x33, 0x64, 0x30, 0x70,
    };

    private static readonly Regex LineBlock = new(@"\[(\d+),(\d+)]", RegexOptions.Compiled);
    private static readonly Regex Word = new(@"<(\d+),(\d+)(?:,\d+)?>([^<]*)", RegexOptions.Compiled);
    private static readonly Regex Language = new(@"\[language:([\w=+/\\]+)]", RegexOptions.Compiled);

    public static bool LooksLikeKrc(byte[]? data) =>
        data is { Length: >= 8 } && Encoding.Latin1.GetString(data, 0, 4) == "krc1";

    public static bool LooksLikeQrc(byte[]? data) =>
        data is { Length: >= 8 } && Encoding.Latin1.GetString(data, 0, 4) == "QRC1";

    /// <summary>解析酷狗 KRC（需要完整文件字节，含 krc1 魔数）。</summary>
    public static Lyrics? Parse(byte[]? data)
    {
        if (data is null || data.Length < 8) return null;
        if (Encoding.Latin1.GetString(data, 0, 4) != "krc1") return null;
        string? text = DecryptAndInflate(data, 4, KrcKey, 16);
        return text is null ? null : ParseKrcText(text);
    }

    public static Lyrics? ParseKrcText(string? text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        var language = ParseLanguageStream(text);
        var lines = new List<LyricLine>();
        int lineIndex = 0;

        foreach (string rawLine in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            string line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith("[id:", StringComparison.Ordinal) ||
                line.StartsWith("[language:", StringComparison.Ordinal))
            {
                continue;
            }

            var blocks = LineBlock.Matches(line);
            if (blocks.Count == 0) continue;

            for (int i = 0; i < blocks.Count; i++)
            {
                var block = blocks[i];
                long? lineStartMs = TryLong(block.Groups[1].Value);
                if (lineStartMs is null) continue;

                int blockStart = block.Index + block.Length;
                int blockEnd = i + 1 < blocks.Count ? blocks[i + 1].Index : line.Length;
                if (blockEnd < blockStart) blockEnd = blockStart;
                string blockText = line[blockStart..blockEnd];

                var words = new List<WordTimestamp>();
                foreach (Match match in Word.Matches(blockText))
                {
                    long? relative = TryLong(match.Groups[1].Value);
                    long duration = TryLong(match.Groups[2].Value) ?? 0;
                    string word = match.Groups[3].Value;
                    if (relative is null || word.Trim().Length == 0) continue;
                    words.Add(new WordTimestamp(word, lineStartMs.Value + relative.Value, duration));
                }

                string textContent;
                IReadOnlyList<WordTimestamp>? timestamps;
                if (words.Count > 0)
                {
                    textContent = string.Concat(words.Select(w => w.Word));
                    timestamps = words;
                }
                else
                {
                    textContent = blockText.Trim();
                    if (textContent.Length == 0) continue;
                    timestamps = null;
                }

                lines.Add(new LyricLine
                {
                    StartMs = lineStartMs.Value,
                    Text = textContent,
                    WordTimestamps = timestamps,
                    Translation = At(language?.Translations, lineIndex),
                    Roma = At(language?.Roma, lineIndex),
                });
                lineIndex++;
            }
        }

        if (lines.Count == 0) return null;
        return new Lyrics { Lines = lines };
    }

    /// <summary>解析 QQ 音乐 QRC（64 字节 XOR + zlib + XML）。</summary>
    public static Lyrics? ParseQrc(byte[]? data)
    {
        if (data is null || data.Length < 8) return null;
        if (Encoding.Latin1.GetString(data, 0, 4) != "QRC1") return null;
        string? xml = DecryptAndInflate(data, 4, QrcKey, 64);
        if (xml is null) return null;

        var document = XmlSupport.Parse(xml);
        if (document is null) return null;

        var lines = new List<LyricLine>();
        foreach (var node in document.Descendants().Where(e => e.Name.LocalName == "line"))
        {
            long? startMs = TryLong(Attribute(node, "t"));
            if (startMs is null) continue;

            var words = new List<WordTimestamp>();
            foreach (var span in node.Descendants().Where(e => e.Name.LocalName == "s"))
            {
                string word = Attribute(span, "w") ?? "";
                if (word.Trim().Length == 0) continue;
                // QRC 的 p 直接当绝对时间用（与 KRC 分支不同，照抄）。
                long p = TryLong(Attribute(span, "p")) ?? 0;
                long duration = TryLong(Attribute(span, "t")) ?? 0;
                words.Add(new WordTimestamp(word, p, duration));
            }

            string text = words.Count > 0 ? string.Concat(words.Select(w => w.Word)) : node.Value.Trim();
            if (text.Length == 0) continue;
            lines.Add(new LyricLine
            {
                StartMs = startMs.Value,
                Text = text,
                WordTimestamps = words.Count > 0 ? words : null,
            });
        }

        if (lines.Count == 0) return null;
        return new Lyrics { Lines = lines };
    }

    private sealed record LanguageStreams(List<string?> Roma, List<string?> Translations);

    /// <summary>[language:base64] → JSON.content[]；type==0 罗马音、type==1 译文。</summary>
    private static LanguageStreams? ParseLanguageStream(string text)
    {
        var match = Language.Match(text);
        if (!match.Success) return null;

        try
        {
            byte[] jsonBytes = Convert.FromBase64String(match.Groups[1].Value);
            using var document = JsonDocument.Parse(jsonBytes);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("content", out var items) ||
                items.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            var roma = new List<string?>();
            var translations = new List<string?>();
            foreach (var item in items.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                long? type = null;
                if (item.TryGetProperty("type", out var typeElement))
                {
                    type = typeElement.ValueKind switch
                    {
                        JsonValueKind.Number when typeElement.TryGetInt64(out long n) => n,
                        JsonValueKind.String => TryLong(typeElement.GetString()),
                        _ => null,
                    };
                }

                string content = "";
                if (item.TryGetProperty("lyricContent", out var contentArray) &&
                    contentArray.ValueKind == JsonValueKind.Array)
                {
                    var builder = new StringBuilder();
                    foreach (var part in contentArray.EnumerateArray())
                    {
                        if (part.ValueKind == JsonValueKind.String)
                        {
                            builder.Append(part.GetString());
                        }
                        else if (part.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var nested in part.EnumerateArray())
                            {
                                if (nested.ValueKind == JsonValueKind.String) builder.Append(nested.GetString());
                            }
                        }
                    }
                    content = builder.ToString();
                }

                if (type == 0) roma.Add(content);
                else if (type == 1) translations.Add(content);
            }

            return new LanguageStreams(roma, translations);
        }
        catch
        {
            return null;
        }
    }

    private static string? DecryptAndInflate(byte[] data, int offset, byte[] key, int keySize)
    {
        try
        {
            var decrypted = new byte[data.Length - offset];
            for (int i = 0; i < decrypted.Length; i++)
                decrypted[i] = (byte)(data[offset + i] ^ key[i % keySize]);

            using var input = new MemoryStream(decrypted);
            using var zlib = new ZLibStream(input, CompressionMode.Decompress);
            using var reader = new StreamReader(zlib, Encoding.UTF8);
            return reader.ReadToEnd();
        }
        catch
        {
            return null;
        }
    }

    private static string? Attribute(XElement element, string localName)
    {
        var attribute = element.Attributes().FirstOrDefault(a => a.Name.LocalName == localName);
        string? value = attribute?.Value.Trim();
        return string.IsNullOrEmpty(value) ? null : value;
    }

    private static long? TryLong(string? value) =>
        long.TryParse(value?.Trim(), out long result) ? result : null;

    private static string? At(List<string?>? list, int index) =>
        list is not null && index >= 0 && index < list.Count ? list[index] : null;
}
