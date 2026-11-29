using CatClawMusic.Core.Models;
using CatClawMusic.Core.Stats;

namespace CatClawMusic.Core.Abstractions;

public sealed record StatsDay(DateOnly Date, int Plays, long TotalMs, int NightPlays);
public sealed record StatsHour(int Hour, int Plays, long TotalMs);
public sealed record StatsSong(Song Song, int Plays);
public sealed record StatsArtist(string Name, int Plays);

/// <summary>统计仓储一次给出的整页原始数据；派生数字由 ListeningStatsRules 计算。</summary>
public sealed record ListeningStatsDataset(
    IReadOnlyList<StatsDay> Days,
    IReadOnlyList<StatsDay> PreviousDays,
    IReadOnlyList<StatsHour> Hours,
    int SongsHeard,
    IReadOnlyList<StatsSong> TopSongs,
    IReadOnlyList<StatsArtist> TopArtists,
    IReadOnlyList<Song> RecentSongs);

public interface IStatsRepository
{
    Task<ListeningStatsDataset> LoadAsync(StatsRange range, DateOnly today, CancellationToken ct = default);
}

/// <summary>
/// 播放聆听记录器：负责 PlayHistory 一行、PlaySession 会话行与三张统计汇总表。
/// 播放器只发状态，落库与节流都在 Data 实现里，ViewModel 不直接写 SQL。
/// </summary>
public interface IPlaybackHistoryRecorder
{
    Task RecordAsync(int songId, CancellationToken ct = default);
    void Sample(int songId, long positionMs, bool playing);
    Task FlushPendingAsync(CancellationToken ct = default);
}
