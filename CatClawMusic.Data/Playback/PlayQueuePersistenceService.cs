using System.Text;
using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Models;
using CatClawMusic.Core.Playback;
using CatClawMusic.Core.Settings;

namespace CatClawMusic.Data.Playback;

/// <summary>
/// 播放队列持久化：把 <see cref="QueueSnapshotCodec"/> 编码的「队列 + 当前索引 + 播放模式」写进
/// <see cref="AppSettings.PlayQueueSnapshot"/>，桌面重启后可恢复（不保存播放进度）。
///
/// 关键行为：
/// - **不覆盖其它设置**：每次保存先 <see cref="ISettingsStore.LoadAsync"/> 当前设置 → 只 with 队列快照字段 → 写回；
/// - **2 秒防抖**：连续切歌/切模式只落最后一次；<see cref="FlushAsync"/> 立即落盘（测试/退出前用）；
/// - **上限**：最多 <see cref="MaxSongs"/> 首、编码后最多 <see cref="MaxSnapshotBytes"/> 字节，超限从尾部截断并夹紧索引；
/// - **坏数据不抛**：解码失败/空串/旧格式返回 null；
/// - 空队列保存等价于清空快照。
///
/// 线程安全：待写状态用一把小锁保护；真正的读设置→写设置在 <see cref="SemaphoreSlim"/> 上串行，
/// 避免防抖任务与 Flush 并发互相覆盖。
/// </summary>
public sealed class PlayQueuePersistenceService : IPlayQueuePersistenceService, IDisposable
{
    /// <summary>最多持久化的歌曲数（Android 队列上限同量级），超出从尾部丢弃。</summary>
    public const int MaxSongs = 500;

    /// <summary>快照文本上限（UTF-8 字节）：500 首中文歌名/路径也远小于这个量级。</summary>
    public const int MaxSnapshotBytes = 256 * 1024;

    /// <summary>默认防抖间隔：连续切歌时只在停手 2 秒后落一次盘。</summary>
    public static readonly TimeSpan DefaultDebounce = TimeSpan.FromSeconds(2);

    private readonly ISettingsStore _settings;
    private readonly TimeSpan _debounce;
    private readonly object _gate = new();
    private readonly SemaphoreSlim _writeGate = new(1, 1);

    private PendingWrite? _pending;
    private CancellationTokenSource? _debounceCts;
    private long _version;
    private bool _disposed;

    /// <param name="settings">应用设置存储（settings.json）。</param>
    /// <param name="debounce">防抖间隔；测试可传较小值/零，默认 2 秒。</param>
    public PlayQueuePersistenceService(ISettingsStore settings, TimeSpan? debounce = null)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _debounce = debounce ?? DefaultDebounce;
        if (_debounce < TimeSpan.Zero) _debounce = TimeSpan.Zero;
    }

    /// <summary>最近一次读写失败原因（成功写入后清空）；持久化失败不影响播放。</summary>
    public string? LastError { get; private set; }

    /// <inheritdoc />
    public Task SaveAsync(
        IReadOnlyList<Song> queue,
        int currentIndex,
        PlayMode mode,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        PlayQueue.PlayQueueSnapshot? snapshot = BuildSnapshot(queue, currentIndex, mode);
        PendingWrite pending;
        CancellationTokenSource cts;
        lock (_gate)
        {
            if (_disposed) return Task.CompletedTask;
            _version++;
            pending = new PendingWrite(snapshot, _version);
            _pending = pending;
            _debounceCts?.Cancel();
            _debounceCts?.Dispose();
            cts = new CancellationTokenSource();
            _debounceCts = cts;
        }
        // 防抖延后写入；任务内部已完成异常收敛（LastError），无需等待。
        _ = DebouncedWriteAsync(pending, cts.Token);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public async Task<PlayQueue.PlayQueueSnapshot?> LoadAsync(CancellationToken ct = default)
    {
        AppSettings settings;
        try
        {
            settings = await _settings.LoadAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            return null;
        }

        string text = settings.PlayQueueSnapshot ?? "";
        if (text.Length == 0) return null;
        if (Encoding.UTF8.GetByteCount(text) > MaxSnapshotBytes) return null;

        try
        {
            PlayQueue.PlayQueueSnapshot decoded = QueueSnapshotCodec.Decode(text);
            return Normalize(decoded);
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            return null;
        }
    }

    /// <inheritdoc />
    public async Task ClearAsync(CancellationToken ct = default)
    {
        CancellationTokenSource? cts;
        long version;
        lock (_gate)
        {
            if (_disposed) return;
            _version++;
            version = _version;
            _pending = new PendingWrite(null, version);
            cts = _debounceCts;
            _debounceCts = null;
        }
        cts?.Cancel();
        cts?.Dispose();

        await PersistAsync(new PendingWrite(null, version), ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task FlushAsync(CancellationToken ct = default)
    {
        PendingWrite? pending;
        CancellationTokenSource? cts;
        lock (_gate)
        {
            pending = _pending;
            cts = _debounceCts;
            _debounceCts = null;
        }
        cts?.Cancel();
        cts?.Dispose();
        if (pending is null) return;
        await PersistAsync(pending, ct).ConfigureAwait(false);
    }

    public void Dispose()
    {
        CancellationTokenSource? cts;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _pending = null;
            cts = _debounceCts;
            _debounceCts = null;
        }
        cts?.Cancel();
        cts?.Dispose();
    }

    // ───────────────────────────── 内部 ─────────────────────────────

    private async Task DebouncedWriteAsync(PendingWrite pending, CancellationToken token)
    {
        try
        {
            if (_debounce > TimeSpan.Zero)
                await Task.Delay(_debounce, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return; // 有更新的保存请求，交给最新那一次。
        }

        PendingWrite? latest;
        lock (_gate)
        {
            if (_disposed) return;
            latest = _pending;
        }
        // 只写最新状态：即使本次延迟抢在切歌前完成，也落用户当前队列。
        if (latest is not null) await PersistAsync(latest, CancellationToken.None).ConfigureAwait(false);
    }

    /// <summary>
    /// 读当前设置 → 只改队列快照字段 → 写回。写失败收敛到 <see cref="LastError"/>。
    /// 成功/失败后若待写版本未变则清空 pending，避免 Flush 重复写。
    /// </summary>
    private async Task PersistAsync(PendingWrite pending, CancellationToken ct)
    {
        await _writeGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            string encoded = pending.Snapshot is null ? "" : EncodeLimited(pending.Snapshot);
            AppSettings current = await _settings.LoadAsync(ct).ConfigureAwait(false);
            if (string.Equals(current.PlayQueueSnapshot ?? "", encoded, StringComparison.Ordinal))
            {
                LastError = null;
                return;
            }
            AppSettings updated = current with { PlayQueueSnapshot = encoded };
            await _settings.SaveAsync(updated, ct).ConfigureAwait(false);
            LastError = null;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // 队列持久化失败不能影响播放；下次保存/Flush 会重试。
            LastError = ex.Message;
        }
        finally
        {
            lock (_gate)
            {
                if (_pending is not null && _pending.Version == pending.Version)
                    _pending = null;
            }
            _writeGate.Release();
        }
    }

    /// <summary>队列 → 快照；空队列/全是 null 返回 null（= 清空快照）。索引与模式先规范化。</summary>
    private static PlayQueue.PlayQueueSnapshot? BuildSnapshot(
        IReadOnlyList<Song>? queue,
        int currentIndex,
        PlayMode mode)
    {
        if (queue is null || queue.Count == 0) return null;
        var songs = new List<Song>(Math.Min(queue.Count, MaxSongs));
        foreach (Song song in queue)
        {
            if (song is null) continue;
            songs.Add(song);
            if (songs.Count >= MaxSongs) break;
        }
        if (songs.Count == 0) return null;
        int index = Math.Clamp(currentIndex, 0, songs.Count - 1);
        PlayMode safeMode = Enum.IsDefined(mode) ? mode : PlayMode.ListRepeat;
        return new PlayQueue.PlayQueueSnapshot(songs, index, safeMode);
    }

    /// <summary>解码结果规范化：截到 500 首、索引夹紧、模式回落；没有歌返回 null（坏数据）。</summary>
    private static PlayQueue.PlayQueueSnapshot? Normalize(PlayQueue.PlayQueueSnapshot snapshot)
    {
        var songs = new List<Song>(Math.Min(snapshot.Songs.Count, MaxSongs));
        foreach (Song song in snapshot.Songs)
        {
            if (song is null) continue;
            songs.Add(song);
            if (songs.Count >= MaxSongs) break;
        }
        if (songs.Count == 0) return null;
        int index = Math.Clamp(snapshot.CurrentIndex, 0, songs.Count - 1);
        PlayMode mode = Enum.IsDefined(snapshot.Mode) ? snapshot.Mode : PlayMode.ListRepeat;
        return new PlayQueue.PlayQueueSnapshot(songs, index, mode);
    }

    /// <summary>
    /// 编码并按 256KB 上限截断：保留靠前的歌（二分找最大可放下前缀），索引跟着夹紧。
    /// （正常 500 首中英文歌名/路径远达不到 256KB，这里只防异常长字符串把 settings.json 撑爆。）
    /// </summary>
    private static string EncodeLimited(PlayQueue.PlayQueueSnapshot snapshot)
    {
        var songs = snapshot.Songs.Take(MaxSongs).ToList();
        int index = songs.Count == 0 ? -1 : Math.Clamp(snapshot.CurrentIndex, 0, songs.Count - 1);
        string Encode(int count) => QueueSnapshotCodec.Encode(new PlayQueue.PlayQueueSnapshot(
            songs.Take(count).ToList(),
            Math.Min(index, Math.Max(0, count - 1)),
            snapshot.Mode));

        string encoded = Encode(songs.Count);
        if (songs.Count == 0 || Encoding.UTF8.GetByteCount(encoded) <= MaxSnapshotBytes)
            return encoded;

        // 超 256KB：二分找「最大的能放下的前缀」，避免逐首重编码（异常长字符串时是 O(n²)）。
        int low = 0, high = songs.Count - 1, best = 0;
        while (low <= high)
        {
            int middle = low + (high - low) / 2;
            string candidate = Encode(middle);
            if (Encoding.UTF8.GetByteCount(candidate) <= MaxSnapshotBytes)
            {
                best = middle;
                encoded = candidate;
                low = middle + 1;
            }
            else
            {
                high = middle - 1;
            }
        }
        return best == 0 ? Encode(0) : encoded;
    }

    private sealed record PendingWrite(PlayQueue.PlayQueueSnapshot? Snapshot, long Version);
}
