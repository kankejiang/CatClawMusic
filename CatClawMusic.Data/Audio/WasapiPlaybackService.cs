using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Equalizer;
using CatClawMusic.Core.Models;
using CatClawMusic.Core.Playback;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace CatClawMusic.Data.Audio;

/// <summary>
/// WASAPI 播放服务：MediaFoundationReader（系统解码）→ 重采样 → 频谱探针 → WasapiPlayer。
/// 队列与模式在 Core 的 PlayQueue 里，本类只负责把当前曲目送进输出链路。
/// </summary>
public sealed class WasapiPlaybackService : IPlaybackService
{
    private const int BandCount = 32;

    private readonly IUiDispatcher _ui;
    private readonly IRemoteTrackCache _remoteCache;
    private readonly PlayQueue _queue = new();
    private readonly object _gate = new();
    private readonly float[] _bands = new float[BandCount];
    private readonly SemaphoreSlim _loadGate = new(1, 1);
    private Timer? _tickTimer;
    private Timer? _sleepTimer;
    private WasapiPlayer? _player;
    private MediaFoundationReader? _reader;
    private SpectrumAnalyzer? _spectrum;
    private EqualizerSampleProvider? _equalizer;
    private readonly PositionInterpolator _position = new();
    private volatile PlaybackSnapshot _snapshot = new();
    private string _diagnostics = "尚未初始化";
    private float _volume = 0.8f;
    private double _sleepFactor = 1.0;
    private SleepTimerRules.State _sleepState = new();
    private bool _eqEnabled;
    private double[] _eqGains = new double[EqualizerRules.NativeFrequencies.Length];
    private SoundEffectsSettings _soundEffects = SoundEffectsSettings.Default;
    private BassBoostSampleProvider? _bassBoost;
    private LoudnessSampleProvider? _loudness;
    private SpatialSampleProvider? _spatial;
    private FadeSampleProvider? _fade;
    private FadePhase _crossfadePhase = FadePhase.Idle;
    private long _crossfadePhaseAtMs;
    private Timer? _pauseFadeTimer;
    private bool _surfaceVisible;
    private bool _suppressStop;
    private bool _disposed;
    private int _loadVersion;

    public WasapiPlaybackService(IUiDispatcher ui, IRemoteTrackCache remoteCache)
    {
        _ui = ui;
        _remoteCache = remoteCache;
    }

    public PlaybackSnapshot Snapshot => _snapshot;

    public event EventHandler<PlaybackSnapshot>? Changed;

    public bool IsPlaying => _player is { PlaybackState: PlaybackState.Playing };

    public async Task PlayAsync(IReadOnlyList<Song> songs, int startIndex, CancellationToken ct = default)
    {
        if (songs.Count == 0) return;
        _queue.SetSongs(songs);
        int index = Math.Clamp(startIndex, 0, songs.Count - 1);
        _queue.SelectAt(index);
        await StartCurrentAsync(ct).ConfigureAwait(false);
    }

    public void TogglePlayPause()
    {
        var player = _player;
        if (player is null)
        {
            _ = StartCurrentAsync();
            return;
        }
        try
        {
            bool crossfade = SnapshotSoundEffects().Effects.Crossfade;
            if (player.PlaybackState == PlaybackState.Playing)
            {
                if (crossfade) RequestPauseWithFade(player);
                else player.Pause();
            }
            else
            {
                if (crossfade)
                {
                    // 恢复播放：先取消可能还没执行的"淡出后暂停"，再从当前包络淡回满音量。
                    CancelPendingPauseFade();
                    player.Play();
                    _fade?.FadeTo(1.0f, SoundEffectsRules.ResumeFadeSeconds);
                }
                else
                {
                    player.Play();
                }
            }
            var (effects, eqEnabled) = SnapshotSoundEffects();
            _diagnostics = BuildDiagnostics(_reader, player, effects, eqEnabled);
        }
        catch (Exception ex)
        {
            _diagnostics = "播放失败：" + ex.Message;
        }
        Publish();
    }

    /// <summary>
    /// 音效面板设置入口（低音 / 响度 / 环绕 / 淡入淡出）。不在 <see cref="IPlaybackService"/> 上，
    /// 是因为本轮不允许动 Core 契约；接线方用具体类型调用即可。
    ///
    /// 默认全关，所以"从不调用"与"调用默认值"都不会改变听感。
    /// </summary>
    public void SetSoundEffects(SoundEffectsSettings settings)
    {
        var normalized = settings.Normalized();
        lock (_gate) _soundEffects = normalized;
        ApplySoundEffectsConfiguration();
        if (!normalized.Crossfade)
        {
            // 关掉淡入淡出：把可能停在半路的包络拉回满音量，不要留下一个闷着的尾巴。
            // 若刚按过暂停、定时器还没到点，这里要补一次真正的 Pause，否则"按了暂停却在继续播"。
            bool pauseWasPending = CancelPendingPauseFade();
            _crossfadePhase = FadePhase.Idle;
            _fade?.ResetToUnity();
            if (pauseWasPending && _player is { PlaybackState: PlaybackState.Playing } pendingPlayer)
            {
                try { pendingPlayer.Pause(); } catch { /* 设备可能已断开 */ }
            }
        }
        var (effects, eqEnabled) = SnapshotSoundEffects();
        if (_player is { } player) _diagnostics = BuildDiagnostics(_reader, player, effects, eqEnabled);
        Publish();
    }

    /// <summary>当前音效设置快照（供接线方回显）。</summary>
    public SoundEffectsSettings SoundEffects
    {
        get { lock (_gate) return _soundEffects; }
    }

    public void Next()
    {
        if (_queue.Next() is null)
        {
            StopAndClearPipeline();
            Publish();
            return;
        }
        _ = StartCurrentAsync();
    }

    public void Previous()
    {
        // Android 原逻辑：播放超过 3 秒先回本曲开头，再按历史栈退上一首。
        var reader = _reader;
        if (reader is not null && reader.WaveFormat.AverageBytesPerSecond > 0)
        {
            double seconds = (double)reader.Position / reader.WaveFormat.AverageBytesPerSecond;
            if (seconds > 3)
            {
                SeekTo(0);
                return;
            }
        }
        _queue.Previous();
        _ = StartCurrentAsync();
    }

    public void SeekTo(double seconds)
    {
        var reader = _reader;
        if (reader is null || reader.WaveFormat.AverageBytesPerSecond <= 0) return;
        long length = reader.Length;
        long position = (long)Math.Clamp(seconds * reader.WaveFormat.AverageBytesPerSecond, 0, length);
        try
        {
            reader.Position = position;
            Publish();
        }
        catch (Exception ex)
        {
            _diagnostics = "跳转失败：" + ex.Message;
            Publish();
        }
    }

    public void CycleMode()
    {
        // Android 点击顺序只走 列表循环 → 单曲循环 → 随机 → 列表循环；
        // 顺序播放不在这颗按钮的环里（只有 FM/外部入口会设进来）。
        if (_queue.IsFmMode)
        {
            _queue.PlayMode = _queue.PlayMode == PlayMode.SingleRepeat
                ? PlayMode.Sequential
                : PlayMode.SingleRepeat;
        }
        else
        {
            _queue.PlayMode = _queue.PlayMode switch
            {
                PlayMode.ListRepeat => PlayMode.SingleRepeat,
                PlayMode.SingleRepeat => PlayMode.Shuffle,
                _ => PlayMode.ListRepeat,
            };
        }
        Publish();
    }

    public void SetMode(PlayMode mode)
    {
        _queue.PlayMode = mode;
        Publish();
    }

    public void SetVolume(float volume)
    {
        _volume = Math.Clamp(volume, 0f, 1f);
        ApplyVolume();
        Publish();
    }

    public void SetSurfaceVisible(bool visible)
    {
        if (_surfaceVisible == visible) return;
        _surfaceVisible = visible;
        _tickTimer?.Change(0, visible ? 16 : 250);
    }

    public void StartSleepTimer(int minutes, bool stopAfterSong, bool fadeOut)
    {
        _sleepState = SleepTimerRules.Start(minutes, stopAfterSong, fadeOut);
        _sleepFactor = 1.0;
        ApplyVolume();
        StartSleepTicker();
        _diagnostics = $"睡眠定时：{minutes} 分钟，播完当前曲={stopAfterSong}，淡出={fadeOut}";
        Publish();
    }

    public void CancelSleepTimer()
    {
        if (!_sleepState.Running) return;
        var tick = SleepTimerRules.Cancel(_sleepState);
        _sleepState = tick.State;
        _sleepFactor = tick.Factor;
        StopSleepTicker();
        ApplyVolume();
        Publish();
    }

    /// <summary>用户音量 × 淡出系数；用户音量单独保存，不能从播放器回读。</summary>
    private void ApplyVolume()
    {
        try
        {
            if (_player is not null) _player.Volume = (float)(_volume * _sleepFactor);
        }
        catch
        {
            // 某些驱动不支持会话音量，忽略
        }
    }

    private void StartSleepTicker()
    {
        if (_sleepTimer is not null) return;
        _sleepTimer = new Timer(_ => TickSleep(), null, 1000, 1000);
    }

    private void StopSleepTicker()
    {
        _sleepTimer?.Dispose();
        _sleepTimer = null;
    }

    private void TickSleep()
    {
        if (_disposed || !_sleepState.Running) return;
        var tick = SleepTimerRules.Advance(_sleepState, IsPlaying);
        _sleepState = tick.State;
        _sleepFactor = tick.Factor;
        ApplyVolume();
        if (tick.Pause)
        {
            StopSleepTicker();
            try { _player?.Pause(); } catch { /* 设备可能已经断开 */ }
        }
        Publish();
    }

    /// <summary>一首歌真正播完时调用；处于等待阶段才收尾，并把暂停请求交给调用方。</summary>
    private bool HandleSleepTrackEnded()
    {
        var tick = SleepTimerRules.OnSongCompleted(_sleepState);
        _sleepState = tick.State;
        _sleepFactor = tick.Factor;
        ApplyVolume();
        if (!tick.Pause) return false;
        StopSleepTicker();
        try { _player?.Pause(); } catch { /* 已停止 */ }
        Publish();
        return true;
    }

    public void SetEqualizer(bool enabled, IReadOnlyList<double> gains)
    {
        var normalized = new double[EqualizerRules.NativeFrequencies.Length];
        for (int i = 0; i < normalized.Length; i++)
            normalized[i] = i < gains.Count ? EqualizerRules.ClampGain(gains[i]) : 0.0;
        lock (_gate)
        {
            _eqEnabled = enabled;
            _eqGains = normalized;
            _equalizer?.Configure(enabled, normalized);
        }
        // 低音/响度受均衡器总开关约束（对齐 Android），总开关一变就要重新算它们是否参与处理。
        ApplySoundEffectsConfiguration();
        Publish();
    }

    /// <summary>
    /// 把当前音效设置推到已有处理链上（切歌时由 BuildPipeline 直接构造，无需经过这里）。
    /// 与 <see cref="EqualizerSampleProvider"/> 一样只改配置，播放线程按块读取。
    /// </summary>
    private void ApplySoundEffectsConfiguration()
    {
        lock (_gate)
        {
            SoundEffectsSettings effects = _soundEffects;
            bool bassActive = SoundEffectsRules.BassActive(_eqEnabled, effects.BassBoost);
            bool loudnessActive = SoundEffectsRules.LoudnessActive(_eqEnabled, effects.Loudness);
            _bassBoost?.Configure(bassActive, SoundEffectsRules.BassGainDb(effects.BassBoost));
            _loudness?.Configure(loudnessActive, SoundEffectsRules.LoudnessGainDb(effects.Loudness));
            _spatial?.Configure(effects.Spatial, SoundEffectsRules.SpatialStrength(effects.Spatial));
        }
    }

    /// <summary>一次拿齐 DSP 需要的两个状态，避免分两次进锁读到不一致的组合。</summary>
    private (SoundEffectsSettings Effects, bool EqEnabled) SnapshotSoundEffects()
    {
        lock (_gate) return (_soundEffects, _eqEnabled);
    }

    /// <summary>暂停前先淡出再暂停：立刻 Pause 会在驱动缓冲里留下一个跳变，是常见爆音来源。</summary>
    private void RequestPauseWithFade(WasapiPlayer player)
    {
        var fade = _fade;
        if (fade is null)
        {
            player.Pause();
            return;
        }
        fade.FadeOut(SoundEffectsRules.PauseFadeSeconds);
        int delayMs = (int)Math.Ceiling(SoundEffectsRules.PauseFadeSeconds * 1000) + 30;
        var timer = new Timer(_ =>
        {
            if (_disposed) return;
            try { player.Pause(); } catch { /* 设备可能已断开 */ }
            Publish();
        }, null, delayMs, Timeout.Infinite);
        // 只保留最新的一次暂停请求：连点两下不该攒出两个定时器。
        Interlocked.Exchange(ref _pauseFadeTimer, timer)?.Dispose();
    }

    /// <summary>撤掉还没执行的"淡出后暂停"；返回是否真的撤掉了一个（调用方可能要补偿暂停）。</summary>
    private bool CancelPendingPauseFade()
    {
        Timer? pending = Interlocked.Exchange(ref _pauseFadeTimer, null);
        if (pending is null) return false;
        pending.Dispose();
        return true;
    }

    public void PlayAt(int index)
    {
        if (!_queue.SelectAt(index)) return;
        _ = StartCurrentAsync();
    }

    public void RemoveFromQueue(int songId)
    {
        bool wasCurrent = _queue.CurrentSong?.Id == songId;
        if (!_queue.RemoveSong(songId)) return;
        if (wasCurrent)
        {
            if (_queue.CurrentSong is null)
            {
                StopAndClearPipeline();
                Publish();
            }
            else
            {
                _ = StartCurrentAsync();
            }
        }
        else
        {
            Publish();
        }
    }

    public void ClearQueue()
    {
        _queue.SetSongs(Array.Empty<Song>());
        StopAndClearPipeline();
        Publish();
    }

    public bool MoveInQueue(int from, int to)
    {
        bool moved = _queue.MoveSong(from, to);
        if (moved) Publish();
        return moved;
    }

    /// <summary>
    /// 原生队列追加（Android PlayQueue.addNext/addToEnd 等价）：不重建解码管线、不动当前曲。
    /// 空队列返回 false，由调用方（AI 工具）退化为直接起播。
    /// </summary>
    public bool Enqueue(Song song, bool nextUp)
    {
        if (song is null) return false;
        if (_queue.CurrentSong is null) return false;
        if (nextUp) _queue.AddNext(song);
        else _queue.AddToEnd(song);
        Publish();
        return true;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        CancelPendingPauseFade();
        _tickTimer?.Dispose();
        _tickTimer = null;
        StopSleepTicker();
        StopAndClearPipeline();
        _loadGate.Dispose();
    }

    private async Task StartCurrentAsync(CancellationToken ct = default)
    {
        var song = _queue.CurrentSong;
        if (song is null) return;
        int version = Interlocked.Increment(ref _loadVersion);

        await _loadGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (version != _loadVersion) return;
            string playbackPath = song.FilePath;
            if (song.IsRemote)
            {
                try
                {
                    playbackPath = await _remoteCache.GetLocalPathAsync(song, ct).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _diagnostics = "远程缓存失败：" + ex.GetType().Name + ": " + ex.Message;
                    Publish();
                    return;
                }
            }
            Pipeline pipeline;
            try
            {
                pipeline = await Task.Run(() => BuildPipeline(song, playbackPath), ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _diagnostics = "输出链路失败：" + ex.GetType().Name + ": " + ex.Message;
                Publish();
                return;
            }
            if (version != _loadVersion)
            {
                pipeline.Dispose();
                return;
            }
            InstallPipeline(pipeline);
            try
            {
                pipeline.Player.Play();
            }
            catch (Exception ex)
            {
                _diagnostics = "开始播放失败：" + ex.Message;
            }
            StartTickTimer();
            Publish();
        }
        finally
        {
            _loadGate.Release();
        }
    }

    private Pipeline BuildPipeline(Song song, string playbackPath)
    {
        var reader = new MediaFoundationReader(playbackPath);
        var player = new WasapiPlayerBuilder()
            .WithLatency(40)
            .WithMmcssThreadPriority("Pro Audio")
            .WithLowLatency()
            .Build();

        var mix = player.DeviceMixFormat ?? reader.WaveFormat;
        ISampleProvider samples = reader.ToSampleProvider();
        if (samples.WaveFormat.SampleRate != mix.SampleRate)
            samples = new WdlResamplingSampleProvider(samples, mix.SampleRate);

        bool eqEnabled;
        double[] eqGains;
        SoundEffectsSettings effects;
        lock (_gate)
        {
            eqEnabled = _eqEnabled;
            eqGains = _eqGains.ToArray();
            effects = _soundEffects;
        }

        // DSP 顺序固定：EQ → 低音增强 → 响度补偿 → 虚拟环绕 → 淡入淡出 → 频谱 → 输出。
        // 低音/响度受均衡器总开关约束；环绕/淡入淡出独立（与 Android AudioFx apply 同语义）。
        var equalizer = new EqualizerSampleProvider(samples, eqEnabled, eqGains);
        var bassBoost = new BassBoostSampleProvider(
            equalizer,
            SoundEffectsRules.BassActive(eqEnabled, effects.BassBoost),
            SoundEffectsRules.BassGainDb(effects.BassBoost));
        var loudness = new LoudnessSampleProvider(
            bassBoost,
            SoundEffectsRules.LoudnessActive(eqEnabled, effects.Loudness),
            SoundEffectsRules.LoudnessGainDb(effects.Loudness));
        var spatial = new SpatialSampleProvider(
            loudness,
            effects.Spatial,
            SoundEffectsRules.SpatialStrength(effects.Spatial));
        var fade = new FadeSampleProvider(spatial);
        // 新曲从 0 淡入：跨曲窗口与用户设置同长；关着时保持 unity，开头不被吃掉。
        if (effects.Crossfade) fade.BeginFadeIn(PlaybackFadeRules.ClampWindowSeconds(effects.CrossfadeSeconds));

        var spectrum = new SpectrumAnalyzer(fade, BandCount);
        var pcm = mix.Encoding == WaveFormatEncoding.IeeeFloat
            ? (IWaveProvider)new SampleToWaveProvider(spectrum)
            : new SampleToWaveProvider16(spectrum);
        player.Init(pcm);
        player.Volume = (float)(_volume * _sleepFactor);
        player.PlaybackStopped += OnPlaybackStopped;

        string diagnostics = BuildDiagnostics(reader, player, effects, eqEnabled);
        return new Pipeline(player, reader, spectrum, equalizer, bassBoost, loudness, spatial, fade, diagnostics);
    }

    private void InstallPipeline(Pipeline pipeline)
    {
        // 新曲开始：上一次没执行完的"淡出后暂停"作废，否则会莫名其妙停住新曲。
        CancelPendingPauseFade();
        WasapiPlayer? oldPlayer;
        MediaFoundationReader? oldReader;
        lock (_gate)
        {
            oldPlayer = _player;
            oldReader = _reader;
            _player = pipeline.Player;
            _reader = pipeline.Reader;
            _spectrum = pipeline.Spectrum;
            _equalizer = pipeline.Equalizer;
            _bassBoost = pipeline.BassBoost;
            _loudness = pipeline.Loudness;
            _spatial = pipeline.Spatial;
            _fade = pipeline.Fade;
            _diagnostics = pipeline.Diagnostics;

            // 淡入相位从"换曲那一刻"开始按墙钟推进；关着淡入淡出时直接 Idle/满音量。
            FadeTick start = PlaybackFadeRules.OnSongChanged(
                _soundEffects.Crossfade, _soundEffects.CrossfadeSeconds);
            _crossfadePhase = start.Phase;
            _crossfadePhaseAtMs = Environment.TickCount64;
        }
        // 旧播放器 Stop() 也会发 PlaybackStopped；此时队列已经指向新曲，
        // 若不抑制会被误判为「播完」从而跳到下一首。
        bool previousSuppress = _suppressStop;
        _suppressStop = true;
        try
        {
            DisposePipeline(oldPlayer, oldReader);
        }
        finally
        {
            _suppressStop = previousSuppress;
        }
    }

    private void OnPlaybackStopped(object? sender, StoppedEventArgs e)
    {
        if (_suppressStop || _disposed) return;
        // 只认当前管线的停止事件，忽略被替换下来的旧播放器
        if (sender is WasapiPlayer player && player != _player) return;
        if (e.Exception is not null)
        {
            _diagnostics = "播放中断：" + e.Exception.Message;
            Publish();
            return;
        }
        _ui.Post(() => _ = HandleTrackEndedAsync());
    }

    private async Task HandleTrackEndedAsync()
    {
        try
        {
            // 睡眠定时处于「等待当前曲播完」时，这里截住自动下一曲。
            if (HandleSleepTrackEnded()) return;

            if (_queue.PlayMode == PlayMode.SingleRepeat)
            {
                SeekTo(0);
                _player?.Play();
                // 单曲循环不重建管线：尾段已经淡到 0，这里必须主动把包络淡回来。
                var (effects, _) = SnapshotSoundEffects();
                if (effects.Crossfade && _fade is not null)
                {
                    _fade.BeginFadeIn(PlaybackFadeRules.ClampWindowSeconds(effects.CrossfadeSeconds));
                    _crossfadePhase = FadePhase.FadingIn;
                    _crossfadePhaseAtMs = Environment.TickCount64;
                }
                Publish();
                return;
            }

            int before = _queue.CurrentIndex;
            var next = _queue.Next();
            if (next is null || _queue.CurrentIndex == before)
            {
                StopAndClearPipeline();
                Publish();
                return;
            }
            await StartCurrentAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _diagnostics = "自动下一首失败：" + ex.Message;
            Publish();
        }
    }

    private void StopAndClearPipeline()
    {
        _suppressStop = true;
        CancelPendingPauseFade();
        WasapiPlayer? player;
        MediaFoundationReader? reader;
        lock (_gate)
        {
            player = _player;
            reader = _reader;
            _player = null;
            _reader = null;
            _spectrum = null;
            _equalizer = null;
            _bassBoost = null;
            _loudness = null;
            _spatial = null;
            _fade = null;
            _crossfadePhase = FadePhase.Idle;
            _crossfadePhaseAtMs = 0;
        }
        DisposePipeline(player, reader);
        _suppressStop = false;
        _tickTimer?.Dispose();
        _tickTimer = null;
    }

    private static void DisposePipeline(WasapiPlayer? player, MediaFoundationReader? reader)
    {
        try { player?.Stop(); } catch { /* 设备可能已被回收 */ }
        try { player?.Dispose(); } catch { /* 同上 */ }
        try { reader?.Dispose(); } catch { /* 同上 */ }
    }

    private void StartTickTimer()
    {
        _tickTimer ??= new Timer(_ =>
        {
            if (!IsPlaying) return;
            try
            {
                UpdateCrossfade();
                var spectrum = _spectrum;
                if (spectrum is not null) spectrum.CopyBands(_bands);
            }
            catch
            {
                // 频谱/淡出只是修饰，不能影响播放
            }
            Publish();
        }, null, 0, _surfaceVisible ? 16 : 250);
    }

    /// <summary>
    /// 淡出只看"剩余时长"：进入窗口就把包络按剩余时间放到 0；用户把进度拖回中段则撤销淡出。
    /// tick 调一次，相位没变时只是一次比较与除法。
    /// </summary>
    private void UpdateCrossfade()
    {
        FadeSampleProvider? fade;
        MediaFoundationReader? reader;
        SoundEffectsSettings effects;
        lock (_gate)
        {
            fade = _fade;
            reader = _reader;
            effects = _soundEffects;
        }
        if (fade is null || reader is null || !effects.Crossfade) return;
        if (reader.WaveFormat.AverageBytesPerSecond <= 0) return;

        double duration = (double)reader.Length / reader.WaveFormat.AverageBytesPerSecond;
        double position = CurrentPositionMilliseconds() / 1000.0;
        double elapsed = (Environment.TickCount64 - _crossfadePhaseAtMs) / 1000.0;
        FadeTick tick = PlaybackFadeRules.Advance(
            _crossfadePhase,
            elapsed,
            position,
            duration,
            PlaybackFadeRules.ClampWindowSeconds(effects.CrossfadeSeconds));

        if (tick.Phase == _crossfadePhase) return;

        FadePhase previous = _crossfadePhase;
        _crossfadePhase = tick.Phase;
        _crossfadePhaseAtMs = Environment.TickCount64;
        if (tick.Phase == FadePhase.FadingOut)
        {
            double remaining = Math.Max(0.05, duration - position);
            // 以"剩余时长"为斜坡长度淡到 0：切歌点正好静音，不会突然掐断。
            fade.FadeTo(0.0f, remaining);
        }
        else if (previous == FadePhase.FadingOut)
        {
            // 拖回中段 / 时长变成未知：撤销淡出，否则这首会一直闷着。
            fade.ResetToUnity();
        }
    }

    private void Publish()
    {
        var snapshot = BuildSnapshot();
        _snapshot = snapshot;
        _ui.Post(() => Changed?.Invoke(this, snapshot));
    }

    private long CurrentPositionMilliseconds()
    {
        // Android 用 ExoPlayer.currentPosition；Windows 对应设备已播字节，
        // 而不是 MediaFoundationReader.Position（后者含解码预读，会比听到的位置超前）。
        var player = _player;
        var output = player?.OutputWaveFormat;
        if (player is not null && output is { AverageBytesPerSecond: > 0 })
        {
            long bytes = player.GetPosition();
            if (bytes >= 0) return (long)(bytes * 1000.0 / output.AverageBytesPerSecond);
        }

        var reader = _reader;
        if (reader is not null && reader.WaveFormat.AverageBytesPerSecond > 0)
            return (long)(reader.Position * 1000.0 / reader.WaveFormat.AverageBytesPerSecond);
        return 0;
    }

    private PlaybackSnapshot BuildSnapshot()
    {
        var reader = _reader;
        double duration = 0;
        double position = 0;
        if (reader is not null && reader.WaveFormat.AverageBytesPerSecond > 0)
        {
            duration = (double)reader.Length / reader.WaveFormat.AverageBytesPerSecond;
        }
        long rawMs = CurrentPositionMilliseconds();
        if (rawMs > 0) position = _position.Sample(rawMs, IsPlaying) / 1000.0;
        return new PlaybackSnapshot
        {
            CurrentSong = _queue.CurrentSong,
            Queue = _queue.Songs(),
            CurrentIndex = _queue.CurrentIndex,
            IsPlaying = IsPlaying,
            PositionSeconds = Math.Clamp(position, 0, duration),
            DurationSeconds = duration,
            Mode = _queue.PlayMode,
            Spectrum = _bands.ToArray(),
            Diagnostics = _diagnostics,
            Volume = _volume,
            SleepTimer = _sleepState,
        };
    }

    private static string BuildDiagnostics(
        MediaFoundationReader? reader,
        WasapiPlayer player,
        SoundEffectsSettings effects,
        bool eqEnabled)
    {
        if (reader is null) return "尚未初始化";
        var fmt = reader.WaveFormat;
        var mix = player.DeviceMixFormat ?? fmt;
        string bass = SoundEffectsRules.BassActive(eqEnabled, effects.BassBoost)
            ? effects.BassBoost + "/100"
            : "关";
        string loudness = SoundEffectsRules.LoudnessActive(eqEnabled, effects.Loudness)
            ? effects.Loudness + "/100"
            : "关";
        string spatial = effects.Spatial ? "开" : "关";
        string crossfade = effects.Crossfade
            ? PlaybackFadeRules.ClampWindowSeconds(effects.CrossfadeSeconds) + "s"
            : "关";
        return $"解码 MediaFoundation · {fmt.Encoding} {fmt.SampleRate / 1000.0:0.#}kHz {fmt.Channels}ch → " +
               $"混音 {mix.SampleRate / 1000.0:0.#}kHz {mix.Encoding}\n" +
               $"输出 {player.DeviceFriendlyName}\n" +
               $"低延迟模式 {(player.LowLatencyActive ? "开" : "关")} · MMCSS Pro Audio\n" +
               $"音效 低音 {bass} · 响度 {loudness} · 环绕 {spatial} · 淡入淡出 {crossfade}";
    }

    private sealed class Pipeline : IDisposable
    {
        public Pipeline(WasapiPlayer player, MediaFoundationReader reader, SpectrumAnalyzer spectrum,
            EqualizerSampleProvider equalizer, BassBoostSampleProvider bassBoost,
            LoudnessSampleProvider loudness, SpatialSampleProvider spatial, FadeSampleProvider fade,
            string diagnostics)
        {
            Player = player;
            Reader = reader;
            Spectrum = spectrum;
            Equalizer = equalizer;
            BassBoost = bassBoost;
            Loudness = loudness;
            Spatial = spatial;
            Fade = fade;
            Diagnostics = diagnostics;
        }

        public WasapiPlayer Player { get; }
        public MediaFoundationReader Reader { get; }
        public SpectrumAnalyzer Spectrum { get; }
        public EqualizerSampleProvider Equalizer { get; }
        public BassBoostSampleProvider BassBoost { get; }
        public LoudnessSampleProvider Loudness { get; }
        public SpatialSampleProvider Spatial { get; }
        public FadeSampleProvider Fade { get; }
        public string Diagnostics { get; }

        public void Dispose()
        {
            try { Player.Stop(); } catch { }
            try { Player.Dispose(); } catch { }
            try { Reader.Dispose(); } catch { }
        }
    }
}
