using System.Collections.Concurrent;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Remote;

namespace CatClawMusic.Data.Remote;

/// <summary>
/// 远程封面下载缓存。WebDAV 封面 URL 带 Basic Auth、Navidrome 封面 URL 带 token，
/// 都不能直接作为 XAML BitmapImage 的 UriSource；导入时先落成本地文件再写 CoverArtPath。
/// </summary>
public sealed class RemoteArtworkCache : IRemoteArtworkCache, IDisposable
{
    private readonly IAppPaths _paths;
    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _gates = new();

    public RemoteArtworkCache(IAppPaths paths, HttpClient? http = null)
    {
        _paths = paths;
        _ownsHttp = http is null;
        _http = http ?? new HttpClient();
    }

    public async Task<string?> GetLocalPathAsync(string cacheKey, string url, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        if (!url.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            return File.Exists(url) ? url : null;

        string dir = Path.Combine(_paths.CoversDirectory, "remote");
        Directory.CreateDirectory(dir);
        string identity = CacheIdentity(url);
        string name = Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes($"{cacheKey}|{identity}"))).ToLowerInvariant();

        string? existing = Directory.EnumerateFiles(dir, name + ".*", SearchOption.TopDirectoryOnly)
            .FirstOrDefault(path => !Path.GetFileName(path).Contains(".part.", StringComparison.Ordinal) &&
                                    new FileInfo(path).Length > 0);
        if (existing is not null) return existing;

        var gate = _gates.GetOrAdd(name, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            existing = Directory.EnumerateFiles(dir, name + ".*", SearchOption.TopDirectoryOnly)
                .FirstOrDefault(path => !Path.GetFileName(path).Contains(".part.", StringComparison.Ordinal) &&
                                        new FileInfo(path).Length > 0);
            if (existing is not null) return existing;

            string temp = Path.Combine(dir, name + ".part." + Guid.NewGuid().ToString("N"));
            try
            {
                string extension = await DownloadAsync(url, temp, ct).ConfigureAwait(false);
                string finalPath = Path.Combine(dir, name + extension);
                File.Move(temp, finalPath, overwrite: true);
                return finalPath;
            }
            finally
            {
                try { if (File.Exists(temp)) File.Delete(temp); } catch { /* 缓存清理失败不影响导入 */ }
            }
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<string> DownloadAsync(string rawUrl, string target, CancellationToken ct)
    {
        using var request = RemoteTrackCache.CreateRequest(rawUrl);
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct)
            .ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new IOException($"远程封面 HTTP {(int)response.StatusCode}");

        string extension = ExtensionFor(response.Content.Headers.ContentType?.MediaType, rawUrl);
        await using var source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await using var destination = new FileStream(
            target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);
        await source.CopyToAsync(destination, 81920, ct).ConfigureAwait(false);
        await destination.FlushAsync(ct).ConfigureAwait(false);
        if (destination.Length == 0)
            throw new IOException("远程封面为空");
        return extension;
    }

    /// <summary>
    /// Subsonic 的 salt/token 每次测试都会变；封面缓存键只保留协议、host、path 和 id，
    /// 避免重复导入时同一张封面被当成新文件。
    /// </summary>
    private static string CacheIdentity(string rawUrl)
    {
        if (!Uri.TryCreate(rawUrl, UriKind.Absolute, out var uri)) return rawUrl;
        string? id = null;
        foreach (string pair in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            if (pair.StartsWith("id=", StringComparison.OrdinalIgnoreCase))
            {
                id = pair;
                break;
            }
        }
        var builder = new UriBuilder(uri) { UserName = "", Password = "", Query = id ?? "" };
        return builder.Uri.GetComponents(UriComponents.HttpRequestUrl, UriFormat.UriEscaped);
    }

    private static string ExtensionFor(string? contentType, string url)
    {
        string fromType = contentType?.ToLowerInvariant() switch
        {
            "image/png" => ".png",
            "image/webp" => ".webp",
            "image/gif" => ".gif",
            "image/bmp" => ".bmp",
            "image/avif" => ".avif",
            _ => "",
        };
        if (fromType.Length > 0) return fromType;

        string fromUrl = RemoteSourceRules.ExtensionOf(url).ToLowerInvariant();
        return RemoteSourceRules.IsImageSidecar("x" + fromUrl) ? fromUrl : ".jpg";
    }

    public void Dispose()
    {
        if (_ownsHttp) _http.Dispose();
    }
}
