using CatClawMusic.Core.Netease;
using Xunit;

namespace CatClawMusic.Tests.Core;

public sealed class OnlineQualityTests
{
    [Fact]
    public void LadderStartsAtPreferredAndNeverUpgrades()
    {
        Assert.Equal(
            new[] { OnlineQuality.Jyeffect, OnlineQuality.Hires, OnlineQuality.Lossless, OnlineQuality.Exhigh, OnlineQuality.Standard },
            OnlineQuality.Jyeffect.Ladder());
        Assert.Equal(
            new[] { OnlineQuality.Standard },
            OnlineQuality.Standard.Ladder());
    }

    [Fact]
    public void AnonymousRequestsClampLosslessAndAbove()
    {
        Assert.Equal(OnlineQuality.Exhigh, OnlineQuality.Lossless.ForRequest(false));
        Assert.Equal(OnlineQuality.Exhigh, OnlineQuality.Hires.ForRequest(false));
        Assert.Equal(OnlineQuality.Lossless, OnlineQuality.Lossless.ForRequest(true));
        Assert.Equal(OnlineQuality.Standard, OnlineQuality.Standard.ForRequest(false));
    }

    [Fact]
    public void CycleWrapsBackToStandard()
    {
        Assert.Equal(OnlineQuality.Standard, OnlineQuality.Jyeffect.Next());
        Assert.Equal(OnlineQuality.Lossless, OnlineQuality.Exhigh.Next());
        Assert.Equal("lossless", OnlineQuality.Lossless.EapiLevel());
        Assert.Equal(999_000, OnlineQuality.Hires.WebBitrate());
    }
}
