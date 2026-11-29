using CatClawMusic.Core.Stats;
using Xunit;

namespace CatClawMusic.Tests.Core;

public class ListeningStatsRulesTests
{
    private static ListeningStatsRules.Day Day(string date, int plays, long ms = 0, int night = 0)
        => new(DateOnly.Parse(date), plays, ms, night);

    private static readonly DateOnly Today = new(2026, 3, 10);

    [Fact]
    public void TotalsAndNightPercentFollowSummaryRows()
    {
        var days = new[]
        {
            Day("2026-03-08", 3, 180_000, 1),
            Day("2026-03-09", 5, 300_000, 2),
            Day("2026-03-10", 2, 120_000, 0),
        };
        var s = ListeningStatsRules.Summarize(days, Array.Empty<ListeningStatsRules.HourBucket>(), 6,
            StatsRange.Week, Today);
        Assert.Equal(10, s.TotalPlays);
        Assert.Equal(600_000, s.TotalMs);
        Assert.Equal(3, s.ListeningDays);
        Assert.Equal(6, s.SongsHeard);
        Assert.Equal(30, s.NightPercent);
    }

    [Fact]
    public void AvgDayDividesByListeningDays()
    {
        var days = new[] { Day("2026-03-09", 5, 600_000), Day("2026-03-10", 5, 600_000) };
        var s = ListeningStatsRules.Summarize(days, Array.Empty<ListeningStatsRules.HourBucket>(), 2,
            StatsRange.Month, Today);
        Assert.Equal(600_000, s.AvgDayMs);
        var zero = ListeningStatsRules.Summarize(new[] { Day("2026-03-09", 0, 0) },
            Array.Empty<ListeningStatsRules.HourBucket>(), 0, StatsRange.Month, Today);
        Assert.Equal(0, zero.AvgDayMs);
    }

    [Fact]
    public void WeeklyBarsEndOnTodayAndKeepEmptyDays()
    {
        var days = new[] { Day("2026-03-08", 4, 400_000), Day("2026-03-10", 8, 800_000) };
        var bars = ListeningStatsRules.BarsFor(days, StatsRange.Week, Today);
        Assert.Equal(7, bars.Count);
        Assert.Equal(Today, bars[^1].Key);
        Assert.Equal(new DateOnly(2026, 3, 4), bars[0].Key);
        Assert.Equal(new[] { 0, 0, 0, 0, 4, 0, 8 }, bars.Select(b => b.Plays).ToArray());
        Assert.Equal(1f, bars[^1].PlaysRatio);
        Assert.Equal(0.5f, bars[4].PlaysRatio);
        Assert.Equal(0f, bars[0].PlaysRatio);
        Assert.Equal(2, bars.Count(b => b.Plays > 0));
    }

    [Fact]
    public void AllRangeGroupsByMonthAndFillsGaps()
    {
        var days = new[]
        {
            Day("2026-01-15", 2, 100_000), Day("2026-01-31", 3, 100_000),
            Day("2026-03-02", 7, 900_000),
        };
        var bars = ListeningStatsRules.BarsFor(days, StatsRange.All, Today);
        Assert.Equal(3, bars.Count);
        Assert.Equal(new[] { 5, 0, 7 }, bars.Select(b => b.Plays).ToArray());
        Assert.Equal(new long[] { 200_000, 0, 900_000 }, bars.Select(b => b.Ms).ToArray());
        Assert.Equal(1f, bars[^1].MsRatio);
        Assert.Equal(2f / 9f, bars[0].MsRatio);
        Assert.Empty(ListeningStatsRules.BarsFor(Array.Empty<ListeningStatsRules.Day>(), StatsRange.All, Today));
    }

    [Fact]
    public void SlotsFoldHoursIntoSixBuckets()
    {
        var hours = new[]
        {
            new ListeningStatsRules.HourBucket(3, 5, 0),
            new ListeningStatsRules.HourBucket(7, 10, 0),
            new ListeningStatsRules.HourBucket(10, 20, 0),
            new ListeningStatsRules.HourBucket(14, 30, 0),
            new ListeningStatsRules.HourBucket(19, 25, 0),
            new ListeningStatsRules.HourBucket(22, 10, 0),
        };
        var slots = ListeningStatsRules.SlotsFor(hours);
        Assert.Equal(6, slots.Count);
        Assert.Equal(new[] { 10, 20, 30, 25, 10, 5 }, slots.Select(s => s.Plays).ToArray());
        Assert.Equal(new[] { 10, 20, 30, 25, 10, 5 }, slots.Select(s => s.Percent).ToArray());
        Assert.Equal(1f, slots[2].Ratio);
        Assert.Equal(15, slots[4].Percent + slots[5].Percent);
    }

    [Fact]
    public void LateNightPercentCountsPlaysNotRoundedSlots()
    {
        var hours = new[]
        {
            new ListeningStatsRules.HourBucket(22, 1, 0),
            new ListeningStatsRules.HourBucket(2, 1, 0),
            new ListeningStatsRules.HourBucket(10, 1, 0),
        };
        var s = ListeningStatsRules.Summarize(Array.Empty<ListeningStatsRules.Day>(), hours, 0,
            StatsRange.Week, Today);
        Assert.Equal(67, s.LateNightPercent);
        Assert.Equal(new[] { 33, 33 }, new[] { s.Slots[4].Percent, s.Slots[5].Percent });
    }

    [Fact]
    public void StreakAnchorsOnYesterdayAndBestSpansHistory()
    {
        var dates = new HashSet<DateOnly>
        {
            new(2026, 2, 1), new(2026, 2, 2), new(2026, 2, 3),
            new(2026, 3, 8), new(2026, 3, 9),
        };
        Assert.Equal(2, ListeningStatsRules.CurrentStreak(dates, Today));
        Assert.Equal(3, ListeningStatsRules.BestStreak(dates));
        dates.Add(Today);
        Assert.Equal(3, ListeningStatsRules.CurrentStreak(dates, Today));
        Assert.Equal(0, ListeningStatsRules.CurrentStreak(dates, new DateOnly(2026, 6, 1)));
        Assert.Equal(0, ListeningStatsRules.BestStreak(new HashSet<DateOnly>()));
    }

    [Fact]
    public void CompareAndAllRangeWithoutBaseline()
    {
        var days = new[] { Day("2026-03-09", 4, 400_000), Day("2026-03-10", 6, 600_000) };
        var prev = new[] { Day("2026-02-08", 20, 2_000_000) };
        var s = ListeningStatsRules.Summarize(days, Array.Empty<ListeningStatsRules.HourBucket>(), 2,
            StatsRange.Month, Today, prev);
        Assert.Equal(-50, s.Compare?.PlaysDelta);
        Assert.Equal(-50, s.Compare?.MsDelta);
        Assert.Equal(100, s.Compare?.DaysDelta);

        var first = ListeningStatsRules.Summarize(days, Array.Empty<ListeningStatsRules.HourBucket>(), 2,
            StatsRange.Month, Today);
        Assert.Equal(100, first.Compare?.PlaysDelta);
        Assert.Null(ListeningStatsRules.Summarize(days, Array.Empty<ListeningStatsRules.HourBucket>(), 2,
            StatsRange.All, Today).Compare);
    }

    [Fact]
    public void EmptyLibraryGivesZerosNotNan()
    {
        var s = ListeningStatsRules.Summarize(Array.Empty<ListeningStatsRules.Day>(),
            Array.Empty<ListeningStatsRules.HourBucket>(), 0, StatsRange.Week, Today);
        Assert.Equal(0, s.TotalPlays);
        Assert.Equal(0, s.NightPercent);
        Assert.Equal(7, s.Bars.Count);
        Assert.All(s.Bars, b => Assert.Equal(0f, b.PlaysRatio));
        Assert.Equal(0, s.StreakCurrent);
        Assert.Equal(1, ListeningStatsRules.CompanionDays(ListeningStatsRules.Epoch));
        Assert.Equal(1, ListeningStatsRules.CompanionDays(new DateOnly(2020, 1, 1)));
    }

    [Fact]
    public void PercentAndDeltaRoundLikeAndroid()
    {
        Assert.Equal(0, ListeningStatsRules.Percent(0, 0));
        Assert.Equal(50, ListeningStatsRules.Percent(1, 2));
        Assert.Equal(33, ListeningStatsRules.Percent(1, 3));
        Assert.Equal(67, ListeningStatsRules.Percent(2, 3));
        Assert.Equal(0, ListeningStatsRules.Delta(0, 0));
        Assert.Equal(100, ListeningStatsRules.Delta(1, 0));
        Assert.Equal(-100, ListeningStatsRules.Delta(0, 5));
        Assert.Equal(0, ListeningStatsRules.Delta(1004, 1000));
    }
}
