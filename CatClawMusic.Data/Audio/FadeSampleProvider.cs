using NAudio.Wave;

namespace CatClawMusic.Data.Audio;

/// <summary>
/// 播放淡入淡出：样本级音量包络，插在 DSP 链最后（频谱探针之前）。
///
/// 为什么不用 <c>WasapiPlayer.Volume</c> 做淡入淡出：那个音量在部分驱动上按缓冲粒度生效，
/// 每几十毫秒跳一格会听出"阶梯"；这里按样本线性推进，一个 4 秒窗口就是 4×采样率 个样本，
/// 单调且没有台阶。它只做**乘系数**，用户音量、睡眠淡出仍归 <c>WasapiPlayer.Volume</c>，两者互不影响。
///
/// 默认 unity（1.0）：淡入淡出关着时输出与输入逐位一致。
/// </summary>
internal sealed class FadeSampleProvider : ISampleProvider
{
    private readonly ISampleProvider _source;
    private readonly object _gate = new();

    private float _gain = 1.0f;
    private float _target = 1.0f;
    private double _stepPerSample;
    private long _remainingSamples;

    public FadeSampleProvider(ISampleProvider source) => _source = source;

    public WaveFormat WaveFormat => _source.WaveFormat;

    /// <summary>当前包络值（供测试/诊断；不是 UI 音量）。</summary>
    public float CurrentGain
    {
        get { lock (_gate) return _gain; }
    }

    /// <summary>目标包络值。</summary>
    public float TargetGain
    {
        get { lock (_gate) return _target; }
    }

    /// <summary>把包络在 <paramref name="seconds"/> 内线性推进到 <paramref name="target"/>；0 秒 = 立刻生效。</summary>
    public void FadeTo(float target, double seconds)
    {
        target = Math.Clamp(target, 0.0f, 1.0f);
        lock (_gate)
        {
            _target = target;
            if (seconds <= 0 || Math.Abs(target - _gain) < 1e-6f)
            {
                _gain = target;
                _stepPerSample = 0;
                _remainingSamples = 0;
                return;
            }
            long samples = Math.Max(1, (long)Math.Round(seconds * WaveFormat.SampleRate));
            _remainingSamples = samples;
            _stepPerSample = (target - _gain) / samples;
        }
    }

    /// <summary>从静音淡入到满音量（换曲/单曲循环重新起播时用）。</summary>
    public void BeginFadeIn(double seconds)
    {
        // 新管线本身是 unity，如果直接 FadeTo(1) 会因为"目标等于当前值"什么都不做；
        // 先把包络按到 0，再真实地淡上来。
        lock (_gate)
        {
            _gain = 0.0f;
            _target = 0.0f;
            _stepPerSample = 0;
            _remainingSamples = 0;
        }
        FadeTo(1.0f, seconds);
    }

    public void FadeOut(double seconds) => FadeTo(0.0f, seconds);

    /// <summary>取消正在进行的包络，立刻回到满音量（用户把进度拖回中段时用）。</summary>
    public void ResetToUnity()
    {
        lock (_gate)
        {
            _gain = 1.0f;
            _target = 1.0f;
            _stepPerSample = 0;
            _remainingSamples = 0;
        }
    }

    public int Read(float[] buffer, int offset, int count)
        => Read(buffer.AsSpan(offset, count));

    public int Read(Span<float> buffer)
    {
        int read = _source.Read(buffer);
        if (read <= 0) return read;

        lock (_gate)
        {
            // 满音量且没有在推进：不做乘法，保证关着时逐位透明。
            if (_remainingSamples == 0 && Math.Abs(_gain - 1.0f) < 1e-6f) return read;

            for (int i = 0; i < read; i++)
            {
                if (_remainingSamples > 0)
                {
                    _gain += (float)_stepPerSample;
                    _remainingSamples--;
                    if (_remainingSamples == 0) _gain = _target;
                }
                buffer[i] *= _gain;
            }
            return read;
        }
    }
}
