namespace CatClawMusic.Core.Abstractions;

/// <summary>
/// CatClaw Server 同步门面：从应用设置读服务器地址/Key/分页参数，内部构造
/// <see cref="ICatClawServerClient"/> 与 <see cref="ICatClawServerImporter"/>。
/// 未配置时所有方法直接返回空/失败且**不发任何请求**；配置变更（重新读 ISettingsStore）即时生效。
/// </summary>
public interface ICatClawServerSyncService
{
    /// <summary>是否已配置有效的服务器地址（http/https 绝对地址）。</summary>
    bool IsConfigured { get; }

    /// <summary>最近一次操作的失败原因（未配置/HTTP/坏 JSON/导入异常）；成功调用会清空。</summary>
    string? LastError { get; }

    /// <summary>最近一次成功读取的服务器状态（供设置卡直接展示，无需重复请求）。</summary>
    CatClawServerStatus? LastStatus { get; }

    /// <summary>测试连接：成功即读取到 status；失败返回 false 并写 <see cref="LastError"/>。</summary>
    Task<bool> TestConnectionAsync(CancellationToken ct = default);

    /// <summary>读取服务器状态（同时更新 <see cref="LastStatus"/>）；失败返回 null。</summary>
    Task<CatClawServerStatus?> GetStatusAsync(CancellationToken ct = default);

    /// <summary>
    /// 全量/增量导入服务器歌曲到本地曲库（RemoteId="catclaw:&lt;id&gt;" 去重，已存在行更新）。
    /// 未配置返回全 0 结果且不发请求；导入异常收敛到 <see cref="LastError"/>，不向 UI 抛。
    /// </summary>
    Task<RemoteImportResult> SyncAsync(
        IProgress<RemoteImportProgress>? progress = null,
        CancellationToken ct = default);
}
