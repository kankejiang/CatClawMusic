using CatClawMusic.Core.Equalizer;
using Xunit;

namespace CatClawMusic.Tests.Core;

public class EqualizerRulesTests
{
    [Fact]
    public void LabelsReadLikeAudioGearsReadThem()
    {
        Assert.Equal("60Hz", EqualizerRules.Label(60));
        Assert.Equal("250Hz", EqualizerRules.Label(250));
        Assert.Equal("1kHz", EqualizerRules.Label(1000));
        Assert.Equal("12kHz", EqualizerRules.Label(12000));
        Assert.Equal(new[] { "60Hz", "250Hz", "1kHz", "4kHz", "12kHz" },
            EqualizerRules.Labels(EqualizerRules.NativeFrequencies));
    }

    [Fact]
    public void PresetResamplesOnLogFrequencyNotLinear()
    {
        var gains = EqualizerRules.GainsForPreset("rock", EqualizerRules.NativeFrequencies);
        Assert.Equal(5, gains.Length);
        Assert.InRange(gains[0], 5.12, 5.16);
        Assert.Equal(11.0, gains[4], 3);
        Assert.True(Math.Abs(gains[0] - 6.4) > 0.5, "对数插值不该退化成线性");
    }

    [Fact]
    public void OutOfRangeBandsTakeTheEndInsteadOfExtrapolating()
    {
        var gains = EqualizerRules.GainsForPreset("rock", new[] { 10, 31, 1000, 16000, 40000 });
        Assert.Equal(8.0, gains[0], 3);
        Assert.Equal(11.0, gains[4], 3);
    }

    [Fact]
    public void MillibelsAreClampedToWhatTheDeviceActuallyOffers()
    {
        Assert.Equal(1500, EqualizerRules.ToMillibels(20.0, (short)-1500, (short)1500));
        Assert.Equal(-1500, EqualizerRules.ToMillibels(-99.0, (short)-1500, (short)1500));
        Assert.Equal(500, EqualizerRules.ToMillibels(5.0, (short)-1500, (short)1500));
        Assert.Equal(300, EqualizerRules.ToMillibels(9.0, (short)300, (short)-300));
    }

    [Fact]
    public void GainsRoundTripThroughThePrefsString()
    {
        var gains = new[] { 0.0, 5.5, -2.0, 11.0, 3.25 };
        string raw = EqualizerRules.EncodeGains(gains);
        Assert.Equal("0,5.5,-2,11,3.3", raw);
        var back = EqualizerRules.DecodeGains(raw, 5);
        Assert.Equal(0.0, back[0], 3);
        Assert.Equal(5.5, back[1], 3);
        Assert.Equal(-2.0, back[2], 3);
    }

    [Fact]
    public void DecodingMissingOrShorterDataFillsZerosNotCrashes()
    {
        Assert.Equal(5, EqualizerRules.DecodeGains("", 5).Length);
        Assert.Equal(0.0, EqualizerRules.DecodeGains("", 5)[3], 3);
        Assert.Equal(new[] { 3.0, 4.0, 0.0, 0.0, 0.0 }, EqualizerRules.DecodeGains("3,4", 5));
    }

    [Fact]
    public void EveryPresetHasTenBandsAndStaysInTheUiRange()
    {
        foreach (var (key, gains) in EqualizerRules.Presets)
        {
            Assert.Equal(10, gains.Length);
            Assert.All(gains, gain => Assert.InRange(gain, -12.0, 12.0));
            Assert.False(string.IsNullOrWhiteSpace(key));
        }
        Assert.Equal(9, EqualizerRules.PresetKeys.Count);
        Assert.Equal("custom", EqualizerRules.PresetKeys[0]);
        foreach (string key in EqualizerRules.PresetKeys.Where(k => k != "custom"))
            Assert.True(EqualizerRules.Presets.ContainsKey(key), $"{key} 没有对应预设");
    }

    [Fact]
    public void UnknownPresetFallsBackToFlatAndGainClampHandlesInvertedRanges()
    {
        Assert.Equal(new double[5], EqualizerRules.GainsForPreset("nope", EqualizerRules.NativeFrequencies));
        Assert.Equal(12.0, EqualizerRules.ClampGain(99));
        Assert.Equal(-12.0, EqualizerRules.ClampGain(-99));
        Assert.Equal(4.0, EqualizerRules.ClampGain(4, 12, -12));
    }
}
