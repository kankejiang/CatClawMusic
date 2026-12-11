using System.Text.Json.Nodes;
using CatClawMusic.Core.Plugins;

namespace CatClawMusic.Core.Abstractions;

/// <summary>
/// 一个插件**进程**的句柄。真实实现是 <c>System.Diagnostics.Process</c> 的 stdin/stdout；
/// 测试里用内存假件 —— 分帧、重启、超时这些容易错的部分因此都能在没有插件可执行文件的机器上测完。
///
/// ⚠ 实现必须兜住两件事：
/// <list type="number">
/// <item>时限：无时限的阻塞读会让外层 deadline 形同虚设，插件不回话时调用线程永远挂住；</item>
/// <item>行边界：半行不许交上来（分帧是 <see cref="Plugins.FrameDecoder"/> 的事，进程这条线用
///   <c>ReadLine</c> 天然满足）。</item>
/// </list>
/// </summary>
public interface IPluginProcess : IAsyncDisposable
{
    /// <summary>写一行请求（实现内部负责补 LF 并 flush）。</summary>
    Task WriteLineAsync(string line, CancellationToken ct = default);

    /// <summary>在预算内返回一整行（不含 LF）；读不到（超时/对端退出）返回 null。</summary>
    Task<string?> ReadLineAsync(int budgetMs, CancellationToken ct = default);

    /// <summary>对端是否还活着。</summary>
    bool Alive { get; }

    /// <summary>诊断用：stderr 最近一行（进程退出时用来解释原因）。</summary>
    string? LastErrorLine { get; }

    /// <summary>终止对端进程（不等待优雅退出）。</summary>
    void Kill();
}

/// <summary>
/// 协议 v2 的**传输**抽象：v2 只规定报文（换行分隔 JSON），不规定管子。
/// 进程（stdio）与 TCP 套接字都实现这一个接口，之上的请求/响应逻辑只写一份。
/// </summary>
public interface IPluginTransport : IAsyncDisposable
{
    /// <summary>
    /// 发一行请求文本，收回一行响应文本。超时或对端死亡直接抛异常，
    /// 由 <see cref="IPluginChannel"/> 收敛成 failure 报文。
    /// </summary>
    Task<string> ExchangeAsync(string requestLine, CancellationToken ct = default);

    /// <summary>底层连接/进程当前是否可用（健康检查的廉价判据）。</summary>
    bool IsAlive { get; }
}

/// <summary>按清单创建传输的工厂；生产实现按入口判进程/套接字，测试注入假传输。</summary>
public interface IPluginTransportFactory
{
    IPluginTransport Create(PluginManifest manifest);
}

/// <summary>
/// 报文之上的请求/响应客户端：串行化、id 递增、超时与错误码收敛。
///
/// ⚠ 强制串行：单进程插件同时收两个请求就得自己排队 —— 那是把并发负担推给每个插件作者。
/// 宿主侧一把锁就让所有插件天然安全，代价只是同一插件内不并行（跨插件仍然并行）。
/// 超时**必须在这里掐**：对端不会自己回话，不掐就是 UI 永久等一个已经卡死的插件。
/// </summary>
public interface IPluginChannel : IAsyncDisposable
{
    /// <summary>发起一次方法调用，返回已解码的响应（网络/协议失败也返回错误响应，不抛）。</summary>
    Task<PluginRpcResponse> RequestAsync(
        string method,
        JsonObject? parameters = null,
        CancellationToken ct = default);
}

/// <summary>
/// 一个可用插件 = 一个音乐来源：初始化协商 → 搜索 → 取流 → 歌词（→ 歌单）。
/// 对应 Android <c>PluginMusicSource</c>。
///
/// 三条规矩：
/// <list type="number">
/// <item>失败收敛成空值/null，不抛异常（一个源坏了不该让整次搜索失败；只有调用方取消才抛）；</item>
/// <item>能力以清单为准，但清单不写就不限制（老插件不必为兼容补 capabilities）；</item>
/// <item>初始化必须协商协议版本，不匹配就当该插件不可用，而不是带着未知语义硬调。</item>
/// </list>
/// </summary>
public interface IPluginHost : IAsyncDisposable
{
    PluginManifest Manifest { get; }
    bool IsInitialized { get; }
    string? LastError { get; }

    /// <summary>清单声明了某项能力才支持；清单没写 capabilities 视为不限制。</summary>
    bool Supports(string capability);

    /// <summary>初始化并协商协议版本；false = 该插件不可用。</summary>
    Task<bool> InitializeAsync(CancellationToken ct = default);

    /// <summary>健康检查：重新协商一次（幂等），false = 该插件当前不可用。</summary>
    Task<bool> HealthAsync(CancellationToken ct = default);

    Task<IReadOnlyList<PluginRpcSong>> SearchAsync(
        string keyword,
        int page = PluginPayloads.FirstPage,
        int pageSize = PluginPayloads.DefaultSearchPageSize,
        CancellationToken ct = default);

    Task<string?> GetPlayUrlAsync(PluginRpcSong song, int quality = 0, CancellationToken ct = default);

    Task<PluginPayloads.LyricsStreams?> GetLyricsAsync(PluginRpcSong song, CancellationToken ct = default);

    Task<IReadOnlyList<PluginPayloads.PluginRpcPlaylist>> GetPlaylistsAsync(
        string? category = null,
        CancellationToken ct = default);

    Task<IReadOnlyList<PluginRpcSong>> GetPlaylistSongsAsync(
        string playlistId,
        int page = PluginPayloads.FirstPage,
        int pageSize = PluginPayloads.DefaultPlaylistPageSize,
        CancellationToken ct = default);
}

/// <summary>
/// 插件运行时：扫描已安装插件 → 按需启动（进程/套接字）→ 调用 → 健康检查 → 停止。
/// 扫描结果保留「为什么不可用」，UI 不静默吞坏插件。
/// </summary>
public interface IPluginRuntime : IAsyncDisposable
{
    IReadOnlyList<PluginDescriptor> Plugins { get; }
    string? LastError { get; }

    Task<IReadOnlyList<PluginDescriptor>> ScanAsync(CancellationToken ct = default);

    /// <summary>按插件 id 启动（已启动则直接返回）；不可用/启动失败返回 null 并写 <see cref="LastError"/>。</summary>
    Task<IPluginHost?> StartAsync(string pluginId, CancellationToken ct = default);

    IPluginHost? GetHost(string pluginId);

    Task<bool> HealthAsync(string pluginId, CancellationToken ct = default);

    Task StopAsync(string pluginId, CancellationToken ct = default);

    Task StopAllAsync(CancellationToken ct = default);
}

/// <summary>
/// 插件**歌词源适配器**：把插件搜索结果转成现有 <see cref="LyricsSearchCandidate"/>，
/// 供下一轮把插件源合并进 <see cref="ILyricsSearchService"/>（本轮不接线）。
///
/// 契约与 <see cref="ILyricsSearchService"/> 一致：失败返回空集合，只有调用方取消才抛。
/// </summary>
public interface IPluginSourceAdapter
{
    /// <summary>插件 id（候选里的 <see cref="LyricsSearchCandidate.SourceId"/>）。</summary>
    string SourceId { get; }

    /// <summary>插件显示名（候选里的 <see cref="LyricsSearchCandidate.SourceName"/>）。</summary>
    string SourceName { get; }

    /// <summary>该源当前是否启用（插件未启动/初始化失败时为 false，调用方据此跳过）。</summary>
    bool IsEnabled { get; }

    Task<IReadOnlyList<LyricsSearchCandidate>> SearchLyricsAsync(
        LyricsSearchTarget target,
        int limit = 20,
        CancellationToken ct = default);
}

/// <summary>插件安装结果类别。</summary>
public enum PluginInstallStatus
{
    /// <summary>安装成功。</summary>
    Success,

    /// <summary>包本身有问题（缺清单、清单坏、无入口）。</summary>
    Invalid,

    /// <summary>安全拒绝：路径穿越、条目过多、解压体积过大。</summary>
    Rejected,

    /// <summary>IO/环境失败。</summary>
    Failed,
}

/// <summary>插件安装结果。<see cref="Message"/> 直接进插件管理页，要写成用户/作者看得懂的一句。</summary>
public sealed record PluginInstallResult(
    PluginInstallStatus Status,
    string PluginId = "",
    string DisplayName = "",
    string Version = "",
    string Message = "")
{
    public bool IsSuccess => Status == PluginInstallStatus.Success;

    public static PluginInstallResult Ok(PluginManifest manifest) =>
        new(PluginInstallStatus.Success, manifest.Id, manifest.Name, manifest.Version);

    public static PluginInstallResult Invalid(string message) =>
        new(PluginInstallStatus.Invalid, Message: message);

    public static PluginInstallResult Rejected(string message) =>
        new(PluginInstallStatus.Rejected, Message: message);

    public static PluginInstallResult Failed(string message) =>
        new(PluginInstallStatus.Failed, Message: message);
}

/// <summary>
/// 插件安装器：ZIP 解压到 <c>&lt;数据目录&gt;/plugins/&lt;id&gt;/</c>，含路径穿越/zip bomb 防护。
/// </summary>
public interface IPluginInstaller
{
    /// <summary>插件安装根目录（每个插件一个子目录）。</summary>
    string PluginsRoot { get; }

    Task<PluginInstallResult> InstallAsync(Stream zipStream, CancellationToken ct = default);

    /// <summary>删除已安装插件目录；不存在返回 false。</summary>
    bool Uninstall(string pluginId);

    /// <summary>读取已安装插件的 plugin.json 原文；不存在/不可读返回 null。</summary>
    Task<string?> ReadManifestAsync(string pluginId, CancellationToken ct = default);

    /// <summary>校验并写回 plugin.json（校验规则见 <see cref="Plugins.PluginManifestEditorRules"/>）。</summary>
    Task<Plugins.PluginManifestSaveResult> SaveManifestAsync(
        string pluginId,
        string json,
        CancellationToken ct = default);
}

/// <summary>插件包下载结果。<see cref="Verified"/> 表示是否真的做过摘要校验（上游没给 sha256 时为 false）。</summary>
public sealed record PluginDownloadOutcome(
    bool IsSuccess,
    byte[]? Bytes = null,
    bool Verified = false,
    string Message = "")
{
    public static PluginDownloadOutcome Ok(byte[] bytes, bool verified) =>
        new(true, bytes, verified, "");

    public static PluginDownloadOutcome ChecksumMismatch() =>
        new(false, null, false, "下载包摘要不匹配，已拒绝安装");

    public static PluginDownloadOutcome Failed(string message) =>
        new(false, null, false, message);
}

/// <summary>
/// 插件目录/市场客户端。**默认关闭**（<see cref="Enabled"/> = false 时所有方法立即返回失败，
/// 不发起任何网络请求），由设置页显式打开；测试可用假 <c>HttpMessageHandler</c> 覆盖。
/// </summary>
public interface IPluginCatalogClient
{
    bool Enabled { get; set; }

    /// <summary>拉取并解析指定 catalog 清单 URL。</summary>
    Task<CatalogResult> FetchCatalogAsync(string url, CancellationToken ct = default);

    /// <summary>按市场候选源顺序拉取 <c>index.json</c>。</summary>
    Task<MarketIndex?> FetchMarketIndexAsync(CancellationToken ct = default);

    /// <summary>下载插件包并按 catalog 摘要校验。</summary>
    Task<PluginDownloadOutcome> DownloadAsync(CatalogPlugin plugin, CancellationToken ct = default);
}
