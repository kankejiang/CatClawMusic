namespace CatClawMusic.Core.Net;

/// <summary>
/// 远程 HTTP 的**纯规则与常量**（逐条取自 Android <c>core/net/RemoteHttp.kt</c> 中可复用的部分）。
///
/// 与 Android 的关键差异：Android 的 <c>RemoteHttp</c> 会建一个「信任所有证书」的 OkHttp client，
/// 供用户私有 NAS（自签证书）使用。**Windows 端刻意不搬 trust-all**：
/// 一是 Core 不碰 HTTP 栈，二是桌面端已有按连接配置各自建证的实现（Data/Remote、Data/Smb），
/// 把「关掉公网 TLS 校验」的开关放进 Core 只会被误用。这里只提供超时/重定向/UA/请求头上限。
/// </summary>
public static class RemoteHttp
{
    /// <summary>连接超时（对齐 Android RemoteHttp.builder 的 10s）。</summary>
    public const int ConnectTimeoutSeconds = 10;

    /// <summary>读超时（对齐 Android RemoteHttp.client 的 30s；补封面/歌词是一串小请求）。</summary>
    public const int ReadTimeoutSeconds = 30;

    /// <summary>搜索页抓取的整次调用预算（Android OkHttpWebGateway.callTimeout 15s）。</summary>
    public const int SearchCallTimeoutSeconds = 15;

    /// <summary>最多跟随的重定向次数（Android 交给 OkHttp 默认 20，这里收紧到 5 便于可测）。</summary>
    public const int MaxRedirects = 5;

    /// <summary>单页最多读这么多字节（Android OkHttpWebGateway.MAX_PAGE_BYTES = 400 KB）。</summary>
    public const int MaxHtmlBytes = 400 * 1024;

    /// <summary>浏览器 UA：三个搜索引擎都要求「看起来像浏览器」，否则返回验证码页。</summary>
    public const string BrowserUserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36";

    /// <summary>本应用 UA（LRCLIB 等要求可识别 UA 的接口用）。</summary>
    public const string ApiUserAgent = "CatClawMusic/1.0 (https://github.com/kankejiang/CatClawMusic)";

    /// <summary>抓 HTML 的头（UA / Accept / Accept-Language 是功能性的，不是装饰）。</summary>
    public static readonly IReadOnlyDictionary<string, string> HtmlHeaders =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["User-Agent"] = BrowserUserAgent,
            ["Accept"] = "text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8",
            ["Accept-Language"] = "zh-CN,zh;q=0.9,en;q=0.8",
        };

    /// <summary>发 JSON（含 Exa MCP）的头。</summary>
    public static readonly IReadOnlyDictionary<string, string> JsonPostHeaders =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["User-Agent"] = BrowserUserAgent,
            ["Accept"] = "application/json, text/event-stream",
            ["Content-Type"] = "application/json",
        };

    public static TimeSpan ConnectTimeout => TimeSpan.FromSeconds(ConnectTimeoutSeconds);

    public static TimeSpan ReadTimeout => TimeSpan.FromSeconds(ReadTimeoutSeconds);

    public static TimeSpan SearchCallTimeout => TimeSpan.FromSeconds(SearchCallTimeoutSeconds);

    /// <summary>301/302/303/307/308。</summary>
    public static bool IsRedirect(int statusCode) =>
        statusCode is 301 or 302 or 303 or 307 or 308;

    /// <summary>
    /// 解析重定向目标（绝对/协议相对/相对路径），解析失败原样返回 <paramref name="currentUrl"/>。
    /// 结果不带 fragment（HTTP 请求不会发送它）。
    /// </summary>
    public static string ResolveRedirect(string currentUrl, string? location)
    {
        if (string.IsNullOrWhiteSpace(location)) return currentUrl;
        string target = location.Trim();

        if (target.StartsWith("//", StringComparison.Ordinal))
        {
            string scheme = Uri.TryCreate(currentUrl, UriKind.Absolute, out Uri? current) ? current.Scheme : "https";
            return RemoveFragment(scheme + ":" + target);
        }

        if (Uri.TryCreate(currentUrl, UriKind.Absolute, out Uri? baseUri) &&
            Uri.TryCreate(baseUri, target, out Uri? resolved))
        {
            return RemoveFragment(resolved.AbsoluteUri);
        }

        return RemoveFragment(target);
    }

    private static string RemoveFragment(string url)
    {
        int hash = url.IndexOf('#');
        return hash < 0 ? url : url[..hash];
    }
}
