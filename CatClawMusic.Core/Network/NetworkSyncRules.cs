namespace CatClawMusic.Core.Network;

/// <summary>
/// CatClaw Server 自动同步规则（对齐 Android <c>NetworkSyncScheduler</c> 的间隔语义）：
/// 间隔 0 = 关闭；从没同步过且已开启则立刻该跑；其余按「距上次成功同步是否超过间隔」判断。
/// </summary>
public static class NetworkSyncRules
{
    public const int OffMinutes = 0;

    /// <summary>可选间隔（分钟）：关闭 / 15 分钟 / 1 小时 / 6 小时 / 每天。</summary>
    public static IReadOnlyList<int> IntervalMinutes { get; } = Array.AsReadOnly(new[] { 0, 15, 60, 360, 1440 });

    /// <summary>与 <see cref="IntervalMinutes"/> 一一对应的下拉文案。</summary>
    public static IReadOnlyList<string> IntervalLabels { get; } = Array.AsReadOnly(new[]
    {
        "关闭", "每 15 分钟", "每小时", "每 6 小时", "每天",
    });

    public static int Normalize(int minutes) =>
        IntervalMinutes.Contains(minutes) ? minutes : OffMinutes;

    public static int IndexOf(int minutes)
    {
        int normalized = Normalize(minutes);
        for (int index = 0; index < IntervalMinutes.Count; index++)
        {
            if (IntervalMinutes[index] == normalized) return index;
        }
        return 0;
    }

    public static bool IsEnabled(int minutes) => Normalize(minutes) > 0;

    /// <summary>到达同步时间返回 true；关闭、或距上次成功同步不足一个间隔返回 false。</summary>
    public static bool ShouldSync(int intervalMinutes, long lastSyncUnixMs, DateTimeOffset now)
    {
        int interval = Normalize(intervalMinutes);
        if (interval <= 0) return false;
        if (lastSyncUnixMs <= 0) return true;

        DateTimeOffset last;
        try
        {
            last = DateTimeOffset.FromUnixTimeMilliseconds(lastSyncUnixMs);
        }
        catch (ArgumentOutOfRangeException)
        {
            return true;
        }

        return now - last >= TimeSpan.FromMinutes(interval);
    }

    /// <summary>设置页「上次同步」文案；0 表示还没有成功同步过。</summary>
    public static string LastSyncText(long lastSyncUnixMs)
    {
        if (lastSyncUnixMs <= 0) return "还没有自动同步过";
        try
        {
            DateTimeOffset time = DateTimeOffset.FromUnixTimeMilliseconds(lastSyncUnixMs).ToLocalTime();
            return $"上次同步：{time:MM-dd HH:mm}";
        }
        catch (ArgumentOutOfRangeException)
        {
            return "还没有自动同步过";
        }
    }
}
