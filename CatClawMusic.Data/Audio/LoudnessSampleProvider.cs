using CatClawMusic.Core.Equalizer;
using NAudio.Wave;

namespace CatClawMusic.Data.Audio;

/// <summary>
/// 响度补偿：静态增益 + 软限幅，对应 Android 原生 <c>LoudnessEnhancer</c> 的"把整体抬起来"。
///
/// 与原生实现的差异要说清楚：LoudnessEnhancer 是系统按内容动态抬增益，这里没有响度计，
/// 用的是「0..100 → 0..+10dB 固定增益 + tanh 软限幅」的近似。所以它不会把安静段特别放大，
/// 但也不会有系统效果的延迟与机型差异；限幅保证抬完不硬削波（硬削波在数字域是刺耳高频）。
/// </summary>
internal sealed class LoudnessSampleProvider : ISampleProvider
{
    private readonly ISampleProvider _source;
    private readonly object _gate = new();

    private bool _enabled;
    private double _linearGain = 1.0;

    public LoudnessSampleProvider(ISampleProvider source, bool enabled, double gainDb)
    {
        _source = source;
        _enabled = enabled;
        _linearGain = LinearOf(gainDb);
    }

    public WaveFormat WaveFormat => _source.WaveFormat;

    public void Configure(bool enabled, double gainDb)
    {
        lock (_gate)
        {
            _enabled = enabled;
            _linearGain = LinearOf(gainDb);
        }
    }

    public int Read(float[] buffer, int offset, int count)
        => Read(buffer.AsSpan(offset, count));

    public int Read(Span<float> buffer)
    {
        int read = _source.Read(buffer);
        if (read <= 0) return read;

        double gain;
        bool enabled;
        lock (_gate)
        {
            gain = _linearGain;
            enabled = _enabled;
        }
        // 未启用/未抬增益：一个样本都不碰，保证"关着"时输出与输入逐位一致。
        if (!enabled || Math.Abs(gain - 1.0) < 1e-9) return read;

        for (int i = 0; i < read; i++)
            buffer[i] = SoundEffectsRules.Limit((float)(buffer[i] * gain));
        return read;
    }

    private static double LinearOf(double gainDb)
    {
        double clamped = Math.Clamp(gainDb, 0.0, SoundEffectsRules.LoudnessMaxGainDb);
        return SoundEffectsRules.LinearGain(clamped);
    }
}
