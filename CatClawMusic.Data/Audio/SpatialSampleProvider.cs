using CatClawMusic.Core.Equalizer;
using NAudio.Wave;

namespace CatClawMusic.Data.Audio;

/// <summary>
/// 虚拟环绕（Android 原生 <c>Virtualizer</c> 的 Windows 近似）：中侧展开 + 只给 side 一点 Haas 延迟。
///
/// 为什么这么做：
/// 1. <b>mid 不动</b>：人声/低频这些居中内容不被加工，单声道兼容性与 EQ 曲线都不受影响；
/// 2. <b>side 延迟 0.4ms</b>：制造耳间时间差（Haas 效应），听感上是"声场变宽"而不是"变响"；
/// 3. <b>总能量归一化</b>：按 <see cref="SoundEffectsRules.SpatialNormalization"/> 缩放，
///    开环绕不会让整体电平升高（否则会顶到后面响度补偿的限幅器上）。
///
/// 只处理前两个声道（立体声）；单声道或更多声道时原样透传 —— 拿不到 side 就没有可展开的内容。
/// </summary>
internal sealed class SpatialSampleProvider : ISampleProvider
{
    private readonly ISampleProvider _source;
    private readonly object _gate = new();
    private readonly float[] _sideDelay;
    private int _cursor;

    private bool _enabled;
    private double _width = 1.0;
    private double _normalization = 1.0;
    private int _generation;
    private int _appliedGeneration = -1;

    public SpatialSampleProvider(ISampleProvider source, bool enabled, double strength)
    {
        _source = source;
        ConfigureCore(enabled, strength);
        int delaySamples = SoundEffectsRules.SpatialDelaySamples(Math.Max(1, source.WaveFormat.SampleRate));
        _sideDelay = new float[delaySamples];
    }

    public WaveFormat WaveFormat => _source.WaveFormat;

    public void Configure(bool enabled, double strength)
    {
        lock (_gate) ConfigureCore(enabled, strength);
    }

    public int Read(float[] buffer, int offset, int count)
        => Read(buffer.AsSpan(offset, count));

    public int Read(Span<float> buffer)
    {
        int read = _source.Read(buffer);
        if (read <= 0) return read;

        bool enabled;
        double width;
        double normalization;
        int generation;
        lock (_gate)
        {
            enabled = _enabled;
            width = _width;
            normalization = _normalization;
            generation = _generation;
        }

        int channels = WaveFormat.Channels;
        if (!enabled || width <= 1.0 || channels < 2) return read;

        if (_appliedGeneration != generation)
        {
            // 配置变了：延迟线里是旧参数的残留，清掉免得起音染。延迟线只由音频线程访问。
            Array.Clear(_sideDelay);
            _cursor = 0;
            _appliedGeneration = generation;
        }

        int frames = read / channels;
        for (int frame = 0; frame < frames; frame++)
        {
            int index = frame * channels;
            float left = buffer[index];
            float right = buffer[index + 1];
            float mid = (left + right) * 0.5f;
            float side = (left - right) * 0.5f;

            float delayedSide = _sideDelay[_cursor];
            _sideDelay[_cursor] = side;
            _cursor++;
            if (_cursor == _sideDelay.Length) _cursor = 0;

            buffer[index] = (float)(normalization * (mid + width * delayedSide));
            buffer[index + 1] = (float)(normalization * (mid - width * delayedSide));
            // 2 声道以外（5.1 等）：保持其余声道不动。
        }
        return read;
    }

    private void ConfigureCore(bool enabled, double strength)
    {
        _enabled = enabled;
        _width = SoundEffectsRules.SpatialWidth(strength);
        _normalization = SoundEffectsRules.SpatialNormalization(_width);
        if (!enabled)
        {
            _width = 1.0;
            _normalization = 1.0;
        }
        _generation++;
    }
}
