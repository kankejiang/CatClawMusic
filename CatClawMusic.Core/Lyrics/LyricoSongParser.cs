using System.Globalization;
using System.Text.Json;
using CatClawMusic.Core.Abstractions;

namespace CatClawMusic.Core.Lyrics;

/// <summary>
/// 插件 <c>searchSongs</c> 返回的一条歌曲记录，字段对齐 Android <c>LyricoSongHit</c>。
/// <see cref="RawJson"/> 保留原文：后续 <c>getLyrics</c> 要的就是这条记录（含插件塞在
/// <c>internal</c> 里的真实 id），挑字段重建会丢信息。
/// </summary>
public sealed record LyricoSongHit(
    string Id,
    string Title,
    string Artist,
    string Album,
    long DurationMs,
    string PicUrl,
    string RawJson)
{
    /// <summary>是否是一条可用记录（id 与标题至少有一个）。</summary>
    public bool HasIdentity => Id.Length > 0 || Title.Length > 0;
}

/// <summary>
/// 解析插件 <c>searchSongs</c> 返回值（JSON 数组），逐行对齐 Android <c>LyricoSongParser.kt</c>。
/// 插件宿主本轮未移植，但这层是纯 JSON 规则，先落到 Core 便于单测与后续接线。
/// </summary>
public static class LyricoSongParser
{
    /// <summary>插件把时长写成秒或毫秒两种：小于这个值视为秒（对齐 Android）。</summary>
    public const double SecondsThreshold = 10_000d;

    /// <summary>解析失败（非数组/非法 JSON）返回空列表，不抛异常。</summary>
    public static IReadOnlyList<LyricoSongHit> Parse(string? valueJson)
    {
        if (string.IsNullOrWhiteSpace(valueJson)) return Array.Empty<LyricoSongHit>();

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(valueJson);
        }
        catch (JsonException)
        {
            return Array.Empty<LyricoSongHit>();
        }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Array)
                return Array.Empty<LyricoSongHit>();

            var hits = new List<LyricoSongHit>();
            foreach (JsonElement element in document.RootElement.EnumerateArray())
            {
                if (element.ValueKind != JsonValueKind.Object) continue;

                string id = PrimitiveText(element, "id") ?? "";
                string title = PrimitiveText(element, "title") ?? "";
                if (id.Length == 0 && title.Length == 0) continue;

                hits.Add(new LyricoSongHit(
                    Id: id,
                    Title: title,
                    Artist: PrimitiveText(element, "artist") ?? "",
                    Album: PrimitiveText(element, "album") ?? "",
                    DurationMs: ParseDuration(PrimitiveText(element, "duration")),
                    PicUrl: PrimitiveText(element, "picUrl") ?? "",
                    RawJson: element.GetRawText()));
            }
            return hits;
        }
    }

    /// <summary>插件时长统一到毫秒：&lt;10000 视为秒。</summary>
    public static long ParseDuration(string? raw)
    {
        double? value = LyricsSearchRules.ParseInvariantDouble(raw);
        if (value is null || value <= 0) return 0L;
        // Kotlin Double.toLong() 是截断，不是四舍五入。
        return value.Value < SecondsThreshold
            ? (long)(value.Value * 1000d)
            : (long)value.Value;
    }

    /// <summary>取 JSON 基本类型文本：字符串取内容，数字/布尔取原文（对齐 Kotlin <c>JsonPrimitive.content</c>）。</summary>
    private static string? PrimitiveText(JsonElement element, string property)
    {
        if (!element.TryGetProperty(property, out JsonElement value)) return null;
        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString() ?? "",
            JsonValueKind.Number => value.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => null,
        };
    }
}

/// <summary>
/// 在插件返回的歌曲列表里挑出与目标最接近的一首，逐行对齐 Android <c>LyricoSongMatcher.kt</c>。
/// 只做「够用」的判断：歌名 0.55 / 艺人 0.30 / 时长 0.15，低于 <see cref="MinScore"/> 不选，
/// 免得把同名不同歌的歌词写进去。
/// </summary>
public static class LyricoSongMatcher
{
    /// <summary>最低可接受分数（Android <c>0.5</c>）。</summary>
    public const double MinScore = 0.5;

    /// <summary>时长差完全吻合的容差（毫秒）。</summary>
    public const long DurationToleranceMs = 2_000;

    /// <summary>时长差达到该值后时长得分为 0（毫秒）。</summary>
    public const long DurationDropMs = 15_000;

    public static LyricoSongHit? PickBest(
        LyricsSearchTarget target,
        IReadOnlyList<LyricoSongHit> hits)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(hits);

        LyricoSongHit? best = null;
        double bestScore = MinScore;
        foreach (LyricoSongHit hit in hits)
        {
            double score = Score(target, hit);
            // Kotlin maxByOrNull 取第一个最大值：这里用严格大于保证同分保留先出现的。
            if (score >= MinScore && score > bestScore)
            {
                bestScore = score;
                best = hit;
            }
        }
        return best;
    }

    public static double Score(LyricsSearchTarget target, LyricoSongHit hit)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(hit);

        string targetTitle = LyricsSearchRules.Normalize(target.Title);
        string hitTitle = LyricsSearchRules.Normalize(hit.Title);

        double titleScore;
        if (targetTitle.Length == 0 || hitTitle.Length == 0)
        {
            titleScore = 0.0;
        }
        else if (string.Equals(targetTitle, hitTitle, StringComparison.Ordinal))
        {
            titleScore = 1.0;
        }
        else if (hitTitle.Contains(targetTitle, StringComparison.Ordinal) ||
                 targetTitle.Contains(hitTitle, StringComparison.Ordinal))
        {
            titleScore = 0.8;
        }
        else
        {
            titleScore = 0.0;
        }

        double artistScore;
        if (target.Artist.Trim().Length == 0 || hit.Artist.Trim().Length == 0)
        {
            artistScore = 0.5;
        }
        else
        {
            string targetArtist = LyricsSearchRules.Normalize(target.Artist);
            string hitArtist = LyricsSearchRules.Normalize(hit.Artist);
            if (string.Equals(targetArtist, hitArtist, StringComparison.Ordinal))
            {
                artistScore = 1.0;
            }
            else if (hitArtist.Contains(targetArtist, StringComparison.Ordinal))
            {
                artistScore = 0.8;
            }
            else
            {
                artistScore = 0.0;
            }
        }

        double durationScore;
        if (target.DurationMs <= 0 || hit.DurationMs <= 0)
        {
            durationScore = 0.5;
        }
        else
        {
            long diff = Math.Abs(target.DurationMs - hit.DurationMs);
            durationScore = diff <= DurationToleranceMs
                ? 1.0
                : diff >= DurationDropMs
                    ? 0.0
                    : 1.0 - diff / (double)DurationDropMs;
        }

        return titleScore * 0.55 + artistScore * 0.30 + durationScore * 0.15;
    }

    /// <summary>与 Android 一致的归一化（复用搜索规则，避免两份正则漂移）。</summary>
    public static string Normalize(string? text) => LyricsSearchRules.Normalize(text);
}
