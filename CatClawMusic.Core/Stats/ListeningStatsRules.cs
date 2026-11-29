namespace CatClawMusic.Core.Stats;

public enum StatsRange
{
    Week = 7,
    Month = 30,
    All = 0,
}

/// <summary>听歌统计页的全部算术，输入是 DAO 汇总行，输出是页面直接显示的数字。</summary>
public static class ListeningStatsRules
{
    public static readonly DateOnly Epoch = new(2024, 1, 1);

    public static int Days(this StatsRange range) => (int)range;

    public sealed record Day(DateOnly Date, int Plays, long Ms, int NightPlays);

    public sealed record HourBucket(int Hour, int Plays, long Ms);

    public sealed record Slot(int Plays, int Percent, float Ratio);

    public sealed record Bar(DateOnly Key, int Plays, long Ms, float PlaysRatio, float MsRatio);

    public sealed record Compare(int PlaysDelta, int MsDelta, int DaysDelta);

    public sealed record Summary(
        int TotalPlays,
        int SongsHeard,
        int ListeningDays,
        int CompanionDays,
        long TotalMs,
        long AvgDayMs,
        int NightPercent,
        IReadOnlyList<Bar> Bars,
        int ActiveDaysInRange,
        IReadOnlyList<Slot> Slots,
        int LateNightPercent,
        int StreakCurrent,
        int StreakBest,
        Compare? Compare);

    /// <summary>六格时段，边界 [From, To)。顺序就是页面顺序。</summary>
    public static readonly (int From, int To)[] SlotRanges =
    {
        (5, 9), (9, 12), (12, 17), (17, 21), (21, 24), (0, 5),
    };

    public const int NightSlotNight = 4;
    public const int NightSlotLate = 5;

    public static Summary Summarize(
        IReadOnlyList<Day> days,
        IReadOnlyList<HourBucket> hours,
        int songsHeard,
        StatsRange range,
        DateOnly today,
        IReadOnlyList<Day>? prevDays = null)
    {
        prevDays ??= Array.Empty<Day>();
        int totalPlays = days.Sum(d => d.Plays);
        long totalMs = days.Sum(d => d.Ms);
        int listeningDays = days.Count(d => d.Plays > 0);
        var dates = days.Where(d => d.Plays > 0).Select(d => d.Date).ToHashSet();
        var bars = BarsFor(days, range, today);
        var slots = SlotsFor(hours);
        int hourTotal = hours.Sum(h => h.Plays);
        return new Summary(
            TotalPlays: totalPlays,
            SongsHeard: songsHeard,
            ListeningDays: listeningDays,
            CompanionDays: CompanionDays(today),
            TotalMs: totalMs,
            AvgDayMs: listeningDays > 0 ? totalMs / listeningDays : 0,
            NightPercent: Percent(days.Sum(d => d.NightPlays), totalPlays),
            Bars: bars,
            ActiveDaysInRange: bars.Count(b => b.Plays > 0),
            Slots: slots,
            LateNightPercent: Percent(slots[NightSlotNight].Plays + slots[NightSlotLate].Plays, hourTotal),
            StreakCurrent: CurrentStreak(dates, today),
            StreakBest: BestStreak(dates),
            Compare: CompareFor(range, totalPlays, totalMs, listeningDays, prevDays));
    }

    public static int CompanionDays(DateOnly today)
        => Math.Max(1, today.DayNumber - Epoch.DayNumber);

    public static IReadOnlyList<Bar> BarsFor(IReadOnlyList<Day> days, StatsRange range, DateOnly today)
    {
        if (range != StatsRange.All)
        {
            var byDate = days.GroupBy(d => d.Date).Select(g => new Day(
                g.Key, g.Sum(x => x.Plays), g.Sum(x => x.Ms), g.Sum(x => x.NightPlays))).ToDictionary(d => d.Date);
            var bars = new List<Bar>(range.Days());
            for (int back = range.Days() - 1; back >= 0; back--)
            {
                var date = today.AddDays(-back);
                var row = byDate.GetValueOrDefault(date);
                bars.Add(BarOf(date, row?.Plays ?? 0, row?.Ms ?? 0));
            }
            return Normalize(bars);
        }

        if (days.Count == 0) return Array.Empty<Bar>();
        var firsts = days.Select(d => new DateOnly(d.Date.Year, d.Date.Month, 1)).ToList();
        var start = firsts.Min();
        var end = firsts.Max();
        var result = new List<Bar>();
        for (var cursor = start; cursor <= end; cursor = cursor.AddMonths(1))
        {
            var inMonth = days.Where(d => d.Date.Year == cursor.Year && d.Date.Month == cursor.Month).ToList();
            result.Add(BarOf(cursor, inMonth.Sum(x => x.Plays), inMonth.Sum(x => x.Ms)));
        }
        return Normalize(result);
    }

    public static IReadOnlyList<Slot> SlotsFor(IReadOnlyList<HourBucket> hours)
    {
        int total = hours.Sum(h => h.Plays);
        var counts = SlotRanges.Select(r => hours.Where(h => h.Hour >= r.From && h.Hour < r.To).Sum(h => h.Plays)).ToList();
        int max = counts.Count > 0 ? counts.Max() : 0;
        return counts.Select(c => new Slot(c, Percent(c, total), RatioOf(c, max))).ToList();
    }

    public static int CurrentStreak(IReadOnlySet<DateOnly> dates, DateOnly today)
    {
        DateOnly anchor;
        if (dates.Contains(today)) anchor = today;
        else if (dates.Contains(today.AddDays(-1))) anchor = today.AddDays(-1);
        else return 0;

        int count = 1;
        for (var d = anchor.AddDays(-1); dates.Contains(d); d = d.AddDays(-1)) count++;
        return count;
    }

    public static int BestStreak(IReadOnlySet<DateOnly> dates)
    {
        if (dates.Count == 0) return 0;
        var sorted = dates.OrderBy(d => d).ToList();
        int best = 1;
        int run = 1;
        for (int i = 1; i < sorted.Count; i++)
        {
            run = sorted[i] == sorted[i - 1].AddDays(1) ? run + 1 : 1;
            best = Math.Max(best, run);
        }
        return best;
    }

    public static int Percent(int part, int whole)
        => whole <= 0 ? 0 : (int)Math.Round(part * 100.0 / whole, MidpointRounding.AwayFromZero);

    public static int Delta(long current, long prev)
    {
        if (prev == 0 && current == 0) return 0;
        if (prev == 0) return 100;
        return (int)Math.Round((current - prev) * 100.0 / prev, MidpointRounding.AwayFromZero);
    }

    private static Compare? CompareFor(
        StatsRange range, long curPlays, long curMs, long curDays, IReadOnlyList<Day> prev)
    {
        if (range == StatsRange.All) return null;
        return new Compare(
            PlaysDelta: Delta(curPlays, prev.Sum(d => (long)d.Plays)),
            MsDelta: Delta(curMs, prev.Sum(d => d.Ms)),
            DaysDelta: Delta(curDays, prev.Count(d => d.Plays > 0)));
    }

    private static Bar BarOf(DateOnly key, int plays, long ms) => new(key, plays, ms, 0f, 0f);

    private static IReadOnlyList<Bar> Normalize(IReadOnlyList<Bar> bars)
    {
        int maxPlays = bars.Count == 0 ? 0 : bars.Max(b => b.Plays);
        long maxMs = bars.Count == 0 ? 0 : bars.Max(b => b.Ms);
        return bars.Select(b => b with
        {
            PlaysRatio = RatioOf(b.Plays, maxPlays),
            MsRatio = RatioOf(b.Ms, maxMs),
        }).ToList();
    }

    private static float RatioOf(int part, int whole) => whole <= 0 ? 0f : part / (float)whole;
    private static float RatioOf(long part, long whole) => whole <= 0 ? 0f : part / (float)whole;
}
