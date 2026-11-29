using CatClawMusic.Core.Equalizer;
using NAudio.Dsp;
using NAudio.Wave;

namespace CatClawMusic.Data.Audio;

/// <summary>
/// 5 段 peaking EQ 的 ISampleProvider。滤波器只在增益变化时重建，播放线程按块处理，
/// 不把 UI 线程的设置写入带进 WASAPI 回调。
/// </summary>
public sealed class EqualizerSampleProvider : ISampleProvider
{
    private readonly ISampleProvider _source;
    private readonly object _gate = new();

    private bool _enabled;
    private double[] _gains;
    private int _generation;
    private int _builtGeneration = -1;
    private IReadOnlyList<BiQuadFilter>[]? _filters;

    public EqualizerSampleProvider(ISampleProvider source, bool enabled, IReadOnlyList<double> gains)
    {
        _source = source;
        _enabled = enabled;
        _gains = gains.ToArray();
    }

    public WaveFormat WaveFormat => _source.WaveFormat;

    public void Configure(bool enabled, IReadOnlyList<double> gains)
    {
        lock (_gate)
        {
            _enabled = enabled;
            _gains = gains.ToArray();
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

        int channels = WaveFormat.Channels;
        for (int i = 0; i < read; i++)
        {
            int channel = (i % channels);
            float sample = buffer[i];
            var channelFilters = filters[channel % filters.Length];
            for (int f = 0; f < channelFilters.Count; f++) sample = channelFilters[f].Transform(sample);
            buffer[i] = sample;
        }
        return read;
    }

    private IReadOnlyList<BiQuadFilter>[]? GetFilters()
    {
        lock (_gate)
        {
            if (!_enabled || _gains.All(g => Math.Abs(g) < 0.01))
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
                var list = new List<BiQuadFilter>(EqualizerRules.NativeFrequencies.Length);
                for (int b = 0; b < EqualizerRules.NativeFrequencies.Length; b++)
                {
                    double gain = b < _gains.Length ? _gains[b] : 0.0;
                    list.Add(BiQuadFilter.PeakingEQ(sampleRate, EqualizerRules.NativeFrequencies[b], 1.0f, (float)gain));
                }
                result[c] = list;
            }
            _filters = result;
            _builtGeneration = _generation;
            return result;
        }
    }
}
