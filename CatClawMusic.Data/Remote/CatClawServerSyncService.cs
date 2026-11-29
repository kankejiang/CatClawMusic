using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Settings;
using CatClawMusic.Data.Db;

namespace CatClawMusic.Data.Remote;

/// <summary>
/// CatClaw Server 同步门面：从应用设置（ISettingsStore）读地址/Key/分页参数，
/// 每次操作都重新读设置（改完设置无需重启），内部构造 <see cref="CatClawServerClient"/> +
/// <see cref="CatClawServerImporter"/>。
///
/// 未配置（空/非 http(s)）时所有方法返回空/失败且**不发任何 HTTP 请求**；
/// HTTP/坏 JSON/导入异常都收敛到 <see cref="LastError"/>，不向 UI 抛（仅调用方取消会抛）。
/// </summary>
public sealed class CatClawServerSyncService : ICatClawServerSyncService
{
    public const int MinPageSize = 1;
    public const int MaxPageSize = 1000;
    public const int MinMaxSongs = 1;
    public const int MaxMaxSongs = 1_000_000;

    public const string NotConfiguredMessage = "尚未配置 CatClaw Server 地址";

    private readonly ISettingsStore _settings;
    private readonly CatClawDatabase _db;
    private readonly HttpClient? _httpClient;

    /// <summary>
    /// <paramref name="httpClient"/> 仅供测试注入 stub；生产传 null 走客户端共享的 HttpClient
    /// （单例注册时避免把测试/自定义 HttpClient 泄漏给其它调用方）。
    /// </summary>
    public CatClawServerSyncService(ISettingsStore settings, CatClawDatabase db, HttpClient? httpClient = null)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _httpClient = httpClient;
    }

    /// <summary>
    /// 每次读取都会重新读设置（配置修改后立即生效，不需要重启）。
    /// 注意：这是同步属性，本地 JSON 读一次（JsonSettingsStore 内部 ConfigureAwait(false)，不会死锁）。
    /// </summary>
    public bool IsConfigured => TryLoadConfigSync() is { } config && IsValidUrl(config.BaseUrl);

    public string? LastError { get; private set; }

    public CatClawServerStatus? LastStatus { get; private set; }

    public async Task<bool> TestConnectionAsync(CancellationToken ct = default)
        => await GetStatusAsync(ct).ConfigureAwait(false) is not null;

    public async Task<CatClawServerStatus?> GetStatusAsync(CancellationToken ct = default)
    {
        LastError = null;
        LastStatus = null;
        CatClawServerConfig config;
        try
        {
            config = await LoadConfigAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception error)
        {
            LastError = "读取设置失败：" + error.Message;
            return null;
        }

        if (!IsValidUrl(config.BaseUrl))
        {
            LastError = NotConfiguredMessage;
            return null;
        }

        var client = new CatClawServerClient(config, _httpClient);
        CatClawServerStatus? status = await client.GetStatusAsync(ct).ConfigureAwait(false);
        LastStatus = status;
        LastError = status is null ? client.LastError ?? "读取服务器状态失败" : null;
        return status;
    }

    public async Task<RemoteImportResult> SyncAsync(
        IProgress<RemoteImportProgress>? progress = null,
        CancellationToken ct = default)
    {
        LastError = null;
        CatClawServerConfig config;
        try
        {
            config = await LoadConfigAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception error)
        {
            LastError = "读取设置失败：" + error.Message;
            return new RemoteImportResult(0, 0, 0, 0);
        }

        if (!IsValidUrl(config.BaseUrl))
        {
            LastError = NotConfiguredMessage;
            return new RemoteImportResult(0, 0, 0, 0);
        }

        try
        {
            var client = new CatClawServerClient(config, _httpClient);
            var importer = new CatClawServerImporter(_db);
            var options = new CatClawServerImportOptions(
                PageSize: Math.Clamp(config.PageSize, MinPageSize, MaxPageSize),
                MaxSongs: Math.Clamp(config.MaxSongs, MinMaxSongs, MaxMaxSongs));
            RemoteImportResult result = await importer
                .ImportAsync(client, options, progress, ct)
                .ConfigureAwait(false);
            // 拉取失败（坏 JSON / 非 2xx）会以空清单收敛，这里把客户端错误透出给设置卡。
            LastError = client.LastError;
            return result;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception error)
        {
            LastError = $"同步失败：{error.GetType().Name}: {error.Message}";
            return new RemoteImportResult(0, 0, 0, 0);
        }
    }

    // ───────────────────────────── 配置读取 ─────────────────────────────

    private async Task<CatClawServerConfig> LoadConfigAsync(CancellationToken ct)
    {
        AppSettings app = await _settings.LoadAsync(ct).ConfigureAwait(false);
        return BuildConfig(app);
    }

    /// <summary>
    /// 同步属性 IsConfigured 专用：设置存储是本地 JSON 文件，这里同步读一次
    /// （JsonSettingsStore 内部 ConfigureAwait(false)，阻塞不会死锁）。不缓存，配置改完立即生效。
    /// </summary>
    private CatClawServerConfig? TryLoadConfigSync()
    {
        try
        {
            AppSettings app = _settings.LoadAsync().GetAwaiter().GetResult();
            return BuildConfig(app);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static CatClawServerConfig BuildConfig(AppSettings app) => new(
        BaseUrl: (app.CatClawServerUrl ?? "").Trim(),
        ApiKey: string.IsNullOrWhiteSpace(app.CatClawServerApiKey) ? null : app.CatClawServerApiKey.Trim(),
        PageSize: Math.Clamp(app.CatClawServerPageSize, MinPageSize, MaxPageSize),
        MaxSongs: Math.Clamp(app.CatClawServerMaxSongs, MinMaxSongs, MaxMaxSongs));

    private static bool IsValidUrl(string? url) =>
        Uri.TryCreate((url ?? "").Trim(), UriKind.Absolute, out Uri? uri) &&
        (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
}
