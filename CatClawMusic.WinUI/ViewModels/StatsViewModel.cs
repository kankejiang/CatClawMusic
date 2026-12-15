using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Models;
using CatClawMusic.Core.Stats;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CatClawMusic.WinUI.ViewModels;

public sealed record StatsBarRow(string Label, double Height, int Plays, long TotalMs, bool ShowLabel, double Width);
public sealed record StatsSlotRow(string Label, int Percent, double Ratio, int Plays);
public sealed record StatsSongRow(int Id, string Title, string Artist, string PlaysText, string? CoverPath, int Rank = 0, double Ratio = 0);
public sealed record StatsArtistRow(string Name, string PlaysText, double Ratio, int Rank = 0);

public sealed record StatsUiState
{
    public StatsRange Range { get; init; } = StatsRange.Month;
    public bool ByDuration { get; init; }
    public bool Loading { get; init; }
    public string? Error { get; init; }
    public bool HasData { get; init; }
    public string RangeLabel { get; init; } = "近 30 天";
    public string MetricLabel { get; init; } = "按播放次数";
    public int TotalPlays { get; init; }
    public string TotalTimeText { get; init; } = "0 分";
    public string AvgDayText { get; init; } = "0 分";
    public int SongsHeard { get; init; }
    public int ListeningDays { get; init; }
    public int CompanionDays { get; init; }
    public int NightPercent { get; init; }
    public int LateNightPercent { get; init; }
    public string StreakText { get; init; } = "0 天";
    public string CompareText { get; init; } = "全部时间";
    public IReadOnlyList<StatsBarRow> Bars { get; init; } = Array.Empty<StatsBarRow>();
    public IReadOnlyList<StatsSlotRow> Slots { get; init; } = Array.Empty<StatsSlotRow>();
    public IReadOnlyList<StatsSongRow> TopSongs { get; init; } = Array.Empty<StatsSongRow>();
    public IReadOnlyList<StatsArtistRow> TopArtists { get; init; } = Array.Empty<StatsArtistRow>();
    public IReadOnlyList<StatsSongRow> RecentSongs { get; init; } = Array.Empty<StatsSongRow>();
    public string? EmptyMessage { get; init; }

    public static StatsUiState Empty => new();
}

/// <summary>
/// 听歌统计页。只做“范围 → 仓储 → Core 算术 → UI 行”的装配；
/// 所有数字口径在 ListeningStatsRules，Data 只执行 SQL。
/// </summary>
public sealed partial class StatsViewModel : ObservableObject
{
    private readonly IStatsRepository _stats;
    private readonly IPlaybackService _playback;

    private ListeningStatsRules.Summary? _summary;
    private ListeningStatsDataset? _dataset;

    private StatsUiState _state = StatsUiState.Empty;

    public StatsUiState State
    {
        get => _state;
        private set
        {
            _state = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsWeek));
            OnPropertyChanged(nameof(IsMonth));
            OnPropertyChanged(nameof(IsAll));
        }
    }

    public bool IsWeek => _state.Range == StatsRange.Week;
    public bool IsMonth => _state.Range == StatsRange.Month;
    public bool IsAll => _state.Range == StatsRange.All;

    public StatsViewModel(IStatsRepository stats, IPlaybackService playback)
    {
        _stats = stats;
        _playback = playback;
    }

    public async Task LoadAsync()
    {
        if (_state.Loading) return;
        Update(s => s with { Loading = true, Error = null });
        try
        {
            var today = DateOnly.FromDateTime(DateTime.Now);
            var range = _state.Range;
            var dataset = await _stats.LoadAsync(range, today).ConfigureAwait(true);
            var result = ListeningStatsRules.Summarize(
                dataset.Days.Select(d => new ListeningStatsRules.Day(d.Date, d.Plays, d.TotalMs, d.NightPlays)).ToList(),
                dataset.Hours.Select(h => new ListeningStatsRules.HourBucket(h.Hour, h.Plays, h.TotalMs)).ToList(),
                dataset.SongsHeard,
                range,
                today,
                dataset.PreviousDays.Select(d => new ListeningStatsRules.Day(d.Date, d.Plays, d.TotalMs, d.NightPlays)).ToList());

            _summary = result;
            _dataset = dataset;
            State = BuildState(result, dataset, range, _state.ByDuration, null);
        }
        catch (Exception ex)
        {
            Update(s => s with { Loading = false, Error = ex.Message, EmptyMessage = "统计读取失败" });
        }
    }

    [RelayCommand]
    private Task SetWeekAsync() => SetRangeAsync(StatsRange.Week);

    [RelayCommand]
    private Task SetMonthAsync() => SetRangeAsync(StatsRange.Month);

    [RelayCommand]
    private Task SetAllAsync() => SetRangeAsync(StatsRange.All);

    private async Task SetRangeAsync(StatsRange range)
    {
        if (_state.Range == range && _summary is not null) return;
        Update(s => s with { Range = range, RangeLabel = RangeLabel(range) });
        await LoadAsync();
    }

    [RelayCommand]
    private void ToggleMetric()
    {
        bool next = !_state.ByDuration;
        Update(s => s with { ByDuration = next, MetricLabel = next ? "按时长" : "按播放次数" });
        if (_summary is not null && _dataset is not null)
            State = BuildState(_summary, _dataset, _state.Range, next, _state.Error);
    }

    [RelayCommand]
    private async Task RefreshAsync() => await LoadAsync();

    public async Task PlayTopSongAsync(int songId)
    {
        if (_dataset is null || _dataset.TopSongs.Count == 0) return;
        var songs = _dataset.TopSongs.Select(s => s.Song).ToList();
        int index = songs.FindIndex(s => s.Id == songId);
        if (index < 0) return;
        await _playback.PlayAsync(songs, index).ConfigureAwait(true);
    }

    /// <summary>点击「最近在听」的行：按最近列表的连续顺序起播（Android PlayableRow 行为）。</summary>
    public async Task PlayRecentAsync(int songId)
    {
        if (_dataset is null || _dataset.RecentSongs.Count == 0) return;
        var songs = _dataset.RecentSongs.ToList();
        int index = songs.FindIndex(s => s.Id == songId);
        if (index < 0) return;
        await _playback.PlayAsync(songs, index).ConfigureAwait(true);
    }

    private StatsUiState BuildState(
        ListeningStatsRules.Summary result,
        ListeningStatsDataset dataset,
        StatsRange range,
        bool byDuration,
        string? error)
    {
        double topPlays = dataset.TopSongs.Count > 0 ? Math.Max(1, dataset.TopSongs[0].Plays) : 1;
        var topSongs = dataset.TopSongs
            .Select((s, i) => new StatsSongRow(
                s.Song.Id, s.Song.Title, s.Song.Artist,
                $"{s.Plays} 次", s.Song.CoverArtPath ?? s.Song.RemoteCoverPath, i + 1, s.Plays / topPlays))
            .ToList();
        var recent = dataset.RecentSongs
            .Select(s => new StatsSongRow(
                s.Id, s.Title, s.Artist, "", s.CoverArtPath ?? s.RemoteCoverPath))
            .ToList();
        var artists = dataset.TopArtists
            .Select((a, i) => new StatsArtistRow(
                string.IsNullOrWhiteSpace(a.Name) ? "未知歌手" : a.Name,
                $"{a.Plays} 次",
                dataset.TopArtists.Count > 0 ? a.Plays / (double)dataset.TopArtists[0].Plays : 0, i + 1))
            .ToList();

        return new StatsUiState
        {
            Range = range,
            ByDuration = byDuration,
            Loading = false,
            Error = error,
            HasData = result.TotalPlays > 0 || topSongs.Count > 0,
            RangeLabel = RangeLabel(range),
            MetricLabel = byDuration ? "按时长" : "按播放次数",
            TotalPlays = result.TotalPlays,
            TotalTimeText = FormatSpan(result.TotalMs),
            AvgDayText = FormatSpan(result.AvgDayMs),
            SongsHeard = result.SongsHeard,
            ListeningDays = result.ListeningDays,
            CompanionDays = result.CompanionDays,
            NightPercent = result.NightPercent,
            LateNightPercent = result.LateNightPercent,
            StreakText = result.StreakCurrent > 0
                ? $"{result.StreakCurrent} 天（最长 {result.StreakBest} 天）"
                : $"最长 {result.StreakBest} 天",
            CompareText = CompareText(result.Compare),
            Bars = BuildBars(result, range, byDuration),
            Slots = BuildSlots(result),
            TopSongs = topSongs,
            TopArtists = artists,
            RecentSongs = recent,
            EmptyMessage = result.TotalPlays == 0 && topSongs.Count == 0 ? "还没有听歌记录，先播放一首歌吧" : null,
        };
    }

    private static IReadOnlyList<StatsBarRow> BuildBars(
        ListeningStatsRules.Summary result, StatsRange range, bool byDuration)
    {
        int count = result.Bars.Count;
        double width = count <= 7 ? 28 : count <= 31 ? 12 : 20;
        return result.Bars.Select((bar, i) =>
        {
            double ratio = byDuration ? bar.MsRatio : bar.PlaysRatio;
            string label = range == StatsRange.All
                ? bar.Key.ToString("yyyy/MM")
                : bar.Key.ToString("MM/dd");
            bool show = range != StatsRange.Month || i == 0 || i == count - 1 || (i + 1) % 5 == 0;
            return new StatsBarRow(label, Math.Max(0, ratio * 96), bar.Plays, bar.Ms, show, width);
        }).ToList();
    }

    private static IReadOnlyList<StatsSlotRow> BuildSlots(ListeningStatsRules.Summary result)
    {
        string[] labels = { "清晨 5–9", "上午 9–12", "午后 12–17", "傍晚 17–21", "夜晚 21–24", "凌晨 0–5" };
        return result.Slots.Select((slot, i) => new StatsSlotRow(
            labels[i], slot.Percent, slot.Ratio, slot.Plays)).ToList();
    }

    private static string CompareText(ListeningStatsRules.Compare? compare)
    {
        if (compare is null) return "全部时间";
        if (compare.PlaysDelta == 0) return "较上一周期：持平";
        return compare.PlaysDelta > 0
            ? $"较上一周期：↑ {compare.PlaysDelta}%"
            : $"较上一周期：↓ {Math.Abs(compare.PlaysDelta)}%";
    }

    private static string FormatSpan(long ms)
    {
        if (ms <= 0) return "0 分";
        long totalMinutes = ms / 60000;
        if (totalMinutes >= 60)
        {
            long hours = totalMinutes / 60;
            long minutes = totalMinutes % 60;
            return minutes > 0 ? $"{hours} 小时 {minutes} 分" : $"{hours} 小时";
        }
        if (totalMinutes > 0) return $"{totalMinutes} 分";
        return $"{Math.Max(1, ms / 1000)} 秒";
    }

    private static string RangeLabel(StatsRange range) => range switch
    {
        StatsRange.Week => "近 7 天",
        StatsRange.Month => "近 30 天",
        _ => "全部时间",
    };

    private void Update(Func<StatsUiState, StatsUiState> mutate) => State = mutate(State);
}
