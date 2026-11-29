using CatClawMusic.Core.Playback;
using Xunit;

namespace CatClawMusic.Tests.Core;

public sealed class PositionInterpolatorTests
{
    [Fact]
    public void PauseFreezesAndResumeDoesNotCountPauseTime()
    {
        long now = 0;
        var interpolator = new PositionInterpolator(() => now);

        Assert.Equal(1000, interpolator.Sample(1000, isPlaying: true));
        now = 16;
        Assert.Equal(1016, interpolator.ValueAt());

        now = 1100;
        Assert.Equal(1000, interpolator.Sample(1000, isPlaying: false));
        now = 5100;
        Assert.Equal(1000, interpolator.Sample(1000, isPlaying: false));

        Assert.Equal(1000, interpolator.Sample(1000, isPlaying: true));
        now = 5116;
        Assert.Equal(1016, interpolator.ValueAt());
    }

    [Fact]
    public void RawDevicePositionUpdateReanchors()
    {
        long now = 0;
        var interpolator = new PositionInterpolator(() => now);

        Assert.Equal(1000, interpolator.Sample(1000, isPlaying: true));
        now = 48;
        Assert.Equal(1045, interpolator.Sample(1045, isPlaying: true));
        now = 64;
        Assert.Equal(1061, interpolator.ValueAt());
    }
}
