using CatClawMusic.Core.Equalizer;
using CatClawMusic.Data.Audio;
using NAudio.Wave;
using Xunit;

namespace CatClawMusic.Tests.Data;

/// <summary>
/// DSP 处理器（低音/响度/环绕/淡入淡出）的离线验证：合成正弦与常量信号在内存里过一遍链路，
/// 断言增益方向、限幅边界、能量量级、淡入淡出单调性。不依赖声卡，也不需要 WASAPI 设备。
/// </summary>
public sealed class AudioDspTests
{
    private const int SampleRate = 48000;

    [Fact]
    public void BassBoostRaisesLowTonesAndLeavesHighTonesAlone()
    {
        float[] low = Tone(100, frames: SampleRate, amplitude: 0.2);
        double off = Rms(ReadAll(new BassBoostSampleProvider(new BufferSampleProvider(low, 2), false, 12), low.Length), skip: 4800, channels: 2);
        double on = Rms(ReadAll(new BassBoostSampleProvider(new BufferSampleProvider(low, 2), true, 12), low.Length), skip: 4800, channels: 2);
        Assert.True(on > off * 1.8, $"低音 100Hz 应被明显抬升：off={off:0.###} on={on:0.###}");

        float[] high = Tone(8000, frames: SampleRate, amplitude: 0.2);
        double highOff = Rms(ReadAll(new BassBoostSampleProvider(new BufferSampleProvider(high, 2), false, 12), high.Length), skip: 4800, channels: 2);
        double highOn = Rms(ReadAll(new BassBoostSampleProvider(new BufferSampleProvider(high, 2), true, 12), high.Length), skip: 4800, channels: 2);
        Assert.True(highOn < highOff * 1.5, $"低音搁架不该明显改变 8kHz：off={highOff:0.###} on={highOn:0.###}");
    }

    [Fact]
    public void BassBoostDisabledIsBitTransparent()
    {
        float[] payload = Tone(440, frames: 2048, amplitude: 0.3);
        var provider = new BassBoostSampleProvider(new BufferSampleProvider(payload, 2), false, 12);
        float[] output = ReadAll(provider, payload.Length);
        Assert.Equal(payload, output);
    }

    [Fact]
    public void LoudnessCompensationRaisesLevelAndLimitsPeaks()
    {
        float[] quiet = Tone(1000, frames: SampleRate / 2, amplitude: 0.1);
        var loud = new LoudnessSampleProvider(new BufferSampleProvider(quiet, 2), true, 10.0);
        float[] output = ReadAll(loud, quiet.Length);

        double inputRms = Rms(quiet, skip: 0, channels: 2);
        double outputRms = Rms(output, skip: 0, channels: 2);
        double ratio = outputRms / inputRms;
        // +10dB 约 3.162 倍；软限幅只影响 0.316 以上的峰值，RMS 误差放宽到 ±15%。
        Assert.InRange(ratio, 2.7, 3.6);
        Assert.True(Peak(output) <= 1.0f, "软限幅必须把峰值挡在 0dBFS 以内");
    }

    [Fact]
    public void LoudnessLimiterClipsSmoothlyInsteadOfHardClipping()
    {
        float[] hot = Tone(1000, frames: 2048, amplitude: 0.5);
        var loud = new LoudnessSampleProvider(new BufferSampleProvider(hot, 2), true, 10.0);
        float[] output = ReadAll(loud, hot.Length);

        Assert.True(Peak(output) <= 1.0f);
        Assert.True(Peak(output) > 0.9f, "该压到 1 附近而不是保守地砍一半");
        Assert.All(output, sample => Assert.False(float.IsNaN(sample) || float.IsInfinity(sample)));
    }

    [Fact]
    public void LoudnessDisabledIsBitTransparent()
    {
        float[] payload = Tone(1000, frames: 1024, amplitude: 0.2);
        var provider = new LoudnessSampleProvider(new BufferSampleProvider(payload, 2), false, 10.0);
        Assert.Equal(payload, ReadAll(provider, payload.Length));
    }

    [Fact]
    public void SpatialIsPassthroughForMonoAndWhenDisabled()
    {
        float[] mono = Tone(440, frames: 2048, amplitude: 0.3, channels: 1);
        var monoProvider = new SpatialSampleProvider(new BufferSampleProvider(mono, 1), true, 1.0);
        Assert.Equal(mono, ReadAll(monoProvider, mono.Length));

        float[] stereo = Tone(440, frames: 2048, amplitude: 0.3);
        var offProvider = new SpatialSampleProvider(new BufferSampleProvider(stereo, 2), false, 1.0);
        Assert.Equal(stereo, ReadAll(offProvider, stereo.Length));

        var zeroStrength = new SpatialSampleProvider(new BufferSampleProvider(stereo, 2), true, 0.0);
        Assert.Equal(stereo, ReadAll(zeroStrength, stereo.Length));
    }

    [Fact]
    public void SpatialWidensStereoWithoutChangingEnergyMagnitude()
    {
        // 常量信号：左 0.4、右 0，mid=side=0.2，便于精确核对归一化后的能量。
        const int frames = 4096;
        var payload = new float[frames * 2];
        for (int frame = 0; frame < frames; frame++) payload[frame * 2] = 0.4f;

        var provider = new SpatialSampleProvider(new BufferSampleProvider(payload, 2), true, 1.0);
        float[] output = ReadAll(provider, payload.Length);

        double inputEnergy = MeanSquare(payload, skipFrames: 0, channels: 2);
        double outputEnergy = MeanSquare(output, skipFrames: 128, channels: 2);
        Assert.InRange(outputEnergy / inputEnergy, 0.95, 1.05);

        // 右声道被"展开"出了反相内容（原本是 0）。
        float rightAfterWarmup = output[(256 * 2) + 1];
        Assert.True(Math.Abs(rightAfterWarmup) > 0.05f, $"环绕应产生侧向内容：{rightAfterWarmup}");
        Assert.Equal(0f, payload[(256 * 2) + 1]);
    }

    [Fact]
    public void FadeInIsMonotonicAndReachesUnity()
    {
        const int frames = SampleRate / 10; // 0.1s
        var payload = new float[frames];
        Array.Fill(payload, 0.5f);

        var fade = new FadeSampleProvider(new BufferSampleProvider(payload, 1));
        fade.BeginFadeIn(0.1);
        float[] output = ReadAll(fade, frames);

        Assert.True(output[0] < 0.01f, $"淡入起点应接近静音：{output[0]}");
        Assert.True(Math.Abs(output[^1] - 0.5f) < 1e-3f, $"淡入终点应满音量：{output[^1]}");
        for (int i = 1; i < output.Length; i++)
            Assert.True(output[i] >= output[i - 1] - 1e-6f, $"淡入必须单调不减（样本 {i}）");
        Assert.Equal(1.0, fade.CurrentGain, 6);
    }

    [Fact]
    public void FadeOutIsMonotonicAndReachesSilence()
    {
        const int frames = SampleRate / 20; // 0.05s
        var payload = new float[frames];
        Array.Fill(payload, 0.5f);

        var fade = new FadeSampleProvider(new BufferSampleProvider(payload, 1));
        fade.FadeOut(0.05);
        float[] output = ReadAll(fade, frames);

        Assert.True(output[0] > 0.49f);
        Assert.True(output[^1] == 0f, $"淡出终点应为 0：{output[^1]}");
        for (int i = 1; i < output.Length; i++)
            Assert.True(output[i] <= output[i - 1] + 1e-6f, $"淡出必须单调不增（样本 {i}）");
        Assert.Equal(0.0, fade.CurrentGain, 6);
    }

    [Fact]
    public void FadeWithoutRequestsIsBitTransparent()
    {
        float[] payload = Tone(440, frames: 2048, amplitude: 0.3);
        var fade = new FadeSampleProvider(new BufferSampleProvider(payload, 2));
        Assert.Equal(payload, ReadAll(fade, payload.Length));
    }

    [Fact]
    public void FadeToZeroDurationIsInstant()
    {
        var payload = new float[] { 0.5f, 0.5f, 0.5f, 0.5f };
        var fade = new FadeSampleProvider(new BufferSampleProvider(payload, 1));
        fade.FadeTo(0.0f, 0.0);
        float[] output = ReadAll(fade, payload.Length);
        Assert.All(output, sample => Assert.Equal(0f, sample));
    }

    [Fact]
    public void WholeDspChainOffIsBitTransparent()
    {
        float[] payload = Tone(440, frames: 4096, amplitude: 0.3);
        ISampleProvider chain = new BufferSampleProvider(payload, 2);
        chain = new EqualizerSampleProvider(chain, false, new double[EqualizerRules.NativeFrequencies.Length]);
        chain = new BassBoostSampleProvider(chain, false, SoundEffectsRules.BassGainDb(100));
        chain = new LoudnessSampleProvider(chain, false, SoundEffectsRules.LoudnessGainDb(100));
        chain = new SpatialSampleProvider(chain, false, 1.0);
        chain = new FadeSampleProvider(chain);

        float[] output = ReadAll(chain, payload.Length);
        Assert.Equal(payload, output);
    }

    [Fact]
    public void WholeDspChainOnStaysFiniteAndRoughlyBounded()
    {
        float[] payload = Tone(1000, frames: SampleRate / 2, amplitude: 0.3);
        ISampleProvider chain = new BufferSampleProvider(payload, 2);
        chain = new EqualizerSampleProvider(chain, true, new[] { 6.0, 3.0, 0.0, -2.0, 4.0 });
        chain = new BassBoostSampleProvider(chain, true, SoundEffectsRules.BassGainDb(80));
        chain = new LoudnessSampleProvider(chain, true, SoundEffectsRules.LoudnessGainDb(100));
        chain = new SpatialSampleProvider(chain, true, 1.0);
        chain = new FadeSampleProvider(chain);

        float[] output = ReadAll(chain, payload.Length);
        Assert.All(output, sample => Assert.False(float.IsNaN(sample) || float.IsInfinity(sample)));
        Assert.True(Peak(output) < 3.0f, $"链路输出应保持在同一量级：peak={Peak(output)}");
    }

    // ── 测试工具 ────────────────────────────────────────────────────────────

    private static float[] Tone(double frequency, int frames, double amplitude, int channels = 2)
    {
        var data = new float[frames * channels];
        for (int frame = 0; frame < frames; frame++)
        {
            float sample = (float)(amplitude * Math.Sin(2 * Math.PI * frequency * frame / SampleRate));
            for (int channel = 0; channel < channels; channel++) data[frame * channels + channel] = sample;
        }
        return data;
    }

    private static float[] ReadAll(ISampleProvider provider, int count)
    {
        var buffer = new float[count];
        int offset = 0;
        while (offset < count)
        {
            int read = provider.Read(buffer.AsSpan(offset, count - offset));
            if (read <= 0) break;
            offset += read;
        }
        return buffer;
    }

    private static double Rms(float[] data, int skip, int channels)
    {
        int skipSamples = Math.Min(data.Length, skip * channels);
        double sum = 0;
        for (int i = skipSamples; i < data.Length; i++) sum += data[i] * (double)data[i];
        int count = Math.Max(1, data.Length - skipSamples);
        return Math.Sqrt(sum / count);
    }

    private static double MeanSquare(float[] data, int skipFrames, int channels)
    {
        int skipSamples = Math.Min(data.Length, skipFrames * channels);
        double sum = 0;
        for (int i = skipSamples; i < data.Length; i++) sum += data[i] * (double)data[i];
        return sum / Math.Max(1, data.Length - skipSamples);
    }

    private static float Peak(float[] data)
    {
        float peak = 0;
        foreach (float sample in data) peak = Math.Max(peak, Math.Abs(sample));
        return peak;
    }

    /// <summary>把内存里的 float 数据当成解码器输出，模拟 ISampleProvider 源头。</summary>
    private sealed class BufferSampleProvider : ISampleProvider
    {
        private readonly float[] _data;
        private int _position;

        public BufferSampleProvider(float[] data, int channels)
        {
            _data = data;
            WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(SampleRate, channels);
        }

        public WaveFormat WaveFormat { get; }

        public int Read(Span<float> buffer)
        {
            int count = Math.Min(buffer.Length, _data.Length - _position);
            if (count <= 0) return 0;
            _data.AsSpan(_position, count).CopyTo(buffer);
            _position += count;
            return count;
        }
    }
}
