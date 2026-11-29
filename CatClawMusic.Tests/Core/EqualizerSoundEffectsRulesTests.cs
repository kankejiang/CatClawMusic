using CatClawMusic.Core.Equalizer;
using CatClawMusic.Core.Settings;
using Xunit;

namespace CatClawMusic.Tests.Core;

/// <summary>
/// 音效规则（低音/响度/环绕/淡入淡出）的纯函数闸门：
/// 刻度对齐 Android AudioFxSettings，且默认值必须是"全关"。
/// </summary>
public sealed class EqualizerSoundEffectsRulesTests
{
    [Fact]
    public void BassGainIsQuadraticAndClamped()
    {
        Assert.Equal(0.0, SoundEffectsRules.BassGainDb(0), 6);
        Assert.Equal(3.0, SoundEffectsRules.BassGainDb(50), 6);
        Assert.Equal(12.0, SoundEffectsRules.BassGainDb(100), 6);
        Assert.Equal(0.0, SoundEffectsRules.BassGainDb(-10), 6);
        Assert.Equal(12.0, SoundEffectsRules.BassGainDb(250), 6);

        double previous = -1;
        for (int amount = 0; amount <= 100; amount += 5)
        {
            double gain = SoundEffectsRules.BassGainDb(amount);
            Assert.True(gain > previous, "低音增益必须单调递增：" + amount);
            previous = gain;
        }
    }

    [Fact]
    public void LoudnessGainIsLinearToTenDbAndClamped()
    {
        Assert.Equal(0.0, SoundEffectsRules.LoudnessGainDb(0), 6);
        Assert.Equal(5.0, SoundEffectsRules.LoudnessGainDb(50), 6);
        Assert.Equal(10.0, SoundEffectsRules.LoudnessGainDb(100), 6);
        Assert.Equal(10.0, SoundEffectsRules.LoudnessGainDb(150), 6);
        Assert.Equal(0.0, SoundEffectsRules.LoudnessGainDb(-5), 6);
        // +6.0206dB 正好是 2 倍。
        Assert.Equal(2.0, SoundEffectsRules.LinearGain(6.020599913279624), 6);
        Assert.Equal(1.0, SoundEffectsRules.LinearGain(0), 9);
    }

    [Fact]
    public void SoftLimiterIsTransparentBelowKneeAndBoundedAbove()
    {
        Assert.Equal(0.5f, SoundEffectsRules.Limit(0.5f));
        Assert.Equal(-0.5f, SoundEffectsRules.Limit(-0.5f));
        Assert.Equal(SoundEffectsRules.LoudnessKnee, SoundEffectsRules.Limit(SoundEffectsRules.LoudnessKnee));

        float previous = 0;
        for (float input = 0f; input <= 3f; input += 0.1f)
        {
            float output = SoundEffectsRules.Limit(input);
            Assert.InRange(output, 0f, 1f);
            Assert.True(output >= previous - 1e-6f, "软限幅必须单调");
            previous = output;
        }
        Assert.True(SoundEffectsRules.Limit(-3f) < 0f, "负样本要保持符号");
        Assert.True(SoundEffectsRules.Limit(3f) > 0.95f, "拐点以上要压向 1 但不塌到 0.7");
    }

    [Fact]
    public void SpatialRulesWidenWithinRangeAndPreserveEnergy()
    {
        Assert.Equal(0.0, SoundEffectsRules.SpatialStrength(false));
        Assert.Equal(1.0, SoundEffectsRules.SpatialStrength(true));

        Assert.Equal(1.0, SoundEffectsRules.SpatialWidth(0), 6);
        Assert.Equal(1.4, SoundEffectsRules.SpatialWidth(0.5), 6);
        Assert.Equal(1.8, SoundEffectsRules.SpatialWidth(1.0), 6);
        Assert.Equal(1.8, SoundEffectsRules.SpatialWidth(5.0), 6);
        Assert.Equal(1.0, SoundEffectsRules.SpatialWidth(-1.0), 6);

        Assert.Equal(1.0, SoundEffectsRules.SpatialNormalization(1.0), 9);
        // mid/side 能量相当时，归一化后总能量与输入相同：norm²·(1+w²)/2 = 1。
        double width = SoundEffectsRules.SpatialWidth(1.0);
        double normalization = SoundEffectsRules.SpatialNormalization(width);
        Assert.Equal(1.0, normalization * normalization * (1 + width * width) / 2.0, 9);
    }

    [Fact]
    public void SpatialDelaySamplesAreSaneForEverySampleRate()
    {
        Assert.Equal(18, SoundEffectsRules.SpatialDelaySamples(44100));
        Assert.Equal(19, SoundEffectsRules.SpatialDelaySamples(48000));
        Assert.Equal(3, SoundEffectsRules.SpatialDelaySamples(8000));
        Assert.Equal(1, SoundEffectsRules.SpatialDelaySamples(1));
        Assert.Equal(64, SoundEffectsRules.SpatialDelaySamples(1_000_000));
    }

    [Fact]
    public void BassAndLoudnessFollowTheEqualizerMasterSwitch()
    {
        Assert.False(SoundEffectsRules.BassActive(equalizerEnabled: false, bassBoost: 80));
        Assert.True(SoundEffectsRules.BassActive(equalizerEnabled: true, bassBoost: 1));
        Assert.False(SoundEffectsRules.BassActive(equalizerEnabled: true, bassBoost: 0));
        Assert.False(SoundEffectsRules.BassActive(equalizerEnabled: true, bassBoost: -5));

        Assert.False(SoundEffectsRules.LoudnessActive(equalizerEnabled: false, loudness: 80));
        Assert.True(SoundEffectsRules.LoudnessActive(equalizerEnabled: true, loudness: 1));
        Assert.False(SoundEffectsRules.LoudnessActive(equalizerEnabled: true, loudness: 0));
    }

    [Fact]
    public void SettingsDefaultsAreAllOff()
    {
        var settings = SoundEffectsSettings.Default;
        Assert.False(settings.Enabled);
        Assert.Equal(0, settings.BassBoost);
        Assert.Equal(0, settings.Loudness);
        Assert.False(settings.Spatial);
        Assert.False(settings.Crossfade);
        Assert.Equal(PlaybackFadeRules.DefaultWindowSeconds, settings.CrossfadeSeconds);
        Assert.False(settings.BassActive);
        Assert.False(settings.LoudnessActive);

        // AppSettings 的新字段默认值同样是关，升级后不应突然改听感。
        var app = new AppSettings();
        Assert.Equal(0, app.BassBoost);
        Assert.Equal(0, app.Loudness);
        Assert.False(app.SpatialEnabled);
        Assert.False(app.CrossfadeEnabled);
        Assert.Equal(PlaybackFadeRules.DefaultWindowSeconds, app.CrossfadeSeconds);
    }

    [Fact]
    public void SettingsNormalizeClampsDirtyValues()
    {
        var raw = new SoundEffectsSettings
        {
            Enabled = true,
            BassBoost = 250,
            Loudness = -20,
            Spatial = true,
            Crossfade = true,
            CrossfadeSeconds = 99,
        };
        var normalized = raw.Normalized();
        Assert.Equal(100, normalized.BassBoost);
        Assert.Equal(0, normalized.Loudness);
        Assert.Equal(PlaybackFadeRules.MaxWindowSeconds, normalized.CrossfadeSeconds);
        Assert.True(normalized.BassActive);
        Assert.False(normalized.LoudnessActive);

        var negative = new SoundEffectsSettings { CrossfadeSeconds = -3 }.Normalized();
        Assert.Equal(0, negative.CrossfadeSeconds);
    }

    [Fact]
    public void SettingsMapFromAppSettings()
    {
        var app = new AppSettings
        {
            EqualizerEnabled = true,
            BassBoost = 40,
            Loudness = 60,
            SpatialEnabled = true,
            CrossfadeEnabled = true,
            CrossfadeSeconds = 6,
        };
        var mapped = SoundEffectsSettings.FromAppSettings(app);
        Assert.True(mapped.Enabled);
        Assert.Equal(40, mapped.BassBoost);
        Assert.Equal(60, mapped.Loudness);
        Assert.True(mapped.Spatial);
        Assert.True(mapped.Crossfade);
        Assert.Equal(6, mapped.CrossfadeSeconds);

        var dirty = SoundEffectsSettings.FromAppSettings(new AppSettings
        {
            BassBoost = 900,
            Loudness = -3,
            CrossfadeSeconds = 120,
        });
        Assert.Equal(100, dirty.BassBoost);
        Assert.Equal(0, dirty.Loudness);
        Assert.Equal(PlaybackFadeRules.MaxWindowSeconds, dirty.CrossfadeSeconds);
    }

    [Fact]
    public void FadeWindowClampsToTwelveSeconds()
    {
        Assert.Equal(PlaybackFadeRules.DefaultWindowSeconds, 4);
        Assert.Equal(4, PlaybackFadeRules.ClampWindowSeconds(4));
        Assert.Equal(0, PlaybackFadeRules.ClampWindowSeconds(-5));
        Assert.Equal(PlaybackFadeRules.MaxWindowSeconds, PlaybackFadeRules.ClampWindowSeconds(99));
        Assert.Equal(12, PlaybackFadeRules.MaxWindowSeconds);
    }

    [Fact]
    public void FadeStartsAtZeroWhenEnabledAndUnityWhenOff()
    {
        FadeTick off = PlaybackFadeRules.OnSongChanged(enabled: false, windowSeconds: 4);
        Assert.Equal(1.0, off.Factor, 6);
        Assert.Equal(FadePhase.Idle, off.Phase);

        FadeTick zeroWindow = PlaybackFadeRules.OnSongChanged(enabled: true, windowSeconds: 0);
        Assert.Equal(1.0, zeroWindow.Factor, 6);
        Assert.Equal(FadePhase.Idle, zeroWindow.Phase);

        FadeTick on = PlaybackFadeRules.OnSongChanged(enabled: true, windowSeconds: 4);
        Assert.Equal(0.0, on.Factor, 6);
        Assert.Equal(FadePhase.FadingIn, on.Phase);
    }

    [Fact]
    public void FadeInAdvancesMonotonicallyAndEndsIdle()
    {
        const double window = 2.0;
        double previous = -1;
        bool sawIdle = false;
        for (double elapsed = 0; elapsed <= window + 0.5; elapsed += 0.25)
        {
            FadeTick tick = PlaybackFadeRules.Advance(
                FadePhase.FadingIn, elapsed, positionSeconds: 0, durationSeconds: 180, windowSeconds: 2);
            Assert.InRange(tick.Factor, 0.0, 1.0);
            Assert.True(tick.Factor >= previous - 1e-9, "淡入系数必须单调不减");
            previous = tick.Factor;
            if (tick.Phase == FadePhase.Idle)
            {
                sawIdle = true;
                Assert.Equal(1.0, tick.Factor, 6);
            }
        }
        Assert.True(sawIdle, "淡入走完必须回到 Idle");
    }

    [Fact]
    public void FadeOutFollowsRemainingTimeAndHandlesUnknownDuration()
    {
        FadeTick half = PlaybackFadeRules.Advance(
            FadePhase.Idle, elapsedInPhaseSeconds: 0, positionSeconds: 98, durationSeconds: 100, windowSeconds: 4);
        Assert.Equal(FadePhase.FadingOut, half.Phase);
        Assert.Equal(0.5, half.Factor, 6);

        FadeTick ended = PlaybackFadeRules.Advance(
            FadePhase.FadingOut, 0, positionSeconds: 100, durationSeconds: 100, windowSeconds: 4);
        Assert.Equal(0.0, ended.Factor, 6);
        Assert.Equal(FadePhase.FadingOut, ended.Phase);

        FadeTick unknown = PlaybackFadeRules.Advance(
            FadePhase.Idle, 0, positionSeconds: 10, durationSeconds: 0, windowSeconds: 4);
        Assert.Equal(1.0, unknown.Factor, 6);
        Assert.Equal(FadePhase.Idle, unknown.Phase);
    }

    [Fact]
    public void SeekingBackCancelsFadeOut()
    {
        FadeTick back = PlaybackFadeRules.Advance(
            FadePhase.FadingOut, elapsedInPhaseSeconds: 1, positionSeconds: 30, durationSeconds: 100, windowSeconds: 4);
        Assert.Equal(1.0, back.Factor, 6);
        Assert.Equal(FadePhase.Idle, back.Phase);
    }

    [Fact]
    public void FadeVolumeMultipliesUserVolumeAndClamps()
    {
        Assert.Equal(0.4, PlaybackFadeRules.VolumeOf(0.8f, 0.5), 6);
        Assert.Equal(1.0, PlaybackFadeRules.VolumeOf(2.0f, 0.8), 6);
        Assert.Equal(0.0, PlaybackFadeRules.VolumeOf(0.8f, 0.0), 6);
        Assert.Equal(0.0, PlaybackFadeRules.VolumeOf(-1.0f, 0.5), 6);
    }
}
