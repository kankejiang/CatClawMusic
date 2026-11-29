using System.Net.Http;
using System.Text;
using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.AI;

namespace CatClawMusic.Data.AI;

/// <summary>
/// 抓网页正文的 HTTP 实现（对应 Android <c>OkHttpPageFetcher</c> + <c>HtmlText</c> 那一侧）。
///
/// 口径：
/// - 只允许 http/https；非 2xx、非 HTML 类型、超大、网络异常/超时全部收敛成
///   <see cref="WebPageContent.Error"/>（**不抛**，只有调用方取消会抛）；
/// - UA <c>CatClawMusic/1.0</c>、单次 15s、最多读 2 MB、跟随重定向（HttpClient 默认）；
/// - 正文抽取交给 Core 的 <see cref="PageExtraction"/>（纯函数，可单测）。
///
/// 与 Android 的差异：Android 的 <c>PageFetcher</c> 返回原始响应（状态码/Content-Type/body），
/// 把状态分支留给工具层（还会对 Cloudflare 挑战重试一次诚实 UA）；这里把「可用正文」收敛成
/// 一个结果对象，因为 Windows 工具只需要最终文本，不再区分这些浏览器专属分支。
/// </summary>
public sealed class WebPageFetcher : IWebPageFetcher, IDisposable
{
    /// <summary>UA（与 Android 工具里的诚实 UA 同风格；抓取普通网页不需要伪装成浏览器）。</summary>
    public const string UserAgent = "CatClawMusic/1.0";

    /// <summary>单页最多读 2 MB（畸形页面能返回几十 MB）。</summary>
    public const int MaxBytes = 2 * 1024 * 1024;

    /// <summary>优先要 HTML；*/* 兜底。</summary>
    public const string AcceptHeader =
        "text/html,application/xhtml+xml,text/plain;q=0.9,*/*;q=0.5";

    /// <summary>与任务口径一致的超时（15s）。</summary>
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(15);

    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly TimeSpan _timeout;

    /// <param name="http">可注入的 HttpClient（测试 stub）；为空时自建并随 Dispose 释放。</param>
    /// <param name="timeout">请求超时；默认 15s（测试可注入更短值触发超时分支）。</param>
    public WebPageFetcher(HttpClient? http = null, TimeSpan? timeout = null)
    {
        _ownsHttp = http is null;
        _http = http ?? new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        _timeout = timeout is { TotalMilliseconds: > 0 } ? timeout.Value : DefaultTimeout;
    }

    /// <summary>最近一次失败的原文（成功时为 null），便于界面/日志提示。</summary>
    public string? LastError { get; private set; }

    /// <inheritdoc />
    public async Task<WebPageContent> FetchAsync(string url, CancellationToken ct = default)
    {
        LastError = null;
        ct.ThrowIfCancellationRequested(); // 自定义 HTTP 栈可能不检查 token，先按约定上抛

        string raw = (url ?? "").Trim();
        if (raw.Length == 0) return Fail("", "请提供要抓取的 URL");
        if (!raw.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !raw.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return Fail(raw, "URL 必须以 http:// 或 https:// 开头");
        }

        if (!Uri.TryCreate(raw, UriKind.Absolute, out Uri? uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return Fail(raw, "URL 格式不正确");
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(_timeout);

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
            request.Headers.TryAddWithoutValidation("Accept", AcceptHeader);

            using HttpResponseMessage response = await _http
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token)
                .ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                return Fail(raw, $"抓取失败: HTTP {(int)response.StatusCode}");
            }

            string contentType = response.Content.Headers.ContentType?.ToString() ?? "";
            if (!IsHtmlContentType(contentType))
            {
                return Fail(raw, $"抓取失败: 不支持的 Content-Type（{contentType}）", contentType);
            }

            long? contentLength = response.Content.Headers.ContentLength;
            if (contentLength is > MaxBytes)
            {
                return Fail(
                    raw,
                    $"抓取失败: 网页过大（{contentLength.Value / 1024.0 / 1024.0:0.0} MB，上限 2 MB）",
                    contentType);
            }

            (string html, bool capped) =
                await ReadLimitedAsync(response, timeoutCts.Token).ConfigureAwait(false);

            ExtractedPage page = PageExtraction.Extract(html);
            if (!page.IsSuccess)
            {
                return Fail(raw, "抓取失败: " + (page.Error ?? "未提取到正文"), contentType);
            }

            return WebPageContent.Ok(
                raw,
                page.Title,
                page.Text,
                contentType,
                truncated: page.Truncated || capped);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // 只有本客户端的超时预算会用完；调用方取消按 .NET 约定继续上抛。
            return Fail(raw, $"抓取失败: 超时（{_timeout.TotalSeconds:0}s）");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            return Fail(raw, "抓取失败: " + ex.Message);
        }
        catch (Exception ex)
        {
            return Fail(raw, "抓取失败: " + ex.Message);
        }
    }

    /// <summary>HTML 类 Content-Type（含 <c>application/xhtml+xml</c>）；缺类型也算不支持。</summary>
    public static bool IsHtmlContentType(string? contentType) =>
        !string.IsNullOrWhiteSpace(contentType) &&
        contentType.Contains("html", StringComparison.OrdinalIgnoreCase);

    private WebPageContent Fail(string url, string error, string contentType = "")
    {
        LastError = error;
        return WebPageContent.Fail(url, error, contentType);
    }

    /// <summary>只读前 <see cref="MaxBytes"/> 字节；<paramref name="capped"/> 表示内容被截断。</summary>
    private async Task<(string Html, bool Capped)> ReadLimitedAsync(
        HttpResponseMessage response,
        CancellationToken ct)
    {
        await using Stream stream = await response.Content
            .ReadAsStreamAsync(ct)
            .ConfigureAwait(false);

        var buffer = new byte[16 * 1024];
        using var output = new MemoryStream(64 * 1024);
        bool capped = false;

        while (true)
        {
            int room = MaxBytes - (int)output.Length;
            if (room <= 0)
            {
                capped = true;
                break;
            }

            int read = await stream
                .ReadAsync(buffer.AsMemory(0, Math.Min(buffer.Length, room)), ct)
                .ConfigureAwait(false);
            if (read <= 0) break;
            output.Write(buffer, 0, read);
        }

        // 已读满上限还要确认后面是否真有内容（有没有被截掉）
        if (!capped && output.Length >= MaxBytes)
        {
            int extra = await stream.ReadAsync(buffer.AsMemory(), ct).ConfigureAwait(false);
            capped = extra > 0;
        }

        return (Encoding.UTF8.GetString(output.ToArray()), capped);
    }

    public void Dispose()
    {
        if (_ownsHttp) _http.Dispose();
    }
}
