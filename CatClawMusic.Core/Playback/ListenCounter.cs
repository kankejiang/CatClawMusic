namespace CatClawMusic.Core.Playback;

/// <summary>
/// 「一次聆听」的判定：只看状态迁移——正在播的那首歌变了才算一次。
/// 暂停/恢复/缓冲各记一次会让常听排行虚高；只在点击处记又会漏掉自动切歌。
/// </summary>
public sealed class ListenCounter
{
    private int _lastSongId;

    /// <returns>需要记录聆听的歌曲 id；null 表示这次状态不算一次新聆听。</returns>
    public int? OnPublish(int songId, bool playing)
    {
        if (!playing || songId <= 0) return null;
        if (songId == _lastSongId) return null;
        _lastSongId = songId;
        return songId;
    }

    public void OnQueueCleared() => _lastSongId = 0;
}
