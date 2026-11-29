using CatClawMusic.Core.Settings;

namespace CatClawMusic.Core.Equalizer;

/// <summary>
/// 音效面板（低音增强 / 响度补偿 / 虚拟环绕 / 淡入淡出）的纯规则。
///
/// 参数刻度逐条对齐 Android <c>AudioFxSettings</c>：
/// - <see cref="BassBoost"/> / <see cref="Loudness"/>：0..100 整数
///   （原生 BassBoost strength 0..1000 的十分之一，LoudnessEnhancer targetGain 0..1000 mB）；
/// - <see cref="Spatial"/>：开关（原生 Virtualizer 固定 strength 1000 + binaural）；
/// - <see cref="Crossfade"/>：开关 + 0..12 秒窗口（<c>CrossfadeRules.MAX_WINDOW_SEC</c>）。
///
/// 两条 Android 语义必须保留：
/// 1. 低音/响度受**均衡器总开关**管（`AndroidAudioFx.apply` 里是 `settings.enabled && ...`），
///    环绕与淡入淡出不看总开关 —— 它们和频段曲线是两件事；
/// 2. 默认**全关**。音效一旦默认生效，用户听到的是"被改过的声音"却不知道为什么。
/// </summary>
public static class SoundEffectsRules
{
    /// <summary>低音/响度滑杆的满刻度。</summary>
    public const int MaxPercent = 100;

    /// <summary>低音搁架中心频率（Hz）。Android 原生 BassBoost 的拐点不公开，取听感常用的 150Hz。</summary>
    public const double BassShelfCutoffHz = 150.0;

    /// <summary>低音搁架斜率，0.7 比 1.0 更平缓，推满也不容易出现"轰头"。</summary>
    public const float BassShelfSlope = 0.7f;

    /// <summary>低音增强满刻度的低频增益（dB）。原生强度无 dB 刻度，按听感取 12dB 上限。</summary>
    public const double BassMaxGainDb = 12.0;

    /// <summary>响度补偿满刻度增益（dB）。Android <c>loudness * 10</c> mB 正好等于 0..10dB。</summary>
    public const double LoudnessMaxGainDb = 10.0;

    /// <summary>响度补偿后的软限幅拐点：低于它的样本原样通过，避免无谓的失真。</summary>
    public const float LoudnessKnee = 0.7f;

    /// <summary>虚拟环绕的最大侧向展开量（1.0 = 左/右声道差放大到 1.8 倍）。</summary>
    public const double SpatialMaxWidth = 0.8;

    /// <summary>Haas 延迟（秒）：只延迟 side 分量，mid 不动，单声道兼容性不受影响。</summary>
    public const double SpatialDelaySeconds = 0.0004;

    /// <summary>暂停前把音量淡到 0 的时长（秒），用于消除暂停/恢复的爆音。</summary>
    public const double PauseFadeSeconds = 0.15;

    /// <summary>恢复播放时淡回满音量的时长（秒）。</summary>
    public const double ResumeFadeSeconds = 0.12;

    public static int ClampPercent(int amount) => Math.Clamp(amount, 0, MaxPercent);

    public static int ClampCrossfadeSeconds(int seconds) =>
        Math.Clamp(seconds, 0, PlaybackFadeRules.MaxWindowSeconds);

    /// <summary>
    /// 低音增强强度 → 低架增益（dB）。用平方曲线而不是线性：0..30 这一大段更细腻，
    /// 推满才是 +12dB，避免"滑一格拉到底"。
    /// </summary>
    public static double BassGainDb(int amount)
    {
        double t = ClampPercent(amount) / (double)MaxPercent;
        return BassMaxGainDb * t * t;
    }

    /// <summary>响度补偿强度 → 线性增益（dB）。与原生 LoudnessEnhancer 同刻度：100 → +10dB。</summary>
    public static double LoudnessGainDb(int amount) =>
        LoudnessMaxGainDb * ClampPercent(amount) / MaxPercent;

    public static double LinearGain(double db) => Math.Pow(10.0, db / 20.0);

    /// <summary>
    /// 软限幅：拐点以下原样通过，以上用 tanh 平滑压到 1.0。
    /// 响度补偿是纯增益，不压一下会直接硬削波（数字音频里那是刺耳的高频噪声）。
    /// </summary>
    public static float Limit(float sample)
    {
        float magnitude = Math.Abs(sample);
        if (magnitude <= LoudnessKnee) return sample;
        float over = (magnitude - LoudnessKnee) / (1.0f - LoudnessKnee);
        float limited = LoudnessKnee + (1.0f - LoudnessKnee) * (float)Math.Tanh(over);
        return MathF.CopySign(limited, sample);
    }

    /// <summary>虚拟环绕开关 → 强度 0/1（Android 是开关型，固定 strength 1000）。</summary>
    public static double SpatialStrength(bool enabled) => enabled ? 1.0 : 0.0;

    /// <summary>强度 0..1 → 侧向展开倍数。强度 0 时宽度为 1（= 原样）。</summary>
    public static double SpatialWidth(double strength)
    {
        double clamped = Math.Clamp(strength, 0.0, 1.0);
        return 1.0 + SpatialMaxWidth * clamped;
    }

    /// <summary>
    /// 展开后的总能量归一化系数：mid/side 能量相当时按 <c>1/√((1+w²)/2)</c> 缩放，
    /// 让"开了环绕"只是声场变宽，而不是整体变响（Virtualizer 同理）。
    /// </summary>
    public static double SpatialNormalization(double width)
    {
        if (width <= 0) return 1.0;
        return 1.0 / Math.Sqrt((1.0 + width * width) / 2.0);
    }

    /// <summary>Haas 延迟样本数（至少 1 个样本，最多 64，避免低采样率下过度延迟）。</summary>
    public static int SpatialDelaySamples(int sampleRate)
    {
        int samples = (int)Math.Round(Math.Max(1, sampleRate) * SpatialDelaySeconds);
        return Math.Clamp(samples, 1, 64);
    }

    /// <summary>低音是否真的参与处理：原件受均衡器总开关约束。</summary>
    public static bool BassActive(bool equalizerEnabled, int bassBoost) =>
        equalizerEnabled && ClampPercent(bassBoost) > 0;

    /// <summary>响度是否真的参与处理：同样受均衡器总开关约束。</summary>
    public static bool LoudnessActive(bool equalizerEnabled, int loudness) =>
        equalizerEnabled && ClampPercent(loudness) > 0;
}

/// <summary>音效面板的可持久化状态（与 <see cref="AppSettings"/> 同源，默认值全关）。</summary>
public sealed record SoundEffectsSettings
{
    /// <summary>均衡器总开关（低音/响度受它约束，对齐 Android <c>AudioFxSettings.enabled</c>）。</summary>
    public bool Enabled { get; init; }

    /// <summary>低音增强强度 0..100，0 = 关。</summary>
    public int BassBoost { get; init; }

    /// <summary>响度补偿强度 0..100，0 = 关。</summary>
    public int Loudness { get; init; }

    /// <summary>虚拟环绕开关（独立于均衡器总开关）。</summary>
    public bool Spatial { get; init; }

    /// <summary>淡入淡出开关：尾段淡出 + 新曲淡入，两首歌不重叠。</summary>
    public bool Crossfade { get; init; }

    /// <summary>淡入淡出窗口秒数（0..12，默认 4）。</summary>
    public int CrossfadeSeconds { get; init; } = PlaybackFadeRules.DefaultWindowSeconds;

    /// <summary>全关：默认不改变任何听感（升级后不会突然"被调过音"）。</summary>
    public static SoundEffectsSettings Default { get; } = new();

    /// <summary>把越界的滑杆值夹回合法区间；下载/设置页读回的脏数据也能安全应用。</summary>
    public SoundEffectsSettings Normalized() => this with
    {
        BassBoost = SoundEffectsRules.ClampPercent(BassBoost),
        Loudness = SoundEffectsRules.ClampPercent(Loudness),
        CrossfadeSeconds = SoundEffectsRules.ClampCrossfadeSeconds(CrossfadeSeconds),
    };

    public bool BassActive => SoundEffectsRules.BassActive(Enabled, BassBoost);

    public bool LoudnessActive => SoundEffectsRules.LoudnessActive(Enabled, Loudness);

    /// <summary>从设置模型映射；UI 由接线方调用，避免播放服务直接认识 AppSettings。</summary>
    public static SoundEffectsSettings FromAppSettings(AppSettings settings) => new()
    {
        Enabled = settings.EqualizerEnabled,
        BassBoost = SoundEffectsRules.ClampPercent(settings.BassBoost),
        Loudness = SoundEffectsRules.ClampPercent(settings.Loudness),
        Spatial = settings.SpatialEnabled,
        Crossfade = settings.CrossfadeEnabled,
        CrossfadeSeconds = SoundEffectsRules.ClampCrossfadeSeconds(settings.CrossfadeSeconds),
    };
}
