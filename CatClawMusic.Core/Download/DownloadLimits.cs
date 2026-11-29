namespace CatClawMusic.Core.Download;

/// <summary>
/// 下载限速的纯算术 —— 逐行对齐 Android <c>core/download/DownloadLimits.kt</c>。
///
/// 两个容易写错、真机上又很难发现的点：
/// 1. <c>0 = 不限</c> 而不是「限 0」：后者会把下载彻底卡死，而界面上两档只差一个数字；
/// 2. 限速按**本次会话**写入的字节算，不能按文件总进度算：续传时拿含上次已下部分的
///    <c>written</c> 去算，第一次循环就会 sleep 出几十秒，表现成「点了续传就不动」。
/// </summary>
public static class DownloadLimits
{
    /// <summary>限速档位（KB/s），0 = 不限。与 Android <c>SPEED_STEPS_KBPS</c> 同值。</summary>
    public static readonly IReadOnlyList<int> SpeedStepsKbps = new[] { 0, 256, 512, 1024, 2048, 4096 };

    /// <summary>KB/s → 字节/秒。0 与负数都表示不限（返回 0）。</summary>
    public static long SpeedBytesPerSecond(int kbps) => kbps > 0 ? kbps * 1024L : 0L;

    /// <summary>不在档位里的值一律归 0（不限），避免界面档位与实际速率对不上。</summary>
    public static int NormalizeSpeedKbps(int kbps) => SpeedStepsKbps.Contains(kbps) ? kbps : 0;

    /// <summary>点一下切到下一档；到头回到「不限」，与 Android <c>nextSpeedKbps</c> 同语义。</summary>
    public static int NextSpeedKbps(int kbps)
    {
        int current = NormalizeSpeedKbps(kbps);
        for (int i = 0; i < SpeedStepsKbps.Count; i++)
        {
            if (SpeedStepsKbps[i] != current) continue;
            return SpeedStepsKbps[(i + 1) % SpeedStepsKbps.Count];
        }
        return 0;
    }

    /// <summary>
    /// 还该等多少毫秒（0 = 不用等）。
    ///
    /// 按累计值算而不是逐块各睡一次：块大小由网络决定（可能一次 1KB、也可能 80KB），
    /// 逐块算会让实际均速随块大小漂移。
    /// </summary>
    /// <param name="sessionBytes">本次会话写入的字节数（<b>不含</b>续传时上次留下的部分）。</param>
    /// <param name="elapsedMs">本次会话已花掉的时间。</param>
    /// <param name="bytesPerSecond">限速字节/秒，0 表示不限。</param>
    public static long ThrottleDelayMs(long sessionBytes, long elapsedMs, long bytesPerSecond)
    {
        if (bytesPerSecond <= 0 || sessionBytes <= 0) return 0;
        long expected = sessionBytes * 1000 / bytesPerSecond;
        long elapsed = Math.Max(0, elapsedMs);
        return Math.Max(0, expected - elapsed);
    }
}
