using System.Net.Http;

namespace CatClawMusic.Data.Batch;

/// <summary>封面图片下载：批量匹配只依赖这个接口，测试可注入假下载器。</summary>
public interface ICoverDownloader
{
    /// <summary>下载成功返回图片字节；失败（网络/非 2xx/超限/非图片都不在这里判）返回 null。</summary>
    Task<byte[]?> DownloadAsync(string url, CancellationToken ct = default);
}

/// <summary>
/// HttpClient 封面下载：15s 预算、2MB 上限、只认 http/https。
/// 与 Android <c>CoverSearchService.download</c> 同定位——只管把字节拿回来，
/// 「是不是图片」由 <see cref="CatClawMusic.Core.Batch.CoverCandidateRules.ImageMime"/> 判。
/// </summary>
public sealed class HttpCoverDownloader : ICoverDownloader
{
    public const int MaxBytes = 2 * 1024 * 1024;

    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(15);

    private const string UserAgent = "CatClawMusic/1.0";

    private static readonly HttpClient SharedClient = new()
    {
        // 每请求单独用 CTS 控预算：HttpClient.Timeout 会把「读流超时」变成不可区分的取消。
        Timeout = Timeout.InfiniteTimeSpan,
    };

    private readonly HttpClient _http;
    private readonly TimeSpan _timeout;

    /// <summary>生产用默认构造（共享 HttpClient）；测试可注入假 handler 的 HttpClient。</summary>
    public HttpCoverDownloader(HttpClient? httpClient = null, TimeSpan? timeout = null)
    {
        _http = httpClient ?? SharedClient;
        _timeout = timeout ?? DefaultTimeout;
    }

    public async Task<byte[]?> DownloadAsync(string url, CancellationToken ct = default)
    {
        if (!IsHttpUrl(url)) return null;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(_timeout);
            using var request = new HttpRequestMessage(HttpMethod.Get, url.Trim());
            request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
            using HttpResponseMessage response = await _http
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return null;
            if (response.Content.Headers.ContentLength is > MaxBytes) return null;

            await using Stream stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            using var buffer = new MemoryStream();
            byte[] chunk = new byte[16 * 1024];
            int total = 0;
            while (true)
            {
                int read = await stream.ReadAsync(chunk, timeout.Token).ConfigureAwait(false);
                if (read <= 0) break;
                total += read;
                if (total > MaxBytes) return null;
                buffer.Write(chunk, 0, read);
            }
            byte[] bytes = buffer.ToArray();
            return bytes.Length == 0 ? null : bytes;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return null; // 批量场景统一收敛成「下载失败」，由执行器给出文案
        }
    }

    private static bool IsHttpUrl(string? url) =>
        Uri.TryCreate(url?.Trim(), UriKind.Absolute, out Uri? uri) &&
        (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
}
