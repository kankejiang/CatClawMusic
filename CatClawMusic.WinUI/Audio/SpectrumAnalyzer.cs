using NAudio.Dsp;
using NAudio.Wave;

namespace CatClawMusic.WinUI.Audio;

/// <summary>
/// 插在解码器后面的频谱探针：旁路记录最近 N 帧的单声道样本，按需做 FFT。
/// 音频数据本身原样透传，不改格式、不加延迟。
/// </summary>
public sealed class SpectrumAnalyzer : ISampleProvider
{
    private const int FftSize = 2048;
    private const int Mask = FftSize - 1;

    private readonly ISampleProvider _source;
    private readonly float[] _history = new float[FftSize];
    private readonly float[] _window = new float[FftSize];
    private readonly float[] _smooth;
    private readonly object _gate = new();

    // 实数 FFT 处理器：自带 1/N 归一化与汉宁窗，RealForward 的语义是明确的
    private readonly FftProcessor _fft = new(FftSize, FftWindowType.Hann);
    private Complex[] _spectrum;

    private int _pos;

    public SpectrumAnalyzer(ISampleProvider source, int bandCount)
    {
        _source = source;
        _smooth = new float[bandCount];
        _spectrum = new Complex[_fft.SpectrumLength];
        for (int i = 0; i < _spectrum.Length; i++) _spectrum[i] = new Complex();
    }

    public WaveFormat WaveFormat => _source.WaveFormat;

    public int Read(Span<float> sampleBuffer)
    {
        int read = _source.Read(sampleBuffer);
        int ch = Math.Max(1, WaveFormat.Channels);

        lock (_gate)
        {
            // 先写再推进：_pos 始终指向「下一个要写」的位置，读出时从 _pos 起就是从最旧到最新
            for (int i = 0; i + ch <= read; i += ch)
            {
                _history[_pos] = sampleBuffer[i];
                _pos = (_pos + 1) & Mask;
            }
        }

        return read;
    }

    /// <summary>
    /// 对数频段能量，0..1。快攻慢放，避免柱子抖。
    /// 幅度刻度：RealForward 已按 1/N 归一化，所以满幅正弦的一个 bin 约为 0.5（-6dB）。
    /// </summary>
    public void CopyBands(Span<float> target, float floorHz = 35f, float ceilingHz = 16000f)
    {
        double sr = WaveFormat.SampleRate;
        int bins = _spectrum.Length;

        lock (_gate)
        {
            for (int i = 0; i < FftSize; i++)
                _window[i] = _history[(_pos + i) & Mask];
        }

        _fft.RealForward(_window, _spectrum);

        int n = target.Length;
        double logLo = Math.Log(floorHz);
        double logHi = Math.Log(ceilingHz);
        for (int b = 0; b < n; b++)
        {
            double f0 = Math.Exp(logLo + (logHi - logLo) * b / n);
            double f1 = Math.Exp(logLo + (logHi - logLo) * (b + 1) / n);
            int i0 = Math.Max(1, (int)(f0 * bins / sr));
            int i1 = Math.Max(i0 + 1, Math.Min(bins, (int)(f1 * bins / sr)));

            double peak = 0;
            for (int i = i0; i < i1; i++)
            {
                double re = _spectrum[i].X, im = _spectrum[i].Y;
                peak = Math.Max(peak, re * re + im * im);
            }

            double db = 10 * Math.Log10(peak + 1e-10);
            float v = (float)Math.Clamp((db + 60) / 56, 0, 1);
            _smooth[b] = v > _smooth[b] ? v : _smooth[b] * 0.86f + v * 0.14f;
            target[b] = _smooth[b];
        }
    }
}
