using System.Collections.Concurrent;
using System.Net.Http;
using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Models;
using CatClawMusic.Core.Net;

namespace CatClawMusic.Data.Remote;

/// <summary>
/// 按字节区间读取远程曲片段（HTTP Range 或本地/UNC 文件 seek），用于「取音频头/尾解标签」，
/// 避免为了读标签整首下载。失败收敛为 null（只有调用方取消才抛）。
/// </summary>
public interface IRemoteRangeReader
{
    /// <summary>
    /// 读取 <paramref name="song"/> 文件 [offset, offset+length) 字节；
    /// 服务端不支持 Range（回 200 整份）时会缓存整份后切片（同一个 URL 只请求一次）。
    /// 失败/越界返回 null；<paramref name="ct"/> 取消抛 <see cref="OperationCanceledException"/>。
    /// </summary>
    Task<byte[]?> ReadRangeAsync(Song song, long offset, int length, CancellationToken ct = default);

    /// <summary>
    /// 清空「服务端不支持 Range → 整份响应」的内存缓存（回填结束调用，避免大文件累积）。
    /// 默认实现表示无缓存，返回 0。
    /// </summary>
    int ClearWholeResponseCache() => 0;
}

/// <summary>
/// <see cref="IRemoteRangeReader"/> 默认实现：
///   - http/https（WebDAV / CatClaw Server 的 stream URL）：<c>Range: bytes=start-end</c>；
///     206 直接收窗口；200 表示服务端忽略 Range → 收整份并按 URL 缓存，之后所有窗口都从内存切片，
///     保证只请求一次；416/其它错误/网络失败返回 null；
///   - 本地路径 / UNC（SMB 的 StreamUrl 就是 <c>\\host\share\...</c>）：<see cref="FileStream"/> seek + read；
///   - 20s 单请求预算；URL userinfo 转 Basic 头（复用 <see cref="UrlCredentials.Split"/>）。
/// </summary>
public sealed class RemoteRangeReader : IRemoteRangeReader
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(20);

    /// <summary>200 整份响应的内存上限：超过就当 Range 不可用，避免一个 4GB 文件把内存打爆。</summary>
    public const int MaxWholeResponseBytes = 64 * 1024 * 1024;

    private static readonly HttpClient SharedClient = new()
    {
        // 每请求单独 CTS 控预算，避免和调用方取消混淆。
        Timeout = Timeout.InfiniteTimeSpan,
    };

    private readonly HttpClient _http;
    private readonly TimeSpan _timeout;

    /// <summary>服务端不支持 Range 时缓存的整份响应（key = 去凭据 URL）；同一个文件只请求一次。</summary>
    private readonly ConcurrentDictionary<string, byte[]> _wholeResponses = new(StringComparer.Ordinal);

    public RemoteRangeReader(HttpClient? httpClient = null, TimeSpan? timeout = null)
    {
        _http = httpClient ?? SharedClient;
        _timeout = timeout ?? DefaultTimeout;
    }

    public async Task<byte[]?> ReadRangeAsync(
        Song song,
        long offset,
        int length,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(song);
        if (offset < 0 || length <= 0) return null;
        string filePath = song.FilePath ?? "";
        if (filePath.Length == 0) return null;

        if (filePath.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            filePath.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            return await ReadHttpRangeAsync(filePath, offset, length, ct).ConfigureAwait(false);

        return await ReadLocalRangeAsync(filePath, offset, length, ct).ConfigureAwait(false);
    }

    /// <summary>清空 200 整份响应缓存，返回释放的条数（回填结束时由 RemoteSourceService 调用）。</summary>
    public int ClearWholeResponseCache()
    {
        int count = _wholeResponses.Count;
        _wholeResponses.Clear();
        return count;
    }

    // ─────────────────────────────── HTTP ───────────────────────────────

    private async Task<byte[]?> ReadHttpRangeAsync(
        string rawUrl,
        long offset,
        int length,
        CancellationToken ct)
    {
        (string url, string? authorization) = UrlCredentials.Split(rawUrl);
        if (_wholeResponses.TryGetValue(url, out byte[]? cached))
            return Slice(cached, offset, length);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(_timeout);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.TryAddWithoutValidation(
                "Range",
                $"bytes={offset.ToString(System.Globalization.CultureInfo.InvariantCulture)}-" +
                $"{(offset + length - 1).ToString(System.Globalization.CultureInfo.InvariantCulture)}");
            if (authorization is not null)
                request.Headers.TryAddWithoutValidation("Authorization", authorization);

            using HttpResponseMessage response = await _http
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
                .ConfigureAwait(false);

            if (response.StatusCode == System.Net.HttpStatusCode.PartialContent)
            {
                byte[]? window = await ReadLimitedAsync(response, length, timeout.Token).ConfigureAwait(false);
                return window is { Length: > 0 } ? window : null;
            }

            if (response.StatusCode == System.Net.HttpStatusCode.OK)
            {
                // 服务端不支持 Range：整份收下 + 缓存，之后不再请求（放不进内存上限就算失败）。
                byte[]? whole = await ReadLimitedAsync(response, MaxWholeResponseBytes, timeout.Token)
                    .ConfigureAwait(false);
                if (whole is null || whole.Length == 0) return null;
                _wholeResponses[url] = whole;
                return Slice(whole, offset, length);
            }

            // 416（越界）以及其它错误：收敛为 null，由回填链路回落整首缓存。
            return null;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>读取响应体，但最多 <paramref name="maxBytes"/> 字节；超限返回 null（不缓存半截）。</summary>
    private static async Task<byte[]?> ReadLimitedAsync(
        HttpResponseMessage response,
        int maxBytes,
        CancellationToken ct)
    {
        if (response.Content.Headers.ContentLength is long known && known > maxBytes) return null;
        await using Stream stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        byte[] chunk = new byte[16 * 1024];
        int total = 0;
        while (true)
        {
            int read = await stream.ReadAsync(chunk, ct).ConfigureAwait(false);
            if (read <= 0) break;
            total += read;
            if (total > maxBytes) return null;
            buffer.Write(chunk, 0, read);
        }
        return buffer.ToArray();
    }

    private static byte[]? Slice(byte[] source, long offset, int length)
    {
        if (offset >= source.Length) return null;
        int start = (int)Math.Min(offset, source.Length);
        int count = (int)Math.Min(length, source.Length - start);
        if (count <= 0) return null;
        var result = new byte[count];
        Buffer.BlockCopy(source, start, result, 0, count);
        return result;
    }

    // ─────────────────────────── 本地 / UNC ───────────────────────────

    private static async Task<byte[]?> ReadLocalRangeAsync(
        string filePath,
        long offset,
        int length,
        CancellationToken ct)
    {
        try
        {
            if (!File.Exists(filePath)) return null;
            await using var stream = new FileStream(
                filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, useAsync: true);
            if (offset >= stream.Length) return null;
            long remaining = stream.Length - offset;
            int count = (int)Math.Min(length, remaining);
            if (count <= 0) return null;
            stream.Seek(offset, SeekOrigin.Begin);
            byte[] buffer = new byte[count];
            int readTotal = 0;
            while (readTotal < count)
            {
                int read = await stream.ReadAsync(buffer.AsMemory(readTotal, count - readTotal), ct)
                    .ConfigureAwait(false);
                if (read <= 0) break;
                readTotal += read;
            }
            if (readTotal <= 0) return null;
            return readTotal == count ? buffer : buffer[..readTotal];
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return null;
        }
    }
}
