using System.Text.RegularExpressions;

namespace CatClawMusic.Core.Lyrics;

/// <summary>对唱/合唱行的合并与角色推断，TTML / AMLL / LRC 共用。</summary>
public static class LyricMerging
{
    private const long DuetToleranceMs = 150;
    private const long TranslationToleranceMs = 300;

    public sealed record RoleAlignment(int Alignment, bool IsBackingVocal);

    /// <summary>
    /// 角色 → 对齐/和声判定：
    /// 含 backing/harmony/chorus/bgv → 居中+和声；否则取第一段数字（≥1000 和声，1 左，2 右，其余居中）；
    /// 再否则按关键字 left|start|male|男=左、right|end|female|女=右。
    /// </summary>
    public static RoleAlignment InferRoleAlignment(string? role)
    {
        if (string.IsNullOrWhiteSpace(role)) return new RoleAlignment(1, false);
        string lower = role.ToLowerInvariant();
        if (lower.Contains("backing") || lower.Contains("harmony") ||
            lower.Contains("chorus") || lower.Contains("bgv"))
        {
            return new RoleAlignment(1, true);
        }

        var numMatch = Regex.Match(lower, @"\d+");
        if (numMatch.Success && int.TryParse(numMatch.Value, out int n))
        {
            return n >= 1000 ? new RoleAlignment(1, true)
                : n == 1 ? new RoleAlignment(0, false)
                : n == 2 ? new RoleAlignment(2, false)
                : new RoleAlignment(1, false);
        }

        if (lower.Contains("left") || lower.Contains("start") ||
            lower.Contains("male") || role.Contains('男'))
        {
            return new RoleAlignment(0, false);
        }
        if (lower.Contains("right") || lower.Contains("end") ||
            lower.Contains("female") || role.Contains('女'))
        {
            return new RoleAlignment(2, false);
        }
        return new RoleAlignment(1, false);
    }

    /// <summary>
    /// 同拍对唱合并：只配 0(左)+2(右)，和声行与已带 SecondaryText 的行不参与；
    /// 主行本身是右对齐时交换两条文本，保证 Text 落左、SecondaryText 落右。
    /// </summary>
    public static void MergeDuetLines(Lyrics lyrics)
    {
        if (lyrics.Lines.Count < 2) return;

        var used = new bool[lyrics.Lines.Count];
        var merged = new List<LyricLine>();

        for (int i = 0; i < lyrics.Lines.Count; i++)
        {
            if (used[i]) continue;
            var current = lyrics.Lines[i];
            if (current.IsBackingVocal || current.SecondaryText is not null)
            {
                merged.Add(current);
                continue;
            }

            int partnerIndex = -1;
            int partnerAlignment = 1;
            for (int j = i + 1; j < lyrics.Lines.Count; j++)
            {
                var other = lyrics.Lines[j];
                long gap = other.StartMs - current.StartMs;
                if (gap > DuetToleranceMs) break;
                if (used[j] || other.IsBackingVocal || other.SecondaryText is not null) continue;
                bool pair = (current.Alignment == 0 && other.Alignment == 2) ||
                            (current.Alignment == 2 && other.Alignment == 0);
                if (pair)
                {
                    partnerIndex = j;
                    partnerAlignment = other.Alignment;
                    break;
                }
            }

            if (partnerIndex >= 0)
            {
                var other = lyrics.Lines[partnerIndex];
                used[partnerIndex] = true;
                if (current.Alignment == 2)
                {
                    current.SecondaryText = current.Text;
                    current.SecondaryAlignment = 2;
                    current.Text = other.Text;
                    current.Alignment = other.Alignment;
                }
                else
                {
                    current.SecondaryText = other.Text;
                    current.SecondaryAlignment = partnerAlignment;
                }
            }
            merged.Add(current);
        }

        lyrics.Lines = merged;
    }

    /// <summary>同时间戳（容差 300ms）两行按书写系统配对成原文/译文。</summary>
    public static void MergeTranslationLines(Lyrics lyrics)
    {
        if (lyrics.Lines.Count < 2) return;

        var merged = new List<LyricLine>();
        int i = 0;
        while (i < lyrics.Lines.Count)
        {
            var current = lyrics.Lines[i];
            var group = new List<LyricLine> { current };
            int j = i + 1;
            while (j < lyrics.Lines.Count &&
                   Math.Abs(lyrics.Lines[j].StartMs - current.StartMs) < TranslationToleranceMs)
            {
                group.Add(lyrics.Lines[j]);
                j++;
            }

            var main = group[0];
            var withWords = group.FirstOrDefault(g => g.WordTimestamps is { Count: > 0 });
            if (withWords is not null) main = withWords;

            if (LyricsTextRules.IsMetadataLine(main.Text))
            {
                merged.AddRange(group);
                i = j;
                continue;
            }

            if (string.IsNullOrEmpty(main.Translation))
            {
                bool translated = false;
                foreach (var g in group)
                {
                    if (ReferenceEquals(g, main)) continue;
                    if (g.WordTimestamps is { Count: > 0 }) continue;
                    if (LyricsTextRules.IsMetadataLine(g.Text)) continue;
                    if (!LyricsTextRules.IsTranslationPair(main.Text, g.Text)) continue;
                    if (main.Text.Trim() != g.Text.Trim())
                    {
                        main.Translation = g.Text;
                        translated = true;
                        break;
                    }
                }
                if (!translated)
                {
                    // 没有译文就不是「同刻原文+译文」，而是快歌的连续句：一条都不能吞
                    merged.AddRange(group);
                    i = j;
                    continue;
                }
            }

            merged.Add(main);
            i = j;
        }
        lyrics.Lines = merged;
    }

    /// <summary>解析完的统一收尾顺序：排序 → 对唱合并 → 逐行对齐标记 → 译文合并。</summary>
    public static void Finalize(Lyrics lyrics)
    {
        lyrics.Lines = lyrics.Lines.OrderBy(l => l.StartMs).ToList();
        MergeDuetLines(lyrics);
        lyrics.HasPerLineAlignment = lyrics.Lines.Any(l => l.Alignment != 1 || l.SecondaryText is not null);
        MergeTranslationLines(lyrics);
    }
}
