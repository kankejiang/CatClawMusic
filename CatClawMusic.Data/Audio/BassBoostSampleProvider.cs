using CatClawMusic.Core.Equalizer;
using NAudio.Dsp;
using NAudio.Wave;

namespace CatClawMusic.Data.Audio;

/// <summary>
/// 低音增强：低频搁架（LowShelf）滤波器，对齐 Android 原生 <c>BassBoost</c> 的位置（EQ 之后、响度之前）。
///
/// 原生 BassBoost 只有 0..1000 的"强度"没有 dB 刻度，这里用 <see cref="SoundEffectsRules.BassGainDb"/>
/// 映射成 0..+12dB 的搁架增益；滤波器只在开关或增益变化时重建，播放线程按块处理，
/// 与 <see cref="EqualizerSampleProvider"/> 同一套 generation 机制，不把 UI 线程的写入带进 WASAPI 回调。
/// </summary>
internal sealed class BassBoostSampleProvider : ISampleProvider
{
    private readonly ISampleProvider _source;
    private readonly object _gate = new();

    private bool _enabled;
    private double _gainDb;
    private int _generation;
    private int _builtGeneration = -1;
    private IReadOnlyList<BiQuadFilter>[]? _filters;

    public BassBoostSampleProvider(ISampleProvider source, bool enabled, double gainDb)
    {
        _source = source;
        _enabled = enabled;
        _gainDb = ClampGain(gainDb);
    }

    public WaveFormat WaveFormat => _source.WaveFormat;

    public void Configure(bool enabled, double gainDb)
    {
        lock (_gate)
        {
            _enabled = enabled;
            _gainDb = ClampGain(gainDb);
            _generation++;
        }
    }

    public int Read(float[] buffer, int offset, int count)
        => Read(buffer.AsSpan(offset, count));

    public int Read(Span<float> buffer)
    {
        int read = _source.Read(buffer);
        if (read <= 0) return read;
        var filters = GetFilters();
        if (filters is null) return read;

        int channels = Math.Max(1, WaveFormat.Channels);
        for (int i = 0; i < read; i++)
        {
            var channelFilters = filters[(i % channels) % filters.Length];
            float sample = buffer[i];
            for (int f = 0; f < channelFilters.Count; f++) sample = channelFilters[f].Transform(sample);
            buffer[i] = sample;
        }
        return read;
    }

    private IReadOnlyList<BiQuadFilter>[]? GetFilters()
    {
        lock (_gate)
        {
            if (!_enabled || _gainDb < 0.01)
            {
                _filters = null;
                _builtGeneration = _generation;
                return null;
            }
            if (_filters is not null && _builtGeneration == _generation) return _filters;

            int channels = Math.Max(1, WaveFormat.Channels);
            var result = new IReadOnlyList<BiQuadFilter>[channels];
            float sampleRate = WaveFormat.SampleRate;
            for (int c = 0; c < channels; c++)
            {
                result[c] = new[]
                {
                    BiQuadFilter.LowShelf(
                        sampleRate,
                        (float)SoundEffectsRules.BassShelfCutoffHz,
                        SoundEffectsRules.BassShelfSlope,
                        (float)_gainDb),
                };
            }
            _filters = result;
            _builtGeneration = _generation;
            return result;
        }
    }

    /// <summary>只允许提升（0..+12dB）：负数/超界的配置一律夹回，避免变成"低音削减"这个界面上不存在的功能。</summary>
    private static double ClampGain(double gainDb) => Math.Clamp(gainDb, 0.0, SoundEffectsRules.BassMaxGainDb);
}
