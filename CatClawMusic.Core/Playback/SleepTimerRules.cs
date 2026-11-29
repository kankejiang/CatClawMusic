namespace CatClawMusic.Core.Playback;

/// <summary>
/// 睡眠定时的纯规则，逐条对齐 Android <c>core/playback/SleepTimerRules.kt</c>。
///
/// 三条容易写错的约束都在单元测试里钉住：
/// 1. 淡出必须单调下降，倒计时阶段用 <c>remaining / 20</c>，等待曲末阶段用进入等待后的秒数；
/// 2. 开了「播完当前歌曲」时，到点不能立刻暂停，要等当前曲目结束；
/// 3. 到点暂停之后系数必须回 1.0，不能把用户下次播放的音量停在淡出尾巴上。
/// </summary>
public static class SleepTimerRules
{
    /// <summary>淡出窗口（秒），与 Android 同值。</summary>
    public const int FadeOutSeconds = 20;

    public sealed record State
    {
        public bool Running { get; init; }
        public int RemainingSeconds { get; init; }
        public int TotalSeconds { get; init; }
        public bool StopAfterSong { get; init; }
        public bool FadeOut { get; init; }
        public bool WaitingForSongEnd { get; init; }
        public int WaitingFadeRemainingSeconds { get; init; }
    }

    /// <summary><paramref name="Factor"/> 是乘在用户音量上的淡出系数；<paramref name="Pause"/> 表示此刻该暂停。</summary>
    public sealed record Tick(State State, double Factor, bool Pause);

    public static State Start(int minutes, bool stopAfterSong, bool fadeOut)
    {
        int total = Math.Clamp(minutes, 1, 24 * 60) * 60;
        return new State
        {
            Running = true,
            RemainingSeconds = total,
            TotalSeconds = total,
            StopAfterSong = stopAfterSong,
            FadeOut = fadeOut,
        };
    }

    public static Tick Cancel(State state) =>
        new(state with { Running = false, WaitingForSongEnd = false }, 1.0, false);

    public static Tick Advance(State state, bool playing)
    {
        if (!state.Running) return new Tick(state, 1.0, false);

        if (state.WaitingForSongEnd)
        {
            if (!state.FadeOut) return new Tick(state, 1.0, false);
            int left = Math.Max(0, state.WaitingFadeRemainingSeconds - 1);
            return new Tick(
                state with { WaitingFadeRemainingSeconds = left },
                left / (double)FadeOutSeconds,
                false);
        }

        int remaining = state.RemainingSeconds - 1;
        bool faded = state.FadeOut && remaining is >= 1 and <= FadeOutSeconds;
        double factor = faded ? remaining / (double)FadeOutSeconds : 1.0;

        if (remaining > 0)
        {
            return new Tick(state with { RemainingSeconds = remaining }, factor, false);
        }

        if (state.StopAfterSong && playing)
        {
            // 到点但歌还没唱完：进等待阶段，并从此刻音量重新起一段 20 秒淡出，衔接处不跳变。
            return new Tick(
                state with
                {
                    RemainingSeconds = 0,
                    WaitingForSongEnd = true,
                    WaitingFadeRemainingSeconds = FadeOutSeconds,
                },
                1.0,
                false);
        }

        return new Tick(
            state with { Running = false, RemainingSeconds = 0, WaitingForSongEnd = false },
            1.0,
            true);
    }

    /// <summary>歌曲播完时调用：只有处于等待阶段才暂停，否则交给自动下一曲。</summary>
    public static Tick OnSongCompleted(State state) =>
        state.Running && state.WaitingForSongEnd
            ? new Tick(state with { Running = false, WaitingForSongEnd = false }, 1.0, true)
            : new Tick(state, 1.0, false);
}
