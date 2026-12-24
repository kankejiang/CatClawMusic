namespace CatClawMusic.Core.Models;

/// <summary>
/// 顺序（ordinal）就是 DB 里 Source 列的整数，必须与 Android 端 <c>SongSource</c> 逐位对齐。
/// 由 <c>SourceOrdinalParityTests</c> 钉住。
/// </summary>
public enum SongSource
{
    Local = 0,
    WebDAV = 1,
    SMB = 2,
    Cache = 3,
}

/// <summary>
/// 与 DB 的 Protocol 列对齐：远程协议，用于区分 WebDAV 与 Navidrome / Emby / Jellyfin / Plex。
/// 只能往后追加（ordinal 就是库里的整数值），并与 Android <c>ProtocolType</c> 逐位一致。
/// </summary>
public enum ProtocolType
{
    WebDAV = 0,
    Navidrome = 1,
    SMB = 2,
    Emby = 3,
    Jellyfin = 4,
    Plex = 5,
    Dlna = 6,
    Nfs = 7,
    Ftp = 8,
    Sftp = 9,
}

/// <summary>
/// 领域歌曲模型，对齐 Android <c>core/model/Song.kt</code>。
/// Duration 契约与 Android/MAUI 一致，单位是**秒**；FilePath 对本地曲是真实路径。
/// </summary>
public sealed record Song
{
    public int Id { get; init; }
    public string Title { get; init; } = "";
    public string Artist { get; init; } = "";
    public string Album { get; init; } = "";
    public int DurationSeconds { get; init; }
    public string FilePath { get; init; } = "";
    public long FileSizeBytes { get; init; }
    public int BitrateKbps { get; init; }
    public int TrackNumber { get; init; }
    public int Year { get; init; }
    public string? Genre { get; init; }
    public long DateAdded { get; init; }
    public long DateModified { get; init; }
    public string? CoverArtPath { get; init; }
    public string? LyricsPath { get; init; }
    public SongSource Source { get; init; } = SongSource.Local;
    public ProtocolType Protocol { get; init; } = ProtocolType.WebDAV;
    public string? RemoteId { get; init; }
    public string? RemoteCoverPath { get; init; }
    public long MediaStoreId { get; init; }
    public int ArtistId { get; init; }
    public int AlbumId { get; init; }

    public bool IsRemote =>
        Source != SongSource.Local ||
        FilePath.StartsWith("http", StringComparison.OrdinalIgnoreCase);
}
