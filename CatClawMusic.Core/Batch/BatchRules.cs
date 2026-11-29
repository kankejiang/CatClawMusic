using CatClawMusic.Core.Abstractions;

namespace CatClawMusic.Core.Batch;

/// <summary>重命名/改标签模板占位符展开，对齐 Android <c>BatchProcessors.expandPlaceholders</c>。</summary>
public static class BatchPlaceholders
{
    public const string UnknownArtist = "未知艺人";
    public const string UnknownAlbum = "未知专辑";

    public static string Expand(string pattern, BatchItemRequest item)
    {
        string result = pattern
            .Replace("{artist}", string.IsNullOrWhiteSpace(item.Artist) ? UnknownArtist : item.Artist)
            .Replace("{title}", item.Title)
            .Replace("{album}", string.IsNullOrWhiteSpace(item.Album) ? UnknownAlbum : item.Album)
            .Replace("{track}", item.TrackNumber.ToString("00"))
            .Replace("{year}", item.Year > 0 ? item.Year.ToString() : "");
        return result;
    }

    /// <summary>Windows 文件名非法字符替换（Linux 侧只换 '\'，这里按 Windows 规则全换）。</summary>
    public static string SanitizeFileName(string value)
    {
        char[] invalid = { '\\', '/', ':', '*', '?', '"', '<', '>', '|' };
        foreach (char c in invalid)
            value = value.Replace(c, '_');
        return value.Trim();
    }
}

/// <summary>
/// 批量改标签的字段编辑规则，逐项对齐 Android <c>BatchProcessors.EditTagsProcessor.applyEdits</c>。
/// 纯函数，便于单测；真正的文件写入由 Data 层的 <see cref="ITagEditor"/> 完成。
/// </summary>
public static class BatchTagEdits
{
    public const string Title = "TITLE";
    public const string Artist = "ARTIST";
    public const string Album = "ALBUM";
    public const string AlbumArtist = "ALBUMARTIST";
    public const string Genre = "GENRE";
    public const string Date = "DATE";
    public const string TrackNumber = "TRACKNUMBER";
    public const string DiscNumber = "DISCNUMBER";
    public const string Composer = "COMPOSER";
    public const string Lyricist = "LYRICIST";
    public const string Comment = "COMMENT";

    public static IReadOnlyList<string> Fields { get; } = new[]
    {
        Title, Artist, Album, AlbumArtist, Genre, Date,
        TrackNumber, DiscNumber, Composer, Lyricist, Comment,
    };

    /// <summary>把用户输入的字段名归一成大写 key；未知字段返回 null（忽略，与 Android 一致）。</summary>
    public static string? CanonicalField(string? key)
    {
        if (string.IsNullOrWhiteSpace(key)) return null;
        string k = key.Trim().ToUpperInvariant();
        return k switch
        {
            "TITLE" => Title,
            "ARTIST" => Artist,
            "ALBUM" => Album,
            "ALBUMARTIST" => AlbumArtist,
            "GENRE" => Genre,
            "DATE" => Date,
            "TRACKNUMBER" or "TRACK" => TrackNumber,
            "DISCNUMBER" or "DISC" => DiscNumber,
            "COMPOSER" => Composer,
            "LYRICIST" => Lyricist,
            "COMMENT" => Comment,
            _ => null,
        };
    }

    /// <summary>按「设置字段 + 清空字段」得到目标标签；值里的占位符按当前歌曲展开。</summary>
    public static EditableTags Apply(EditableTags current, BatchOptions options, BatchItemRequest item)
    {
        EditableTags result = current;
        foreach (KeyValuePair<string, string> pair in options.SetFields)
        {
            string? field = CanonicalField(pair.Key);
            if (field is null) continue;
            result = With(result, field, BatchPlaceholders.Expand(pair.Value ?? "", item));
        }
        foreach (string rawKey in options.ClearFields)
        {
            string? field = CanonicalField(rawKey);
            if (field is null) continue;
            result = With(result, field, "");
        }
        return result;
    }

    /// <summary>返回两个标签集合之间发生变化的字段 key（大写）。</summary>
    public static IReadOnlyList<string> ChangedFields(EditableTags original, EditableTags edited)
    {
        var changed = new List<string>();
        foreach (string field in Fields)
        {
            if (ValueOf(original, field) != ValueOf(edited, field)) changed.Add(field);
        }
        return changed;
    }

    public static string ValueOf(EditableTags tags, string field) => field switch
    {
        Title => tags.Title,
        Artist => tags.Artist,
        Album => tags.Album,
        AlbumArtist => tags.AlbumArtist,
        Genre => tags.Genre,
        Date => tags.Date,
        TrackNumber => tags.TrackNumber,
        DiscNumber => tags.DiscNumber,
        Composer => tags.Composer,
        Lyricist => tags.Lyricist,
        Comment => tags.Comment,
        _ => "",
    };

    private static EditableTags With(EditableTags tags, string field, string value) => field switch
    {
        Title => tags with { Title = value },
        Artist => tags with { Artist = value },
        Album => tags with { Album = value },
        AlbumArtist => tags with { AlbumArtist = value },
        Genre => tags with { Genre = value },
        Date => tags with { Date = value },
        TrackNumber => tags with { TrackNumber = value },
        DiscNumber => tags with { DiscNumber = value },
        Composer => tags with { Composer = value },
        Lyricist => tags with { Lyricist = value },
        Comment => tags with { Comment = value },
        _ => tags,
    };
}

/// <summary>
/// 一个候选封面。插件源与网易云回落统一成这个形状，批量匹配只认它。
/// </summary>
public sealed record CoverCandidate(
    string SourceId,
    string SourceName,
    string Url,
    string Title = "",
    string Artist = "",
    string Album = "",
    double Score = 0.0);

/// <summary>
/// 封面候选的纯规则：URL 去重、按分数排序、图片头识别、落盘扩展名。
/// 对齐 Android <c>CoverSearchService</c> 的「同 URL 去重 + 按 score 降序」，
/// 但多做一步「先排序再去重」——同一个 URL 被多个源返回时保留分数更高的那条。
/// </summary>
public static class CoverCandidateRules
{
    /// <summary>批量封面一次最多取几条候选（Android 搜索侧不限，这里给下载次数设上界）。</summary>
    public const int MaxCandidates = 10;

    /// <summary>去空 URL → 按分数降序 → 同 URL 去重（保留最高分）→ 取前 <paramref name="max"/> 条。</summary>
    public static IReadOnlyList<CoverCandidate> Rank(
        IEnumerable<CoverCandidate>? candidates,
        int max = MaxCandidates)
    {
        if (candidates is null) return Array.Empty<CoverCandidate>();
        int take = Math.Clamp(max, 1, 100);
        return candidates
            .Where(candidate => candidate is not null && !string.IsNullOrWhiteSpace(candidate.Url))
            .OrderByDescending(candidate => candidate.Score)
            .ThenBy(candidate => candidate.SourceId, StringComparer.Ordinal)
            .DistinctBy(candidate => candidate.Url.Trim(), StringComparer.Ordinal)
            .Take(take)
            .ToList();
    }

    /// <summary>
    /// 按图片头识别 MIME；识别不出返回 null（调用方据此判「下载内容不是图片」，
    /// 不再按 jpeg 硬塞 —— 把 HTML 错误页写进标签比失败更糟）。
    /// </summary>
    public static string? ImageMime(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF)
            return "image/jpeg";
        if (bytes.Length >= 8 && bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47)
            return "image/png";
        if (bytes.Length >= 6 && bytes[0] == (byte)'G' && bytes[1] == (byte)'I' && bytes[2] == (byte)'F')
            return "image/gif";
        if (bytes.Length >= 12 &&
            bytes[0] == (byte)'R' && bytes[1] == (byte)'I' && bytes[2] == (byte)'F' && bytes[3] == (byte)'F' &&
            bytes[8] == (byte)'W' && bytes[9] == (byte)'E' && bytes[10] == (byte)'B' && bytes[11] == (byte)'P')
            return "image/webp";
        return null;
    }

    /// <summary>MIME → 落盘扩展名（不带点）；未知按 jpg。</summary>
    public static string ExtensionForMime(string? mime) => mime switch
    {
        "image/png" => "png",
        "image/gif" => "gif",
        "image/webp" => "webp",
        _ => "jpg",
    };
}

/// <summary>
/// 「匹配元数据」的字段合并规则，逐条对齐 Android <c>BatchProcessors.MatchMetadataProcessor</c>：
/// <list type="number">
/// <item>候选为空 → 保持原值；</item>
/// <item><c>onlyFillMissing</c> 且原值非空 → 保持原值；</item>
/// <item>否则用候选值。</item>
/// </list>
/// 只合并 title/artist/album 三个字段，其余字段原样保留（不在本操作职责内）。
/// </summary>
public static class BatchMetadataMerge
{
    /// <summary>无变化时的统一文案（Android 原话）。</summary>
    public const string CompleteMessage = "元数据已完整";

    public static string MergeValue(string? current, string? candidate, bool onlyFillMissing)
    {
        string currentValue = current ?? "";
        string candidateValue = candidate ?? "";
        if (string.IsNullOrWhiteSpace(candidateValue)) return currentValue;
        if (onlyFillMissing && !string.IsNullOrWhiteSpace(currentValue)) return currentValue;
        return candidateValue.Trim();
    }

    /// <summary>只合并 title/artist/album；返回新对象，调用方字段（genre/date/...）保持原值。</summary>
    public static EditableTags Merge(EditableTags current, EditableTags candidate, bool onlyFillMissing)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(candidate);
        return current with
        {
            Title = MergeValue(current.Title, candidate.Title, onlyFillMissing),
            Artist = MergeValue(current.Artist, candidate.Artist, onlyFillMissing),
            Album = MergeValue(current.Album, candidate.Album, onlyFillMissing),
        };
    }

    /// <summary>只报 title/artist/album 的变化（Android 回写字段同这三项）。</summary>
    public static IReadOnlyList<string> ChangedFields(EditableTags current, EditableTags merged)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(merged);
        var changed = new List<string>(3);
        if (!string.Equals(current.Title, merged.Title, StringComparison.Ordinal)) changed.Add(BatchTagEdits.Title);
        if (!string.Equals(current.Artist, merged.Artist, StringComparison.Ordinal)) changed.Add(BatchTagEdits.Artist);
        if (!string.Equals(current.Album, merged.Album, StringComparison.Ordinal)) changed.Add(BatchTagEdits.Album);
        return changed;
    }
}
