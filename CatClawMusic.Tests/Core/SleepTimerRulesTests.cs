using CatClawMusic.Core.Playback;
using Xunit;

namespace CatClawMusic.Tests.Core;

/// <summary>睡眠定时规则；若淡出写反、等待曲末没接住，用户第二天才会发现，所以逐支钉住。</summary>
public sealed class SleepTimerRulesTests
{
    [Fact]
    public void StartClampsMinutesAndSetsTotal()
    {
        var state = SleepTimerRules.Start(15, stopAfterSong: false, fadeOut: true);
        Assert.True(state.Running);
        Assert.Equal(900, state.RemainingSeconds);
        Assert.Equal(900, state.TotalSeconds);
        Assert.Equal(60, SleepTimerRules.Start(1, false, false).TotalSeconds);
        Assert.Equal(24 * 3600, SleepTimerRules.Start(9999, false, false).TotalSeconds);
    }

    [Fact]
    public void CountdownWithoutFadeKeepsVolumeAndPausesAtZero()
    {
        var state = SleepTimerRules.Start(1, stopAfterSong: false, fadeOut: false);
        var first = SleepTimerRules.Advance(state, playing: true);
        Assert.Equal(59, first.State.RemainingSeconds);
        Assert.Equal(1.0, first.Factor, 9);
        Assert.False(first.Pause);

        state = new SleepTimerRules.State { Running = true, RemainingSeconds = 1, TotalSeconds = 60 };
        var last = SleepTimerRules.Advance(state, playing: true);
        Assert.True(last.Pause);
        Assert.False(last.State.Running);
        Assert.Equal(1.0, last.Factor, 9);
    }

    [Fact]
    public void FadeOnlyInLastWindowAndMonotonic()
    {
        double previous = 1.01;
        var state = new SleepTimerRules.State
        {
            Running = true,
            RemainingSeconds = 25,
            TotalSeconds = 60,
            FadeOut = true,
        };
        while (state.RemainingSeconds > 0)
        {
            var tick = SleepTimerRules.Advance(state, playing: true);
            state = tick.State;
            if (!tick.Pause)
            {
                Assert.True(tick.Factor <= previous + 1e-9, $"淡出回升：{previous} → {tick.Factor}");
                previous = tick.Factor;
            }
        }
        Assert.True(previous > 0.04);
        Assert.Equal(0.05, previous, 9);
    }

    [Fact]
    public void StopAfterSongWaitsForTheEndInsteadOfPausing()
    {
        var state = new SleepTimerRules.State
        {
            Running = true,
            RemainingSeconds = 1,
            TotalSeconds = 60,
            StopAfterSong = true,
            FadeOut = false,
        };
        var arrived = SleepTimerRules.Advance(state, playing: true);
        Assert.False(arrived.Pause);
        Assert.True(arrived.State.WaitingForSongEnd);
        Assert.Equal(20, arrived.State.WaitingFadeRemainingSeconds);

        var done = SleepTimerRules.OnSongCompleted(arrived.State);
        Assert.True(done.Pause);
        Assert.False(done.State.Running);
    }

    [Fact]
    public void WaitingPhaseFadesFromCurrentVolume()
    {
        var state = new SleepTimerRules.State
        {
            Running = true,
            RemainingSeconds = 0,
            TotalSeconds = 60,
            StopAfterSong = true,
            FadeOut = true,
            WaitingForSongEnd = true,
            WaitingFadeRemainingSeconds = 20,
        };
        var first = SleepTimerRules.Advance(state, playing: true);
        Assert.Equal(0.95, first.Factor, 9);
        var second = SleepTimerRules.Advance(first.State, playing: true);
        Assert.True(second.Factor < first.Factor);
        Assert.Equal(0.9, second.Factor, 9);
    }

    [Fact]
    public void SongCompletedOutsideWaitingPhaseDoesNotStop()
    {
        var running = new SleepTimerRules.State { Running = true, RemainingSeconds = 100, TotalSeconds = 600 };
        var tick = SleepTimerRules.OnSongCompleted(running);
        Assert.False(tick.Pause);
        Assert.True(tick.State.Running);
    }

    [Fact]
    public void CancelRestoresVolumeAndIdleTicksDoNothing()
    {
        var state = new SleepTimerRules.State
        {
            Running = true,
            RemainingSeconds = 5,
            TotalSeconds = 60,
            FadeOut = true,
        };
        var cancelled = SleepTimerRules.Cancel(state);
        Assert.False(cancelled.State.Running);
        Assert.Equal(1.0, cancelled.Factor, 9);
        Assert.False(cancelled.Pause);

        var off = SleepTimerRules.Advance(cancelled.State, playing: true);
        Assert.False(off.State.Running);
        Assert.Equal(5, off.State.RemainingSeconds);
        Assert.False(off.Pause);
    }
}
