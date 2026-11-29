using CatClawMusic.Core.Stats;
using Xunit;

namespace CatClawMusic.Tests.Core;

public class PlayStatRulesTests
{
    [Fact]
    public void KeysUseDateHourAndPipeSongShape()
    {
        long epoch = new DateTimeOffset(2026, 3, 5, 22, 30, 0, TimeSpan.Zero).ToUnixTimeSeconds();
        var keys = PlayStatRules.KeysFor(epoch, 42, TimeZoneInfo.Utc);
        Assert.Equal("2026-03-05", keys.Date);
        Assert.Equal("2026-03-05 22", keys.DateHour);
        Assert.Equal("2026-03-05|42", keys.DateSong);
        Assert.Equal(22, keys.Hour);
        Assert.True(keys.Night);
    }

    [Fact]
    public void NightWindowIsLocalAndCoversLateAndEarlyHours()
    {
        Assert.True(PlayStatRules.IsNight(21));
        Assert.True(PlayStatRules.IsNight(23));
        Assert.True(PlayStatRules.IsNight(4));
        Assert.False(PlayStatRules.IsNight(5));
        Assert.False(PlayStatRules.IsNight(12));
    }

    [Fact]
    public void LocalZoneMovesTheDateKey()
    {
        long epoch = new DateTimeOffset(2026, 3, 5, 23, 30, 0, TimeSpan.Zero).ToUnixTimeSeconds();
        var china = TimeZoneInfo.FindSystemTimeZoneById("China Standard Time");
        var keys = PlayStatRules.KeysFor(epoch, 7, china);
        Assert.Equal("2026-03-06", keys.Date);
        Assert.Equal(7, keys.Hour);
        Assert.False(keys.Night);
    }
}
