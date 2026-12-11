using CatClawMusic.Core.Network;
using Xunit;

namespace CatClawMusic.Tests.Core;

public class NetworkSyncRulesTests
{
    [Fact]
    public void Normalize_KeepsKnownIntervals()
    {
        Assert.Equal(0, NetworkSyncRules.Normalize(-5));
        Assert.Equal(0, NetworkSyncRules.Normalize(7));
        Assert.Equal(15, NetworkSyncRules.Normalize(15));
        Assert.Equal(1440, NetworkSyncRules.Normalize(1440));
    }

    [Fact]
    public void IndexOf_MatchesLabels()
    {
        Assert.Equal(0, NetworkSyncRules.IndexOf(0));
        Assert.Equal(1, NetworkSyncRules.IndexOf(15));
        Assert.Equal(4, NetworkSyncRules.IndexOf(1440));
        Assert.Equal(0, NetworkSyncRules.IndexOf(999));
        Assert.Equal(NetworkSyncRules.IntervalMinutes.Count, NetworkSyncRules.IntervalLabels.Count);
    }

    [Fact]
    public void ShouldSync_DisabledNeverRuns()
    {
        Assert.False(NetworkSyncRules.ShouldSync(0, 0, DateTimeOffset.UtcNow));
    }

    [Fact]
    public void ShouldSync_FirstRunWhenNeverSynced()
    {
        Assert.True(NetworkSyncRules.ShouldSync(60, 0, DateTimeOffset.UtcNow));
    }

    [Fact]
    public void ShouldSync_RespectsInterval()
    {
        var now = DateTimeOffset.FromUnixTimeMilliseconds(1_000_000_000_000);
        long justNow = now.AddMinutes(-30).ToUnixTimeMilliseconds();
        long longAgo = now.AddHours(-2).ToUnixTimeMilliseconds();

        Assert.False(NetworkSyncRules.ShouldSync(60, justNow, now));
        Assert.True(NetworkSyncRules.ShouldSync(60, longAgo, now));
        Assert.True(NetworkSyncRules.ShouldSync(15, justNow, now));
    }

    [Fact]
    public void LastSyncText_HandlesNeverAndTimestamp()
    {
        Assert.Equal("还没有自动同步过", NetworkSyncRules.LastSyncText(0));
        string text = NetworkSyncRules.LastSyncText(1_700_000_000_000);
        Assert.Contains("上次同步：", text);
    }
}
