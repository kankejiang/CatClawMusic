namespace CatClawMusic.Core.Equalizer;

/// <summary>淡入淡出的相位，与 Android <c>CrossfadePhase</c> / C# 旧版 <c>Xfade*</c> 一一对应。</summary>
public enum FadePhase
{
    Idle,
    FadingIn,
    FadingOut,
}

/// <summary>一次推进的结果：乘在用户音量上的系数与相位。</summary>
public readonly record struct FadeTick(double Factor, FadePhase Phase);

/// <summary>
/// 淡入淡出的纯规则 —— 逐条对齐 Android <c>core/playback/CrossfadeRules.kt</c>
/// （放在 Core/Equalizer 是因为本轮只允许改音效目录；它本来就是"播放效果"那一栏）。
///
/// 说清楚它**不是**真正的交叉淡化：本端与 Android/C# 一样只有一个播放器，做的是
/// "尾段淡出 + 新曲淡入"，两首歌不会同时出声。所以窗口长度是"各淡多少秒"，
/// 不是重叠秒数 —— 界面上别写"重叠 4 秒"那种话。
///
/// 两条时间轴故意不同：
/// - 淡入按**墙钟**推进（新曲刚开播，位置与墙钟等价，但用墙钟不受 seek 干扰）；
/// - 淡出按**剩余时长**推进（用户把进度拖回中段时，淡出要能自己取消）。
/// </summary>
public static class PlaybackFadeRules
{
    public const int DefaultWindowSeconds = 4;
    public const int MaxWindowSeconds = 12;

    public static int ClampWindowSeconds(int seconds) => Math.Clamp(seconds, 0, MaxWindowSeconds);

    /// <summary>换曲那一刻的起始状态：没开就直接满音量，别留个淡入把开头吃掉。</summary>
    public static FadeTick OnSongChanged(bool enabled, int windowSeconds) =>
        enabled && ClampWindowSeconds(windowSeconds) > 0
            ? new FadeTick(0.0, FadePhase.FadingIn)
            : new FadeTick(1.0, FadePhase.Idle);

    /// <summary>
    /// 推进一次。
    /// </summary>
    /// <param name="phase">当前相位。</param>
    /// <param name="elapsedInPhaseSeconds">进入当前相位后经过的墙钟秒数（淡入用）。</param>
    /// <param name="positionSeconds">当前播放位置；<paramref name="durationSeconds"/> 未知时不做淡出。</param>
    /// <param name="durationSeconds">当前曲目时长，&lt;= 0 表示未知（直播/未就绪）。</param>
    /// <param name="windowSeconds">淡入/淡出窗口秒数，0 = 关闭。</param>
    public static FadeTick Advance(
        FadePhase phase,
        double elapsedInPhaseSeconds,
        double positionSeconds,
        double durationSeconds,
        int windowSeconds)
    {
        double window = ClampWindowSeconds(windowSeconds);
        if (window <= 0) return new FadeTick(1.0, FadePhase.Idle);

        if (phase == FadePhase.FadingIn)
        {
            double factor = Math.Min(1.0, Math.Max(0.0, elapsedInPhaseSeconds) / window);
            return factor >= 1.0
                ? new FadeTick(1.0, FadePhase.Idle)
                : new FadeTick(factor, FadePhase.FadingIn);
        }

        if (durationSeconds <= 0) return new FadeTick(1.0, FadePhase.Idle);

        double remaining = durationSeconds - Math.Max(0.0, positionSeconds);
        if (remaining <= window)
        {
            // 含"已经到头"：淡到 0 就是这条曲线的极限，切歌回调随即把新曲置成淡入。
            return new FadeTick(Math.Max(0.0, remaining / window), FadePhase.FadingOut);
        }

        // 用户把进度拖回中段（或从中间恢复播放）→ 取消淡出，回到满音量。
        return new FadeTick(1.0, FadePhase.Idle);
    }

    /// <summary>实际写播放器的音量 = 用户音量 × 系数；两端都夹在 0..1，超出的部分没有意义。</summary>
    public static float VolumeOf(float userVolume, double factor) =>
        (float)Math.Clamp(userVolume * factor, 0.0, 1.0);
}
