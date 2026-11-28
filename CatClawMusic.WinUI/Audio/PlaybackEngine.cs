using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace CatClawMusic.WinUI.Audio;

/// <summary>
/// 播放内核验证：MediaFoundationReader（系统解码器）→ 重采样 → 频谱探针 → WasapiPlayer。
/// 这就是以后播 FLAC / MP3 / AAC / ALAC 时要走的同一条管线。
/// </summary>
public sealed class PlaybackEngine : IDisposable
{
    private const int BandCount = 32;

    private WasapiPlayer? _player;
    private MediaFoundationReader? _reader;
    private SpectrumAnalyzer? _spectrum;

    public SpectrumAnalyzer? Spectrum => _spectrum;
    public bool IsPlaying => _player is { PlaybackState: PlaybackState.Playing };

    /// <summary>输出链路的自检结果，直接显示在界面上。</summary>
    public string Diagnostics { get; private set; } = "尚未初始化";

    /// <summary>在 Load 之前置位，则建好链路后立刻静音会话。</summary>
    public bool MuteRequested { get; set; }

    public void Load(string path)
    {
        TearDown();

        _reader = new MediaFoundationReader(path);

        _player = new WasapiPlayerBuilder()
            .WithLatency(40)
            .WithMmcssThreadPriority("Pro Audio")
            .WithLowLatency()
            .Build();

        var mix = _player.DeviceMixFormat ?? _reader.WaveFormat;
        ISampleProvider samples = _reader.ToSampleProvider();

        // 共享模式下必须喂设备混音采样率
        if (samples.WaveFormat.SampleRate != mix.SampleRate)
            samples = new WdlResamplingSampleProvider(samples, mix.SampleRate);

        _spectrum = new SpectrumAnalyzer(samples, BandCount);

        var pcm = mix.Encoding == WaveFormatEncoding.IeeeFloat
            ? (IWaveProvider)new SampleToWaveProvider(_spectrum)
            : new SampleToWaveProvider16(_spectrum);

        _player.Init(pcm);

        var fmt = _reader.WaveFormat;
        Diagnostics =
            $"解码 MediaFoundation · {fmt.Encoding} {fmt.SampleRate / 1000.0:0.#}kHz {fmt.Channels}ch → " +
            $"混音 {mix.SampleRate / 1000.0:0.#}kHz {mix.Encoding}\n" +
            $"输出 {_player.DeviceFriendlyName}\n" +
            $"低延迟模式 {(_player.LowLatencyActive ? "开" : "关")} · MMCSS Pro Audio";

        if (MuteRequested) Mute();
    }

    public double PositionSeconds
        => _reader is null || _reader.WaveFormat.AverageBytesPerSecond <= 0
            ? 0
            : (double)_reader.Position / _reader.WaveFormat.AverageBytesPerSecond;

    public double DurationSeconds
        => _reader is null || _reader.WaveFormat.AverageBytesPerSecond <= 0
            ? 0
            : (double)_reader.Length / _reader.WaveFormat.AverageBytesPerSecond;

    /// <summary>WASAPI 实际在用的缓冲（ms）。低延迟模式下由设备给的引擎周期决定，Init 之后才有读数。</summary>
    public string LatencyText => _player?.LatencyMilliseconds is { } ms ? $"{ms}ms" : "-";

    public void Play() => _player?.Play();

    public void Pause() => _player?.Pause();

    /// <summary>只静音本应用的音频会话；解码与 WASAPI 管线照常运行（验证用，不影响系统音量）。</summary>
    public void Mute()
    {
        try { if (_player is not null) _player.Volume = 0f; }
        catch { /* 某些驱动不支持会话音量，静默跳过 */ }
    }

    /// <summary>0..1</summary>
    public double Progress
    {
        get
        {
            if (_reader is null || _reader.Length <= 0) return 0;
            return (double)_reader.Position / _reader.Length;
        }
    }

    public void Seek(double ratio)
    {
        if (_reader is null) return;
        _reader.Position = (long)(_reader.Length * Math.Clamp(ratio, 0, 1));
    }

    private void TearDown()
    {
        try { _player?.Stop(); } catch { /* 设备可能已被系统回收 */ }
        _player?.Dispose();
        _player = null;
        _reader?.Dispose();
        _reader = null;
        _spectrum = null;
    }

    public void Dispose() => TearDown();
}
