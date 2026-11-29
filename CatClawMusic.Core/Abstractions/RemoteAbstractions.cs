namespace CatClawMusic.Core.Abstractions;

/// <summary>CatClaw Server <c>/api/status</c> 载荷（字段对齐服务端 C# <c>ServerStatus</c>）。</summary>
public sealed record CatClawServerStatus(
    int Songs = 0,
    int Artists = 0,
    int Albums = 0,
    int DhtPeers = 0,
    int RateLimit = 0,
    string Device = "");

/// <summary>
/// CatClaw Server 的歌曲 DTO（字段对齐服务端 C# <c>ServerSong</c> 的 <c>[JsonPropertyName]</c> 小写下划线；
/// 客户端解析大小写/下划线都不敏感）。时长单位秒，DateModified 可能是秒或毫秒（导入器归一化）。
/// </summary>
public sealed record CatClawServerSong(
    int Id,
    string Title,
    string Artist,
    string Album,
    int DurationSeconds,
    string FilePath,
    long FileSize,
    int Bitrate,
    int TrackNumber,
    int Year,
    string? Genre,
    long ArtistId,
    long AlbumId,
    string? CoverArtPath,
    long DateModified,
    string? LyricsPath);

/// <summary>CatClaw Server 连接配置（设置页下一轮填；ApiKey 为空则不带鉴权头）。</summary>
public sealed record CatClawServerConfig(
    string BaseUrl,
    string? ApiKey = null,
    int PageSize = CatClawServerRules.DefaultPageSize,
    int MaxSongs = CatClawServerRules.DefaultMaxSongs);

/// <summary>导入选项：分页大小、总量上限（防服务端异常翻页打爆）、是否更新已有行。</summary>
public sealed record CatClawServerImportOptions(
    int PageSize = CatClawServerRules.DefaultPageSize,
    int MaxSongs = CatClawServerRules.DefaultMaxSongs,
    bool UpdateExisting = true);

/// <summary>CatClaw Server 的固定约定（RemoteId 前缀、端点、上限），客户端/导入器/设置页共用。</summary>
public static class CatClawServerRules
{
    /// <summary>与 Android <c>CatClawServerImporter</c> 同前缀语义；Windows 任务约定为 <c>catclaw:</c>。</summary>
    public const string RemoteIdPrefix = "catclaw:";

    public const int DefaultPageSize = 200;

    /// <summary>全量导入上限：服务端忽略分页时防止无限翻页/内存爆掉。</summary>
    public const int DefaultMaxSongs = 20_000;

    public const string ApiKeyHeader = "X-Api-Key";

    public static string RemoteId(int serverSongId) => RemoteIdPrefix + serverSongId;

    public static string StreamPath(int serverSongId) => "/api/stream/" + serverSongId;

    /// <summary>把服务端返回的相对封面/歌词路径拼到服务器根上；已是 http(s) 绝对地址则原样返回。</summary>
    public static string? ResolveAssetUrl(string? baseUrl, string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        string trimmed = path.Trim();
        if (trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            return trimmed;
        if (string.IsNullOrWhiteSpace(baseUrl)) return null;
        return baseUrl.TrimEnd('/') + "/" + trimmed.TrimStart('/');
    }
}

/// <summary>
/// CatClaw Server（NAS 端）HTTP 客户端：状态 / 歌曲分页 / 搜索 / 流地址 / 封面路径。
/// 失败返回 null/空 + <see cref="LastError"/>，不抛（只有调用方取消才抛）。
/// </summary>
public interface ICatClawServerClient
{
    /// <summary>最近一次请求的失败原因；成功调用会清空。</summary>
    string? LastError { get; }

    /// <summary>服务器地址是否有效（空/非 http(s) 视为未配置，不发请求）。</summary>
    bool IsConfigured { get; }

    string BaseUrl { get; }

    /// <summary>轻量连通性测试（GET /api/status 是否 2xx）。</summary>
    Task<bool> TestConnectionAsync(CancellationToken ct = default);

    Task<CatClawServerStatus?> GetStatusAsync(CancellationToken ct = default);

    /// <summary>分页歌曲列表；服务端返回数组或 { songs: [...] } 包装都兼容。</summary>
    Task<IReadOnlyList<CatClawServerSong>> GetSongsAsync(
        int page = 1,
        int pageSize = CatClawServerRules.DefaultPageSize,
        CancellationToken ct = default);

    /// <summary>关键词搜索（空格按 %20 转义，与 .NET Uri.EscapeDataString 一致）。</summary>
    Task<IReadOnlyList<CatClawServerSong>> SearchAsync(string keyword, CancellationToken ct = default);

    /// <summary>可播放的流地址（<c>{base}/api/stream/{id}</c>）；未配置返回空串。</summary>
    Task<string?> ResolveStreamUrlAsync(int songId, CancellationToken ct = default);

    /// <summary>同步版流地址拼接（导入器批量用，纯字符串操作）。</summary>
    string ResolveStreamUrl(int songId);

    /// <summary>封面绝对 URL；相对路径按服务器根解析，空返回 null。</summary>
    string? CoverUrl(string? coverArtPath);

    /// <summary>通用资源（封面/歌词相对路径）绝对 URL。</summary>
    string? AssetUrl(string? path);
}

/// <summary>
/// 把 CatClaw Server 歌曲清单导入本地曲库（远程曲约定：<c>RemoteId="catclaw:&lt;id&gt;"</c>、
/// Source=WebDAV、Protocol=WebDAV、FilePath=可播放 stream URL、封面写 RemoteCoverPath）。
/// 去重按 RemoteId；再次导入是增量更新（同一事务，已存在行更新、不存在插入）。
/// </summary>
public interface ICatClawServerImporter
{
    Task<RemoteImportResult> ImportAsync(
        ICatClawServerClient client,
        CatClawServerImportOptions? options = null,
        IProgress<RemoteImportProgress>? progress = null,
        CancellationToken ct = default);
}
