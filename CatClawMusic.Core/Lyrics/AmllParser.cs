using System.Text.Json;

namespace CatClawMusic.Core.Lyrics;

/// <summary>
/// AMLL（Anni Music Lyrics Library）JSON 逐字歌词，行为对齐 Android <c>AmllParser.kt</c>：
/// 行 <c>startTime</c> 是绝对毫秒；字词 <c>words[].startTime</c> 是相对行首的偏移，必须加行起始；
/// 文本键优先 <c>content</c> 再 <c>lyric</c>；空文本行照样产出；任何一行时间解析失败则整份作废。
/// </summary>
public static class AmllParser
{
    private const long DefaultWordMs = 200;

    public static Lyrics? Parse(string? content)
    {
        if (string.IsNullOrWhiteSpace(content)) return null;
        try
        {
            using var document = JsonDocument.Parse(content);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;

            JsonElement payload;
            if (!root.TryGetProperty("lyrics", out payload) && !root.TryGetProperty("data", out payload))
                return null;
            if (payload.ValueKind != JsonValueKind.Object) return null;
            if (!payload.TryGetProperty("lines", out var lineArray) || lineArray.ValueKind != JsonValueKind.Array)
                return null;

            var lines = new List<LyricLine>();
            foreach (var element in lineArray.EnumerateArray())
            {
                if (element.ValueKind != JsonValueKind.Object) return null;
                long? start = AsLong(element, "startTime");
                if (start is null) return null;

                string text = StringValue(element, "content") ?? StringValue(element, "lyric") ?? "";
                string? role = StringValue(element, "role");
                string? singer = StringValue(element, "singer");
                var inferred = LyricMerging.InferRoleAlignment(role);

                lines.Add(new LyricLine
                {
                    StartMs = start.Value,
                    Text = text,
                    WordTimestamps = ParseWords(element, start.Value),
                    Alignment = inferred.Alignment,
                    IsBackingVocal = inferred.IsBackingVocal,
                    Role = singer ?? role,
                    SingerName = singer ?? role,
                });
            }

            if (lines.Count == 0) return null;
            var lyrics = new Lyrics { Lines = lines };
            LyricMerging.Finalize(lyrics);
            return lyrics;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>内容嗅探：AMLL 是 JSON；API 错误载荷（含 code/message）也路由到这里并被丢弃。</summary>
    public static bool LooksLike(string? content)
    {
        if (content is null) return false;
        string trimmed = content.TrimStart();
        if (!trimmed.StartsWith('{')) return false;
        return trimmed.Contains("\"lyrics\"", StringComparison.Ordinal) ||
               trimmed.Contains("\"lines\"", StringComparison.Ordinal) ||
               trimmed.Contains("\"role\"", StringComparison.Ordinal) ||
               trimmed.Contains("\"code\"", StringComparison.Ordinal) ||
               trimmed.Contains("\"message\"", StringComparison.Ordinal) ||
               trimmed.Contains("\"data\"", StringComparison.Ordinal);
    }

    private static List<WordTimestamp>? ParseWords(JsonElement line, long lineStartMs)
    {
        if (!line.TryGetProperty("words", out var array) || array.ValueKind != JsonValueKind.Array) return null;
        var words = new List<WordTimestamp>();
        foreach (var element in array.EnumerateArray())
        {
            if (element.ValueKind != JsonValueKind.Object) continue;
            string? word = StringValue(element, "word");
            long? relStart = AsLong(element, "startTime");
            if (word is null || relStart is null) continue;

            long startMs = lineStartMs + relStart.Value;
            long? endMs = AsLong(element, "endTime");
            long durationMs;
            if (endMs is not null)
            {
                durationMs = endMs.Value - relStart.Value;
            }
            else
            {
                durationMs = AsLong(element, "duration") ?? DefaultWordMs;
            }
            if (durationMs <= 0) durationMs = DefaultWordMs;
            words.Add(new WordTimestamp(word, startMs, durationMs));
        }
        return words.Count > 0 ? words : null;
    }

    private static long? AsLong(JsonElement element, string property)
    {
        if (!element.TryGetProperty(property, out var value)) return null;
        return value.ValueKind switch
        {
            JsonValueKind.Number when value.TryGetInt64(out long number) => number,
            JsonValueKind.Number => (long)value.GetDouble(),
            JsonValueKind.String => long.TryParse(value.GetString()?.Trim(), out long parsed) ? parsed : null,
            _ => null,
        };
    }

    private static string? StringValue(JsonElement element, string property)
    {
        if (!element.TryGetProperty(property, out var value)) return null;
        return value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    }
}
