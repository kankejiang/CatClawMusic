using CatClawMusic.Core.Models;

namespace CatClawMusic.Core.Abstractions;

/// <summary>远程连接配置的持久化入口；密码只留在本机 SQLite。</summary>
public interface IConnectionRepository
{
    Task<IReadOnlyList<ConnectionProfile>> GetAllAsync(CancellationToken ct = default);
    Task<ConnectionProfile?> GetAsync(int id, CancellationToken ct = default);
    Task<int> SaveAsync(ConnectionProfile profile, CancellationToken ct = default);
    Task<bool> DeleteAsync(int id, CancellationToken ct = default);
    Task SetEnabledAsync(int id, bool enabled, CancellationToken ct = default);
}

public sealed record RemoteTestResult(bool Ok, string Message);

public sealed record RemoteImportResult(int Tracks, int Inserted, int Updated, long ElapsedMs);

public sealed record RemoteImportProgress(int Done, int Total, string Detail = "");

public sealed record RemoteBackfillResult(
    int Total,
    int Updated,
    int Skipped,
    int Failed,
    long ElapsedMs);

public enum RemoteCacheKind
{
    Audio,
    Covers,
    Lyrics,
    All,
}

public sealed record RemoteCacheStats(
    long AudioBytes,
    int AudioFiles,
    long CoverBytes,
    int CoverFiles,
    long LyricsBytes,
    int LyricsFiles)
{
    public long TotalBytes => AudioBytes + CoverBytes + LyricsBytes;
    public int TotalFiles => AudioFiles + CoverFiles + LyricsFiles;
}

/// <summary>远程缓存查看/清理；文件系统枚举留在 Data，ViewModel 只拿统计数字。</summary>
public interface IRemoteCacheService
{
    Task<RemoteCacheStats> GetStatsAsync(CancellationToken ct = default);
    Task<RemoteCacheStats> ClearAsync(RemoteCacheKind kind, CancellationToken ct = default);
}

/// <summary>
/// 远程音源测试与导入。实现只放 Data（HTTP、XML/JSON、SQLite 都在那一层）；
/// ViewModel 只拿结果，不碰 HttpClient。
/// </summary>
public interface IRemoteSourceService
{
    Task<RemoteTestResult> TestAsync(ConnectionProfile profile, CancellationToken ct = default);

    Task<RemoteImportResult> ImportAsync(
        ConnectionProfile profile,
        IProgress<RemoteImportProgress>? progress = null,
        CancellationToken ct = default);

    /// <summary>
    /// WebDAV/SMB 导入时只拿到了文件名，时长/歌手可能为空；这里把音频缓存到本地后用
    /// TagLib 读标签补全。Navidrome 的清单本身带完整元数据，直接返回 0。
    /// </summary>
    Task<RemoteBackfillResult> BackfillMetadataAsync(
        ConnectionProfile profile,
        IProgress<RemoteImportProgress>? progress = null,
        CancellationToken ct = default);
}

/// <summary>
/// 远程歌曲本地缓存。MediaFoundation 不能稳定读取带 Basic Auth 的 WebDAV URL，
/// 播放前先按 Song 的远端身份落成临时音频文件，播放器只认本地路径。
/// </summary>
public interface IRemoteTrackCache
{
    Task<string> GetLocalPathAsync(Song song, CancellationToken ct = default);
}

/// <summary>
/// 远程封面缓存。封面 URL 常带 Basic Auth 或 Subsonic token，直接交给 XAML
/// 图片加载器既不可靠也不安全；导入时先落成本地图片，再写进 CoverArtPath。
/// </summary>
public interface IRemoteArtworkCache
{
    Task<string?> GetLocalPathAsync(string cacheKey, string url, CancellationToken ct = default);
}

/// <summary>
/// WebDAV 侧车歌词缓存。歌词 URL 同样可能带 Basic Auth / token，先落本地再写 LyricsPath，
/// 这样 <see cref="ILyricsService"/> 不用认识远程协议。
/// </summary>
public interface IRemoteLyricsCache
{
    Task<string?> GetLocalPathAsync(
        string cacheKey,
        string url,
        string remotePath,
        CancellationToken ct = default);

    /// <summary>Subsonic 的歌词是内联文本，没有可下载 URL；直接写进歌词缓存。</summary>
    Task<string?> SaveTextAsync(
        string cacheKey,
        string remoteId,
        string text,
        CancellationToken ct = default);
}

