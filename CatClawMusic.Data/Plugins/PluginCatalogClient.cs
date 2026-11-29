using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Plugins;

namespace CatClawMusic.Data.Plugins;

/// <summary>
/// 在线插件目录/市场客户端：只做「取 JSON」「下载包并校验」两件事，
/// 解析与版本比对在 Core 的 <see cref="PluginCatalogParser"/> / <see cref="PluginUpdateChecker"/> /
/// <see cref="PluginMarketRules"/> 里（纯函数可单测）。
///
/// **默认关闭**（<see cref="Enabled"/> = false）：未启用时所有方法立即返回失败且不发任何请求，
/// 由设置页显式打开。下载后若清单给了 sha256 就必须匹配 —— 不匹配直接拒绝，
/// 因为这意味着包在传输中被改过（或上游挂错文件）；没给摘要则按「未校验」如实返回。
/// </summary>
public sealed class PluginCatalogClient : IPluginCatalogClient
{
    /// <summary>拉取/下载的总预算。GitHub 资产从国内网络直连经常很慢，与 Android 侧一致放宽到 45s。</summary>
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(45);

    /// <summary>下载包大小上限（与安装器解压上限同量级，防止误点一个超大文件）。</summary>
    public const long MaxPackageBytes = 64L * 1024 * 1024;

    public const string UserAgent = "CatClawMusic/1.0";

    private readonly HttpClient _http;
    private readonly TimeSpan _timeout;
    private readonly int _hostApiVersion;

    /// <summary>DI 用：未启用状态 + 自建 HttpClient。</summary>
    public PluginCatalogClient()
        : this(new HttpClient { Timeout = Timeout.InfiniteTimeSpan }, enabled: false, DefaultTimeout,
            PluginProtocol.Version)
    {
    }

    /// <summary>测试用：注入假 <see cref="HttpMessageHandler"/> 的 HttpClient，可控 timeout/兼容版本。</summary>
    public PluginCatalogClient(
        HttpClient httpClient,
        bool enabled = false,
        TimeSpan? timeout = null,
        int hostApiVersion = PluginProtocol.Version)
    {
        _http = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        Enabled = enabled;
        _timeout = timeout ?? DefaultTimeout;
        _hostApiVersion = hostApiVersion;
    }

    public bool Enabled { get; set; }

    public async Task<CatalogResult> FetchCatalogAsync(string url, CancellationToken ct = default)
    {
        if (!Enabled) return CatalogResult.Failed("插件市场未启用");
        if (!IsHttpUrl(url, out string reason)) return CatalogResult.Failed(reason);

        try
        {
            string body = await GetStringAsync(url, ct).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(body)) return CatalogResult.Failed("订阅源返回空内容");
            string baseUrl = url.LastIndexOf('/') is int index && index > "https://".Length
                ? url[..index]
                : "";
            return PluginCatalogParser.Parse(body, _hostApiVersion, baseUrl);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return CatalogResult.Failed($"拉取订阅源超时（{_timeout.TotalSeconds:0}s）");
        }
        catch (Exception error)
        {
            return CatalogResult.Failed("无法连接订阅源：" + error.Message);
        }
    }

    public async Task<MarketIndex?> FetchMarketIndexAsync(CancellationToken ct = default)
    {
        if (!Enabled) return null;
        foreach (string url in PluginMarketRules.IndexUrls())
        {
            try
            {
                string body = await GetStringAsync(url, ct).ConfigureAwait(false);
                MarketIndex? index = PluginMarketRules.ParseIndex(body);
                if (index is not null) return index;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                // 候选源逐个降级：一个 URL 挂了继续下一个（与 Android 同一策略）
            }
        }
        return null;
    }

    public async Task<PluginDownloadOutcome> DownloadAsync(
        CatalogPlugin plugin,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(plugin);
        if (!Enabled) return PluginDownloadOutcome.Failed("插件市场未启用");
        if (!IsHttpUrl(plugin.DownloadUrl, out string reason))
            return PluginDownloadOutcome.Failed(reason);

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(_timeout);
            using HttpRequestMessage request = new(HttpMethod.Get, plugin.DownloadUrl);
            request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
            using HttpResponseMessage response = await _http
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return PluginDownloadOutcome.Failed($"下载失败：HTTP {(int)response.StatusCode}");

            long? contentLength = response.Content.Headers.ContentLength;
            if (contentLength is > MaxPackageBytes)
                return PluginDownloadOutcome.Failed("插件包过大，已拒绝下载");

            byte[] bytes = await response.Content.ReadAsByteArrayAsync(timeout.Token).ConfigureAwait(false);
            if (bytes.Length == 0) return PluginDownloadOutcome.Failed("下载内容为空");
            if (bytes.Length > MaxPackageBytes) return PluginDownloadOutcome.Failed("插件包过大，已拒绝下载");

            if (!PluginUpdateChecker.VerifySha256(bytes, plugin.Sha256))
                return PluginDownloadOutcome.ChecksumMismatch();
            return PluginDownloadOutcome.Ok(bytes, plugin.HasChecksum);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return PluginDownloadOutcome.Failed($"下载超时（{_timeout.TotalSeconds:0}s）");
        }
        catch (Exception error)
        {
            return PluginDownloadOutcome.Failed("下载失败：" + error.Message);
        }
    }

    private async Task<string> GetStringAsync(string url, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(_timeout);
        using HttpRequestMessage request = new(HttpMethod.Get, url);
        request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
        using HttpResponseMessage response = await _http
            .SendAsync(request, HttpCompletionOption.ResponseContentRead, timeout.Token)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
    }

    private static bool IsHttpUrl(string? url, out string reason)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            reason = "清单地址不是合法的 http(s) URL";
            return false;
        }
        reason = "";
        return true;
    }
}
