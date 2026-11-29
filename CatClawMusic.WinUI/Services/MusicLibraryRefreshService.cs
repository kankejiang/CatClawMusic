namespace CatClawMusic.WinUI.Services;

/// <summary>
/// 「某首歌的元数据/封面/歌词已写回」的通知参数。
/// <para><see cref="SongId"/> 小于等于 0 表示不知道具体哪首（曲库整体变化），订阅方按「当前曲目」处理。</para>
/// </summary>
public sealed class SongRefreshEventArgs : EventArgs
{
    public SongRefreshEventArgs(int songId, string reason)
    {
        SongId = songId;
        Reason = reason;
    }

    public int SongId { get; }

    public string Reason { get; }

    /// <summary>本次通知是否涉及 <paramref name="songId"/> 这首歌。</summary>
    public bool Matches(int songId) => SongId <= 0 || SongId == songId;
}

/// <summary>
/// 曲库写回刷新总线（Android <c>SongMetadataRefreshBus</c> + <c>LyricsRefreshBus</c> 的桌面等价物）。
/// 已打开的页面（正在播放 / 全屏歌词 / 曲库列表）各自缓存了旧标题、旧封面，
/// 写盘方在成功后广播一次，订阅方自己决定重读多少。
/// </summary>
public interface IMusicLibraryRefreshService
{
    /// <summary>单曲元数据/封面/歌词已写回（可能在任意线程触发）。</summary>
    event EventHandler<SongRefreshEventArgs>? SongChanged;

    /// <summary>曲库整体可能变化（批量任务、收藏/歌单批量改动，可能在任意线程触发）。</summary>
    event EventHandler? LibraryChanged;

    /// <summary>单曲写回成功时调用；<paramref name="songId"/> 传 0 表示「当前曲目」。</summary>
    void NotifySongChanged(int songId, string reason = "");

    /// <summary>批量写回完成时调用；会同时按「当前曲目」补发一次 <see cref="SongChanged"/>。</summary>
    void NotifyLibraryChanged(string reason = "");
}

/// <summary>
/// 进程内单例事件总线。触发方与订阅方都不需要知道对方存在；
/// 单个订阅方抛异常不阻断其它订阅方，也不影响触发方（写盘流程不能被 UI 刷新拖垮）。
/// </summary>
public sealed class MusicLibraryRefreshService : IMusicLibraryRefreshService
{
    private readonly object _gate = new();
    private EventHandler<SongRefreshEventArgs>? _songChanged;
    private EventHandler? _libraryChanged;

    public event EventHandler<SongRefreshEventArgs>? SongChanged
    {
        add
        {
            lock (_gate) _songChanged += value;
        }
        remove
        {
            lock (_gate) _songChanged -= value;
        }
    }

    public event EventHandler? LibraryChanged
    {
        add
        {
            lock (_gate) _libraryChanged += value;
        }
        remove
        {
            lock (_gate) _libraryChanged -= value;
        }
    }

    public void NotifySongChanged(int songId, string reason = "")
    {
        EventHandler<SongRefreshEventArgs>[] handlers = Snapshot(_songChanged);
        if (handlers.Length == 0) return;

        var args = new SongRefreshEventArgs(songId, reason);
        foreach (EventHandler<SongRefreshEventArgs> handler in handlers)
        {
            try
            {
                handler(this, args);
            }
            catch
            {
                // 订阅方刷新失败与触发方无关：吞掉，继续通知其它页面。
            }
        }
    }

    public void NotifyLibraryChanged(string reason = "")
    {
        foreach (EventHandler handler in Snapshot(_libraryChanged))
        {
            try
            {
                handler(this, EventArgs.Empty);
            }
            catch
            {
                // 同上：单个订阅方异常不外溢。
            }
        }

        // 曲库整体变了，正在播放那首歌所在行也可能变：补发一次「当前曲目」通知，
        // 页面因此只需订阅一个 SongChanged，不必再各写一套 LibraryChanged 处理。
        NotifySongChanged(0, reason);
    }

    private EventHandler<T>[] Snapshot<T>(EventHandler<T>? handlers) where T : EventArgs =>
        handlers is null ? Array.Empty<EventHandler<T>>() : handlers.GetInvocationList().Cast<EventHandler<T>>().ToArray();

    private EventHandler[] Snapshot(EventHandler? handlers) =>
        handlers is null ? Array.Empty<EventHandler>() : handlers.GetInvocationList().Cast<EventHandler>().ToArray();
}
