using System.Globalization;
using System.Text.RegularExpressions;
using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Models;

namespace CatClawMusic.Core.Lyrics;

/// <summary>
/// 歌词搜索的纯文本规则：目标构造、标题归一化、查询串清理、同步歌词判定。
///
/// 对齐来源：
/// - <c>Normalize</c> 逐行对齐 Android <c>LyricoSearch/LyricsRanking.kt</c> 与
///   <c>LyricoSongParser.kt</c>（两处实现相同，这里合并为一份）；
/// - <c>SplitArtistTitle</c> 对齐 Android <c>core/library/MediaScanRules.splitArtistAndTitle</c>；
/// - <c>CleanQueryTitle</c> 是 Windows 侧新增（Android 直接拿原始标题查询），只用于<b>搜索参数</b>，
///   排行打分仍用原始标题，因此不改变排序结果。
/// </summary>
public static class LyricsSearchRules
{
    /// <summary>
    /// 归一化：去掉空白、连字符、下划线与中英文括号/引号/标点，转小写。
    /// 逐字对齐 Android 的正则 <c>[\s\-_()（）\[\]【】「」,.，。!！?？'"“”‘’]</c>。
    /// </summary>
    private static readonly Regex NormalizePattern = new(
        @"[\s\-_()（）\[\]【】「」,.，。!！?？'""“”‘’]",
        RegexOptions.Compiled);

    /// <summary>「歌手 - 歌名」分隔符，顺序即优先级，对齐 Android <c>MediaScanRules</c>。</summary>
    private static readonly string[] ArtistSplitters = { " - ", " – ", " — ", "－", "—" };

    /// <summary>括号内命中这些标记才认为是「版本后缀」，可安全从查询串里去掉。</summary>
    private static readonly Regex VersionMarkers = new(
        @"live|remaster|version|edition|edit|mix|demo|acoustic|instrumental|karaoke|cover|feat|ost|soundtrack|from |伴奏|现场|翻唱|重制|重置|版|电影|电视剧|主题曲|片尾曲|插曲",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>行时间戳：普通 LRC 的 <c>[mm:ss</c> 或增强 LRC 的 <c>&lt;mm:ss</c>。</summary>
    private static readonly Regex SyncedPattern = new(@"[\[<]\d+:\d+", RegexOptions.Compiled);

    /// <summary>标题最长保留长度，超过就不再当「歌手 - 歌名」拆（对齐 Android 的 40）。</summary>
    public const int MaxArtistLength = 40;

    /// <summary>版本后缀最多连续剥几层，避免 " (Live) (Remastered)" 这类叠加。 </summary>
    public const int MaxVersionStrips = 3;

    /// <summary>归一化文本，用于标题/艺人/专辑比对。</summary>
    public static string Normalize(string? text) =>
        string.IsNullOrEmpty(text) ? "" : NormalizePattern.Replace(text.ToLowerInvariant(), "").Trim();

    /// <summary>
    /// 「歌手 - 歌名」拆分（仅在艺人标签缺失时使用）。
    /// 保守规则：分隔符两侧都非空、左侧不超过 40 字才认，避免拆坏正常标题。
    /// </summary>
    public static (string Artist, string Title)? SplitArtistTitle(string? title)
    {
        string text = (title ?? "").Trim();
        if (text.Length == 0) return null;

        foreach (string separator in ArtistSplitters)
        {
            int index = text.IndexOf(separator, StringComparison.Ordinal);
            if (index <= 0) continue;

            string artist = text[..index].Trim();
            string name = text[(index + separator.Length)..].Trim();
            if (artist.Length == 0 || name.Length == 0) continue;
            if (artist.Length > MaxArtistLength) continue;
            return (artist, name);
        }
        return null;
    }

    /// <summary>
    /// 由歌曲构造搜索目标；艺人缺失且标题形如「歌手 - 歌名」时拆一手（与扫描入库的兜底规则一致）。
    /// <paramref name="queryTitleOverride"/> 供搜索页用户手改歌名时覆盖。
    /// </summary>
    public static LyricsSearchTarget FromSong(Song song, string? queryTitleOverride = null)
    {
        ArgumentNullException.ThrowIfNull(song);

        string title = (queryTitleOverride ?? song.Title).Trim();
        string artist = song.Artist.Trim();
        if (artist.Length == 0 && SplitArtistTitle(title) is { } split)
        {
            artist = split.Artist;
            title = split.Title;
        }

        long durationMs = song.DurationSeconds > 0 ? song.DurationSeconds * 1000L : 0L;
        return new LyricsSearchTarget(title, artist, song.Album.Trim(), durationMs);
    }

    /// <summary>
    /// 从查询串里剥掉末尾的版本后缀括号，如 <c>七里香 (Live)</c> → <c>七里香</c>。
    /// 只剥「括号内容命中版本关键字」的组，且剥完不能为空；普通括号（如 <c>2003</c>）保持原样。
    /// </summary>
    public static string CleanQueryTitle(string? title)
    {
        string current = (title ?? "").Trim();
        if (current.Length == 0) return "";

        for (int pass = 0; pass < MaxVersionStrips; pass++)
        {
            string next = TrimTrailingVersionGroup(current);
            if (next.Length == 0 || string.Equals(next, current, StringComparison.Ordinal)) break;
            current = next;
        }
        return current;
    }

    /// <summary>是否含行时间戳（同步歌词）。</summary>
    public static bool LooksSyncedLyrics(string? text) =>
        !string.IsNullOrEmpty(text) && SyncedPattern.IsMatch(text);

    /// <summary>非空首行，供候选去重与展示摘要用。</summary>
    public static string FirstNonEmptyLine(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        string normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');
        foreach (string line in normalized.Split('\n'))
        {
            string trimmed = line.Trim();
            if (trimmed.Length > 0) return trimmed;
        }
        return "";
    }

    /// <summary>把数字文本解析为不变文化的 double，失败返回 null（对齐 Kotlin <c>toDoubleOrNull</c>）。</summary>
    internal static double? ParseInvariantDouble(string? raw) =>
        double.TryParse(raw?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
            ? value
            : null;

    private static string TrimTrailingVersionGroup(string text)
    {
        char last = text[^1];
        char open = last switch
        {
            ')' => '(',
            '）' => '（',
            ']' => '[',
            '】' => '【',
            '」' => '「',
            _ => '\0',
        };
        if (open == '\0') return text;

        int depth = 0;
        for (int i = text.Length - 1; i >= 0; i--)
        {
            if (text[i] == last)
            {
                depth++;
            }
            else if (text[i] == open)
            {
                depth--;
                if (depth != 0) continue;

                string inner = text[(i + 1)..^1];
                string head = text[..i].TrimEnd();
                if (head.Length == 0) return text;
                if (inner.Length > 60) return text;
                return VersionMarkers.IsMatch(inner) ? head : text;
            }
        }
        return text;
    }
}
