using System.Text;
using System.Text.RegularExpressions;

namespace CatClawMusic.Core.Netease;

/// <summary>
/// 一首本地曲目的最小匹配信息（`:core` 不认识 Data 的行类型，由调用方投影后传入）。
/// 对齐 Android <c>core/netease/SongMatcher.kt</c> 的 <c>MatchCandidate</c>。
/// </summary>
public sealed record MatchCandidate(int Id, string Title, string Artist, int DurationSeconds);

/// <summary>
/// 网易云歌单曲目 ↔ 本地库的匹配器，逐行对齐 Android <c>SongMatcher</c>。
///
/// 导入的目标是「本地已有的用本地文件，本地没有的才记成在线曲」——这一步判定错了，
/// 用户会看到歌单里躺着一首同名但完全不同的歌，点开播的是别人的翻唱。
/// 规则按「证据强度」分三级，越弱的规则阈值越紧：
/// 1. 标题键 + 艺术家键全等（归一化后）；
/// 2. 标题键 + 主艺术家键相等（网易云常把 <c>A、B</c> 写成 <c>A/B</c>）；
/// 3. 只有标题相等时，要求时长在高置信区间内；若同名候选不止一首，
///    还必须艺术家名有包含关系，否则放弃匹配（宁缺勿错）。
/// </summary>
public sealed class SongMatcher
{
    private const int ArtistToleranceSeconds = 5;
    private const int TitleOnlyToleranceSeconds = 2;

    private readonly Dictionary<string, MatchCandidate> _exact;
    private readonly Dictionary<string, List<MatchCandidate>> _byTitle;

    public SongMatcher(IEnumerable<MatchCandidate> candidates)
    {
        var list = candidates as IList<MatchCandidate> ?? candidates.ToList();
        _exact = new Dictionary<string, MatchCandidate>(list.Count * 2);
        _byTitle = new Dictionary<string, List<MatchCandidate>>(list.Count * 2);
        foreach (MatchCandidate candidate in list)
        {
            string titleKey = SongMatchKey.Title(candidate.Title);
            if (titleKey.Length == 0) continue;
            string artistKey = SongMatchKey.Artist(candidate.Artist);
            // 同一首歌在本地可能有多个文件（不同比特率/格式）：先到先得即可。
            _exact.TryAdd($"{titleKey}|{artistKey}", candidate);
            if (artistKey.Length > 0)
            {
                string primary = SongMatchKey.PrimaryArtist(candidate.Artist);
                if (primary.Length > 0 && primary != artistKey)
                    _exact.TryAdd($"{titleKey}|{primary}", candidate);
            }
            if (!_byTitle.TryGetValue(titleKey, out List<MatchCandidate>? bucket))
            {
                bucket = new List<MatchCandidate>();
                _byTitle[titleKey] = bucket;
            }
            bucket.Add(candidate);
        }
    }

    public MatchCandidate? Match(string title, string artist, int durationSeconds)
    {
        string titleKey = SongMatchKey.Title(title);
        if (titleKey.Length == 0) return null;

        string artistKey = SongMatchKey.Artist(artist);
        if (_exact.TryGetValue($"{titleKey}|{artistKey}", out MatchCandidate? exact) &&
            EvidenceAccepts(exact, durationSeconds))
            return exact;

        string primary = SongMatchKey.PrimaryArtist(artist);
        if (primary.Length > 0 &&
            _exact.TryGetValue($"{titleKey}|{primary}", out MatchCandidate? primaryHit) &&
            EvidenceAccepts(primaryHit, durationSeconds))
            return primaryHit;

        if (!_byTitle.TryGetValue(titleKey, out List<MatchCandidate>? sameTitle) || sameTitle.Count == 0)
            return null;
        if (sameTitle.Count == 1)
        {
            MatchCandidate only = sameTitle[0];
            return DurationClose(durationSeconds, only.DurationSeconds, TitleOnlyToleranceSeconds) ? only : null;
        }
        // 同名多版本：先靠艺术家名收敛（包含关系即可，中文名/英文名不要求相等）
        List<MatchCandidate> related = sameTitle
            .Where(candidate => RelatedArtist(candidate.Artist, artist))
            .ToList();
        if (related.Count == 0) return null;
        List<MatchCandidate> timed = related
            .Where(candidate => DurationClose(durationSeconds, candidate.DurationSeconds, ArtistToleranceSeconds))
            .ToList();
        if (timed.Count == 0) return null;
        return timed.MinBy(candidate => Math.Abs(candidate.DurationSeconds - durationSeconds));
    }

    /// <summary>
    /// 标题与艺术家都对上时，时长只作为反驳证据：差太远（超过 5 秒）说明是现场版/剪辑版，
    /// 宁可让后面更弱的规则重新判；但任一侧时长为 0（扫描时没读到）不能当反证。
    /// </summary>
    private static bool EvidenceAccepts(MatchCandidate candidate, int durationSeconds)
        => durationSeconds <= 0 || candidate.DurationSeconds <= 0 ||
           Math.Abs(candidate.DurationSeconds - durationSeconds) <= ArtistToleranceSeconds;

    private static bool RelatedArtist(string localArtist, string remoteArtist)
    {
        string a = SongMatchKey.Artist(localArtist);
        string b = SongMatchKey.Artist(remoteArtist);
        if (a.Length == 0 || b.Length == 0) return false;
        return a.Contains(b, StringComparison.Ordinal) || b.Contains(a, StringComparison.Ordinal);
    }

    /// <summary>任一侧缺时长（0）就不拿时长当证据，直接判否——缺数据不该变成「匹配成功」。</summary>
    private static bool DurationClose(int a, int b, int tolerance)
        => a > 0 && b > 0 && Math.Abs(a - b) <= tolerance;
}

/// <summary>
/// 匹配用的归一化规则，逐行对齐 Android <c>SongMatchKey</c>。
/// 单独放出来是因为「匹配失败」和「归一化把两个名字变成同一个键」在日志里长得一样，
/// 测试只钉这里就能定位是哪一层的问题。
/// </summary>
public static class SongMatchKey
{
    /// <summary>括号里的都是装饰：<c>(feat. xx)</c>、<c>（Live）</c>、<c>[Remastered 2011]</c>、<c>【伴奏】</c>。</summary>
    private static readonly Regex Brackets = new(
        @"[\(\[（【][^\)\]）】]*[\)\]）】]", RegexOptions.Compiled);

    /// <summary>标点、符号、空白全部丢掉：中英文混排时分隔符差异最大。</summary>
    private static readonly Regex Noise = new(@"[\p{P}\p{S}\s]+", RegexOptions.Compiled);

    /// <summary>多艺术家分隔符：<c>A、B</c>、<c>A/B</c>、<c>A,B</c>、<c>A &amp; B</c>、<c>A feat. B</c>、<c>A ft. B</c>。</summary>
    private static readonly Regex ArtistSplit = new(
        @"\s*(?:/|、|,|，|;|；|&|＆|\bfeat\.?\b|\bft\.?\b|\bvs\.?\b)\s*",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public static string Title(string? raw) => Normalize(Brackets.Replace(raw ?? "", " "));

    public static string Artist(string? raw) => Normalize(Brackets.Replace(raw ?? "", " "));

    /// <summary>主艺术家：歌曲详情里 ar 是数组，某些来源会写成一条长串，取第一段。</summary>
    public static string PrimaryArtist(string? raw)
    {
        string cleaned = Brackets.Replace(raw ?? "", " ");
        string first = ArtistSplit.Split(cleaned).FirstOrDefault() ?? "";
        return Normalize(first);
    }

    private static string Normalize(string raw)
    {
        string folded;
        try
        {
            // NFKC 顺带把全角字母数字折成半角（ＡＢＣ、１２３ 在两边来源里都常见）。
            folded = raw.Normalize(NormalizationForm.FormKC);
        }
        catch
        {
            folded = raw;
        }
        return Noise.Replace(folded.ToLowerInvariant(), "");
    }
}
