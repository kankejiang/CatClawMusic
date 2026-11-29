using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Models;
using CatClawMusic.Core.Playback;

namespace CatClawMusic.WinUI.Services;

/// <summary>
/// 播放队列的桌面生命周期接线：启动恢复（暂停态）+ 队列/模式变化落盘 + 清空/退出处理。
/// 接口放 WinUI Services（与 <see cref="ISystemMediaControlsService"/> 同模式）：这是宿主生命周期，
/// 不是领域契约；持久化本身在 Core/Data 的 <see cref="IPlayQueuePersistenceService"/>。
/// </summary>
public interface IPlaybackQueueRestoreService : IDisposable
{
    /// <summary>开始恢复并订阅播放状态变化；重复调用无副作用。</summary>
    void Start();

    /// <summary>退出前强制把防抖中的快照落盘（窗口 Closed 调用）；失败静默。</summary>
    Task FlushAsync();
}

/// <summary>
/// 队列恢复服务：
/// <list type="bullet">
/// <item>启动：LoadAsync → 有快照且当前无播放曲 → PlayAsync 恢复队列 → SetMode → 立即暂停（队列回来但不自动响）；</item>
/// <item>变化：只在「队列长度 / 当前曲 Id / 播放模式」变化时 SaveAsync（服务内部 2s 防抖），播放进度变化不落盘；</item>
/// <item>清空：队列被清空 → ClearAsync；退出：FlushAsync 强制落盘；</item>
/// <item>恢复期间（Load → 恢复动作结束）不响应 Changed，避免把空队列/旧队列写回去。</item>
/// </list>
/// 全部失败静默降级：持久化异常绝不影响播放。
/// </summary>
public sealed class PlaybackQueueRestoreService : IPlaybackQueueRestoreService
{
    private readonly IPlaybackService _playback;
    private readonly IPlayQueuePersistenceService _persistence;
    private readonly IUiDispatcher _ui;
    private readonly object _gate = new();

    private bool _started;
    private bool _disposed;

    /// <summary>恢复流程进行中：这段时间内收到的 Changed 一律视为「恢复自身产生的状态」。</summary>
    private volatile bool _restoring = true;

    private int _lastQueueCount = -1;
    private int _lastSongId = -1;
    private PlayMode _lastMode = PlayMode.ListRepeat;
    private bool _hasBaseline;

    public PlaybackQueueRestoreService(
        IPlaybackService playback,
        IPlayQueuePersistenceService persistence,
        IUiDispatcher ui)
    {
        _playback = playback;
        _persistence = persistence;
        _ui = ui;
    }

    public void Start()
    {
        if (_started || _disposed) return;
        _started = true;
        _playback.Changed += OnPlaybackChanged;
        // 恢复在 UI 线程发起：PlayAsync/TogglePlayPause 的后续通知与页面状态都在同一线程上收敛。
        _ui.Post(() => _ = RestoreAsync());
    }

    private async Task RestoreAsync()
    {
        try
        {
            PlayQueue.PlayQueueSnapshot? snapshot = await _persistence.LoadAsync().ConfigureAwait(true);

            // 只在「有快照且当前没在放歌」时恢复：避免把用户刚点开的播放覆盖掉。
            if (snapshot is { Songs.Count: > 0 } && _playback.Snapshot.CurrentSong is null)
            {
                int index = Math.Clamp(snapshot.CurrentIndex, 0, snapshot.Songs.Count - 1);
                await _playback.PlayAsync(snapshot.Songs, index).ConfigureAwait(true);

                try
                {
                    _playback.SetMode(snapshot.Mode);
                }
                catch
                {
                    // 播放模式恢复失败不影响队列；保持默认模式即可。
                }

                // Android 语义：桌面重启后队列回来，但停在暂停态（不自动响）。
                if (_playback.Snapshot.IsPlaying) _playback.TogglePlayPause();
            }
        }
        catch
        {
            // 快照损坏/解码失败：按「没有快照」处理，不阻断启动。
        }
        finally
        {
            // 以恢复后的真实状态作为基线：恢复动作本身不该再被当成用户变化写回去。
            CaptureBaseline(_playback.Snapshot);
            _restoring = false;
        }
    }

    private void OnPlaybackChanged(object? sender, PlaybackSnapshot snapshot)
    {
        if (_disposed || _restoring) return;

        int queueCount = snapshot.Queue.Count;
        int songId = snapshot.CurrentSong?.Id ?? 0;
        PlayMode mode = snapshot.Mode;

        bool changed;
        lock (_gate)
        {
            changed = !_hasBaseline
                      || queueCount != _lastQueueCount
                      || songId != _lastSongId
                      || mode != _lastMode;
            if (changed)
            {
                _lastQueueCount = queueCount;
                _lastSongId = songId;
                _lastMode = mode;
                _hasBaseline = true;
            }
        }

        if (!changed) return;

        if (queueCount == 0)
        {
            _ = ClearAsync();
            return;
        }

        int index = Math.Clamp(snapshot.CurrentIndex, 0, queueCount - 1);
        IReadOnlyList<Song> queue = snapshot.Queue;
        _ = SaveAsync(queue, index, mode);
    }

    private void CaptureBaseline(PlaybackSnapshot snapshot)
    {
        lock (_gate)
        {
            _lastQueueCount = snapshot.Queue.Count;
            _lastSongId = snapshot.CurrentSong?.Id ?? 0;
            _lastMode = snapshot.Mode;
            _hasBaseline = true;
        }
    }

    private async Task SaveAsync(IReadOnlyList<Song> queue, int index, PlayMode mode)
    {
        try
        {
            await _persistence.SaveAsync(queue, index, mode).ConfigureAwait(false);
        }
        catch
        {
            // 落盘失败（磁盘满/只读）不影响播放。
        }
    }

    private async Task ClearAsync()
    {
        try
        {
            await _persistence.ClearAsync().ConfigureAwait(false);
        }
        catch
        {
            // 清空失败同样静默。
        }
    }

    public async Task FlushAsync()
    {
        try
        {
            await _persistence.FlushAsync().ConfigureAwait(false);
        }
        catch
        {
            // 退出路径不因落盘失败中断。
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            _playback.Changed -= OnPlaybackChanged;
        }
        catch
        {
            // 退出路径忽略退订异常。
        }
    }
}
