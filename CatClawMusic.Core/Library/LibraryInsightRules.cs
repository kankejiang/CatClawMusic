namespace CatClawMusic.Core.Library;

/// <summary>一首歌参与聚合的四列，对齐 Android <c>core/library/LibraryInsightRules.kt</c> 的 <c>SongStat</c>。</summary>
public sealed record SongStat(string FilePath, long FileSize, int BitrateKbps, string Artist);

/// <summary>
/// 音质档位。刻度与库 hub 的「存储占用 / 数据洞察」一致（320 / 256 / 192 / 128）。
/// 桌面端 FilePath 有真实后缀，但为与 Android 保持同一套分组键，这里仍按比特率分档。
/// </summary>
public enum QualityBucket
{
    Unknown,
    Kbps320,
    Kbps256,
    Kbps192,
    Kbps128,
    Other,
}

/// <summary>
/// 音乐库 hub 两张卡的聚合规则：「存储占用」的分档占用、「数据洞察」的分布数据集。
/// 在内存里分组（不写 SQL）：一次读回四列就够两张卡用，而分组规则放 Core 才能被单测钉住
/// （「分组键写错」这种事运行时不报错，只是数字看着不太对）。
/// </summary>
public static class LibraryInsightRules
{
    public static QualityBucket QualityBucketOf(int bitrateKbps) => bitrateKbps switch
    {
        <= 0 => QualityBucket.Unknown,
        >= 300 => QualityBucket.Kbps320,
        >= 240 => QualityBucket.Kbps256,
        >= 160 => QualityBucket.Kbps192,
        >= 100 => QualityBucket.Kbps128,
        _ => QualityBucket.Other,
    };

    /// <summary>一档占用的字节数。</summary>
    public sealed record SizeBucket(QualityBucket Bucket, long Bytes);

    /// <summary>
    /// 按档位的占用，<b>字节降序</b>（最大的一档在最上面）；同字节数时按档位枚举序定序，
    /// 并列时的顺序不该随数据库回读顺序漂移。零字节的档位不出现。
    /// </summary>
    public static IReadOnlyList<SizeBucket> SizeBuckets(IEnumerable<SongStat> stats) =>
        stats.GroupBy(stat => QualityBucketOf(stat.BitrateKbps))
            .Select(group => new SizeBucket(group.Key, group.Sum(stat => stat.FileSize)))
            .Where(bucket => bucket.Bytes > 0)
            .OrderByDescending(bucket => bucket.Bytes)
            .ThenBy(bucket => (int)bucket.Bucket)
            .ToList();

    /// <summary>一档的歌数（数据洞察环形图的一段）。</summary>
    public sealed record QualityCount(QualityBucket Bucket, int Count);

    /// <summary>音质分布：<b>歌数</b>降序，同数按档位枚举序。</summary>
    public static IReadOnlyList<QualityCount> QualityInsight(IEnumerable<SongStat> stats) =>
        stats.GroupBy(stat => QualityBucketOf(stat.BitrateKbps))
            .Select(group => new QualityCount(group.Key, group.Count()))
            .OrderByDescending(item => item.Count)
            .ThenBy(item => (int)item.Bucket)
            .ToList();

    /// <summary>分布里的一段：<see cref="Label"/> 为空串表示「没有艺人信息」，由界面填本地化文案。</summary>
    public sealed record CountSlice(string Label, int Count);

    /// <summary>艺人分布：前 N 名 + 其余归入 <see cref="OtherCount"/>（Top5 + 「其他」）。</summary>
    public sealed record ArtistInsight(IReadOnlyList<CountSlice> Top, int OtherCount)
    {
        public int Total => Top.Sum(slice => slice.Count) + OtherCount;
    }

    public static ArtistInsight BuildArtistInsight(IEnumerable<SongStat> stats, int top = 5)
    {
        List<KeyValuePair<string, int>> groups = stats
            .GroupBy(stat => stat.Artist.Trim())
            .Select(group => new KeyValuePair<string, int>(group.Key, group.Count()))
            .OrderByDescending(pair => pair.Value)
            .ThenBy(pair => pair.Key, StringComparer.Ordinal)
            .ToList();
        int take = Math.Max(0, top);
        List<CountSlice> head = groups.Take(take)
            .Select(pair => new CountSlice(pair.Key, pair.Value))
            .ToList();
        int rest = groups.Skip(head.Count).Sum(pair => pair.Value);
        return new ArtistInsight(head, rest);
    }
}
