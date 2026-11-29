using CatClawMusic.Core.Abstractions;

namespace CatClawMusic.Core.Lyrics;

/// <summary>
/// 候选打分排序规则，逐行对齐 Android <c>lyrico/search/LyricsRanking.kt</c>。
///
/// 三条硬经验（Android 注释里的原话，Windows 端照搬）：
/// 1. 只有「歌名完全对不上」才丢弃；时长差只降分不淘汰 —— 不同专辑/精选集/现场版
///    时长常差 20~40 秒，早期「>15s 就丢弃」会把整个源过滤光；
/// 2. 歌名权重最高（0.45），艺人 0.25，专辑 0.10，时长 0.20，同步歌词另有加分；
/// 3. 同步歌词优先于纯文本（能滚动/逐字，纯文本只能按 5s 一行推进）。
/// </summary>
public static class LyricsRanking
{
    /// <summary>时长「完全吻合」容差：范围内拿满分。</summary>
    public const long DurationToleranceMs = 15_000;

    /// <summary>超过这个差值认为大概率不是同一版本，但仍保留（只降分）。</summary>
    public const long DurationFarMs = 60_000;

    /// <summary>时长差 ≤1 秒直接满分（对齐 Android，和容差上限的 15s 分数相同）。</summary>
    public const long DurationNearMs = 1_000;

    /// <summary>歌曲「对得上」的最低分阈值，供自动匹配/界面高亮参考。</summary>
    public const double StrongMatchScore = 0.6;

    /// <summary>打分并排序（返回新列表，不修改入参）：分数降序 → 同步优先 → 来源名升序。</summary>
    public static IReadOnlyList<LyricsSearchCandidate> Rank(
        LyricsSearchTarget target,
        IReadOnlyList<LyricsSearchCandidate> candidates)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(candidates);

        var scored = new List<LyricsSearchCandidate>(candidates.Count);
        foreach (LyricsSearchCandidate candidate in candidates)
        {
            double? score = Score(target, candidate);
            if (score is null) continue;
            scored.Add(candidate with { Score = score.Value });
        }

        // 用稳定排序（OrderBy*）而不是 List.Sort：Android 的 sortedWith 是稳定排序，
        // 同分同来源的候选必须保持输入顺序。
        return scored
            .OrderByDescending(c => c.Score)
            .ThenByDescending(c => c.IsSynced)
            .ThenBy(c => c.SourceName, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>
    /// 单个候选打分。<c>null</c> 表示被硬规则淘汰（歌名对不上且时长也对不上）。
    /// </summary>
    public static double? Score(LyricsSearchTarget target, LyricsSearchCandidate candidate)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(candidate);

        string targetTitle = LyricsSearchRules.Normalize(target.Title);
        string candidateTitle = LyricsSearchRules.Normalize(candidate.TrackTitle);

        double titleScore;
        if (targetTitle.Length > 0 && string.Equals(targetTitle, candidateTitle, StringComparison.Ordinal))
        {
            titleScore = 1.0;
        }
        else if (targetTitle.Length > 0 && candidateTitle.Contains(targetTitle, StringComparison.Ordinal))
        {
            titleScore = 0.7;
        }
        else if (targetTitle.Length >= 4 &&
                 candidateTitle.Contains(targetTitle[..4], StringComparison.Ordinal))
        {
            titleScore = 0.4;
        }
        else
        {
            titleScore = 0.0;
        }

        long durationDiff = target.DurationMs > 0 && candidate.DurationMs > 0
            ? Math.Abs(target.DurationMs - candidate.DurationMs)
            : -1L;

        // 歌名对得上的候选一律保留（只按时长降分）；这里保留 Android 的 `durationDiff != 0` 例外：
        // 两边时长完全一致时，即使标题对不上也不淘汰。
        if (titleScore == 0.0 && durationDiff != 0L &&
            (durationDiff < 0 || durationDiff > DurationToleranceMs))
        {
            return null;
        }

        double artistScore;
        if (target.Artist.Trim().Length == 0)
        {
            artistScore = 0.5;
        }
        else
        {
            string targetArtist = LyricsSearchRules.Normalize(target.Artist);
            string candidateArtist = LyricsSearchRules.Normalize(candidate.Artist);
            if (string.Equals(targetArtist, candidateArtist, StringComparison.Ordinal))
            {
                artistScore = 1.0;
            }
            else if (candidateArtist.Contains(targetArtist, StringComparison.Ordinal) ||
                     targetArtist.Contains(candidateArtist, StringComparison.Ordinal))
            {
                artistScore = 0.7;
            }
            else
            {
                artistScore = 0.0;
            }
        }

        double albumScore;
        if (target.Album.Trim().Length == 0 || candidate.Album.Trim().Length == 0)
        {
            albumScore = 0.5;
        }
        else
        {
            albumScore = string.Equals(
                LyricsSearchRules.Normalize(target.Album),
                LyricsSearchRules.Normalize(candidate.Album),
                StringComparison.Ordinal)
                ? 1.0
                : 0.0;
        }

        double durationScore;
        if (durationDiff < 0)
        {
            durationScore = 0.5;
        }
        else if (durationDiff <= DurationNearMs)
        {
            durationScore = 1.0;
        }
        else if (durationDiff <= DurationToleranceMs)
        {
            durationScore = 1.0;
        }
        else if (durationDiff >= DurationFarMs)
        {
            durationScore = 0.0;
        }
        else
        {
            durationScore = 1.0 - (durationDiff - DurationToleranceMs) /
                (double)(DurationFarMs - DurationToleranceMs);
        }

        double syncedBonus = candidate.IsWordByWord ? 0.25 : candidate.IsSynced ? 0.12 : 0.0;

        return titleScore * 0.45 +
               artistScore * 0.25 +
               albumScore * 0.10 +
               durationScore * 0.20 +
               syncedBonus;
    }

    /// <summary>
    /// 去重：同来源 + 同首行文本视为重复，保留先出现的那条。
    /// 对齐 Android <c>LyricsSearchService.dedupe</c>（插件偶尔一次返回同一份歌词的多个变体）。
    /// </summary>
    public static IReadOnlyList<LyricsSearchCandidate> Dedupe(
        IReadOnlyList<LyricsSearchCandidate> candidates)
    {
        ArgumentNullException.ThrowIfNull(candidates);

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<LyricsSearchCandidate>(candidates.Count);
        foreach (LyricsSearchCandidate candidate in candidates)
        {
            string firstLine = LyricsSearchRules.FirstNonEmptyLine(candidate.LyricsText);
            string key = candidate.SourceId + "|" +
                         (firstLine.Length > 40 ? firstLine[..40] : firstLine);
            if (seen.Add(key)) result.Add(candidate);
        }
        return result;
    }
}
