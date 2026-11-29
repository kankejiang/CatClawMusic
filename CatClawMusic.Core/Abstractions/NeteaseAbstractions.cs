using CatClawMusic.Core.Netease;

namespace CatClawMusic.Core.Abstractions;

/// <summary>网易云在线曲目；Id 是网易云 song id，播放地址需要另行解析。</summary>
public sealed record OnlineTrack(
    string Id,
    string Title,
    string Artist,
    string Album,
    int DurationSeconds,
    string? CoverUrl,
    bool Vip,
    bool Blocked)
{
    public string DurationText
    {
        get
        {
            int seconds = Math.Max(0, DurationSeconds);
            return seconds >= 3600
                ? $"{seconds / 3600:0}:{seconds % 3600 / 60:00}:{seconds % 60:00}"
                : $"{seconds / 60:00}:{seconds % 60:00}";
        }
    }
}

public sealed record OnlinePlaylist(
    string Id,
    string Name,
    string? CoverUrl,
    string? Description,
    int SongCount,
    long PlayCount);

public sealed record OnlineAccount(string UserId, string Nickname, string? AvatarUrl);

public sealed record OnlineLyrics(string Lrc, string? Translation, string? Roma);

public sealed record NeteaseActionResult(bool Ok, string? Message = null);

public sealed record NeteaseLoginResult(bool Ok, string? Message, OnlineAccount? Account);

/// <summary>
/// 歌单导入用的**一次请求快照**：名称/封面/总曲目数 + 已解析曲目。
///
/// 为什么要单独一个类型：导入器需要歌单名（用来建本地歌单、处理重名）和"歌单自称有多少首"
/// （超长歌单接口只给前 1000 首时计算 skipped），而 <see cref="INeteaseService.GetPlaylistTracksAsync"/>
/// 只回曲目。把元信息与曲目作为一个快照返回，导入器只依赖一次远程调用，也便于单测注入假源。
/// </summary>
public sealed record NeteasePlaylistSnapshot(
    string Id,
    string Name,
    string? CoverUrl,
    int TrackCount,
    IReadOnlyList<OnlineTrack> Tracks);

/// <summary>
/// 网易云在线音乐入口。HTTP/加密/JSON 全在 Data；ViewModel 只拿领域模型。
/// 方法失败时返回空列表/空结果并把错误写进 <see cref="LastError"/>，不把网络异常抛到 UI。
/// </summary>
public interface INeteaseService
{
    string? LastError { get; }
    OnlineQuality Quality { get; }
    bool IsLoggedIn { get; }

    Task<OnlineAccount?> RestoreSessionAsync(CancellationToken ct = default);
    Task<NeteaseLoginResult> LoginWithCookieAsync(string cookie, CancellationToken ct = default);
    Task<NeteaseLoginResult> LoginWithPasswordAsync(
        string account,
        string password,
        string countryCode = "86",
        CancellationToken ct = default);
    Task<NeteaseActionResult> SendSmsCodeAsync(
        string phone,
        string countryCode = "86",
        CancellationToken ct = default);
    Task<NeteaseLoginResult> LoginWithSmsAsync(
        string phone,
        string captcha,
        string countryCode = "86",
        CancellationToken ct = default);
    Task LogoutAsync(CancellationToken ct = default);
    Task<NeteaseActionResult> RefreshSessionAsync(CancellationToken ct = default);

    Task<IReadOnlyList<OnlineTrack>?> SearchSongsAsync(
        string keyword,
        int page = 1,
        int pageSize = 20,
        CancellationToken ct = default);
    Task<IReadOnlyList<OnlinePlaylist>> SearchPlaylistsAsync(
        string keyword,
        int limit = 20,
        CancellationToken ct = default);
    Task<IReadOnlyList<OnlinePlaylist>> GetRecommendedPlaylistsAsync(CancellationToken ct = default);
    Task<IReadOnlyList<OnlinePlaylist>> GetUserPlaylistsAsync(CancellationToken ct = default);
    Task<IReadOnlyList<OnlineTrack>> GetPlaylistTracksAsync(string playlistId, CancellationToken ct = default);

    /// <summary>
    /// 歌单元信息 + 曲目快照（导入本地库用）。默认实现退化为「只取曲目、名称回落」，
    /// 这样既有的测试替身/实现不需要跟着改；<c>NeteaseService</c> 会覆盖它带上真实名称与封面。
    /// </summary>
    async Task<NeteasePlaylistSnapshot?> GetPlaylistSnapshotAsync(
        string playlistId,
        CancellationToken ct = default)
    {
        IReadOnlyList<OnlineTrack> tracks = await GetPlaylistTracksAsync(playlistId, ct).ConfigureAwait(false);
        if (tracks.Count == 0) return null;
        return new NeteasePlaylistSnapshot(playlistId, "", null, tracks.Count, tracks);
    }
    Task<IReadOnlyList<OnlineTrack>> GetLikedSongsAsync(CancellationToken ct = default);
    Task<IReadOnlyList<OnlineTrack>> GetPrivateFmAsync(int count = 20, CancellationToken ct = default);
    Task<IReadOnlyList<OnlineTrack>> GetPrivateFmAsync(string mode, string? subMode, int count = 20, CancellationToken ct = default);

    Task<string> ResolveStreamAsync(string trackId, CancellationToken ct = default);
    Task<string?> GetLyricsFileAsync(string trackId, CancellationToken ct = default);
    OnlineQuality CycleQuality();
    Task<NeteaseActionResult> LikeSongAsync(string trackId, bool like, CancellationToken ct = default);
    Task<NeteaseActionResult> FmLikeAsync(string trackId, bool like, CancellationToken ct = default);
    Task<NeteaseActionResult> FmTrashAsync(string trackId, CancellationToken ct = default);
    Task<NeteaseActionResult> ScrobbleAsync(string trackId, int durationSeconds, CancellationToken ct = default);
}

/// <summary>网易云歌单导入的终态（Android <c>NeteasePlaylistImporter.Reason</c> 的桌面收敛版）。</summary>
public enum NeteasePlaylistImportOutcome
{
    Success,
    InvalidLink,
    FetchFailed,
    EmptyPlaylist,
    Failed,
}

/// <summary>
/// 一次歌单导入的结果摘要。字段口径与 Android <c>NeteasePlaylistImporter.Result</c> 一致：
/// <see cref="Imported"/> 是实际进歌单的去重曲目数；<see cref="LocalMatched"/> 与 <see cref="Online"/>
/// 是逐条处理次数（同一首重复出现会计多次）。
/// </summary>
public sealed record NeteasePlaylistImportSummary(
    NeteasePlaylistImportOutcome Outcome,
    int PlaylistId = 0,
    string PlaylistName = "",
    int Imported = 0,
    int LocalMatched = 0,
    int Online = 0,
    int OnlineAdded = 0,
    int Skipped = 0,
    string? Error = null)
{
    public bool IsSuccess => Outcome == NeteasePlaylistImportOutcome.Success;
}

/// <summary>
/// 把网易云歌单导入本地歌单（Android <c>data/netease/NeteasePlaylistImporter.kt</c>）：
/// 本地已有曲目直接引用、缺失曲目入库为在线曲、同名歌单追加序号、整段事务写入。
/// </summary>
public interface INeteasePlaylistImporter
{
    /// <summary>
    /// 导入歌单。<paramref name="rawInput"/> 支持纯 ID / 网页链接 / 分享短链 / 分享文案；
    /// <paramref name="onProgress"/> 每 20 首与最后一首各回调一次（done, total）。
    /// 失败不抛（<see cref="NeteasePlaylistImportSummary.Outcome"/> 区分原因），只有取消抛 <see cref="OperationCanceledException"/>。
    /// </summary>
    Task<NeteasePlaylistImportSummary> ImportAsync(
        string rawInput,
        Action<int, int>? onProgress = null,
        CancellationToken ct = default);
}
