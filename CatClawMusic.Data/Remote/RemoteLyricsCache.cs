using System.Collections.Concurrent;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Remote;

namespace CatClawMusic.Data.Remote;

/// <summary>
/// WebDAV 侧车歌词下载缓存。保留原扩展名，供 LyricsService 选择 LRC/TTML/KRC 解析器。
/// </summary>
public sealed class RemoteLyricsCache : IRemoteLyricsCache, IDisposable
{
    private readonly IAppPaths _paths;
    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _gates = new();

    public RemoteLyricsCache(IAppPaths paths, HttpClient? http = null)
    {
        _paths = paths;
        _ownsHttp = http is null;
        _http = http ?? new HttpClient();
    }

    public async Task<string?> GetLocalPathAsync(
        string cacheKey,
        string url,
        string remotePath,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        if (!url.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            return File.Exists(url) ? url : null;

        string dir = Path.Combine(_paths.DataDirectory, "remote-cache", "lyrics");
        Directory.CreateDirectory(dir);
        string extension = ExtensionFor(remotePath);
        string name = Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes($"{cacheKey}|{url}"))).ToLowerInvariant();
        string finalPath = Path.Combine(dir, name + extension);
        if (File.Exists(finalPath) && new FileInfo(finalPath).Length > 0) return finalPath;

        var gate = _gates.GetOrAdd(name, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (File.Exists(finalPath) && new FileInfo(finalPath).Length > 0) return finalPath;
            string temp = finalPath + "." + Guid.NewGuid().ToString("N") + ".part";
            try
            {
                await DownloadAsync(url, temp, ct).ConfigureAwait(false);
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

    public async Task<string?> SaveTextAsync(
        string cacheKey,
        string remoteId,
        string text,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        string dir = Path.Combine(_paths.DataDirectory, "remote-cache", "lyrics");
        Directory.CreateDirectory(dir);
        string name = Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes($"{cacheKey}|{remoteId}|text"))).ToLowerInvariant();
        string finalPath = Path.Combine(dir, name + ".lrc");
        if (File.Exists(finalPath) && new FileInfo(finalPath).Length > 0) return finalPath;

        var gate = _gates.GetOrAdd(name, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (File.Exists(finalPath) && new FileInfo(finalPath).Length > 0) return finalPath;
            string temp = finalPath + "." + Guid.NewGuid().ToString("N") + ".part";
            try
            {
                await File.WriteAllTextAsync(temp, text, ct).ConfigureAwait(false);
                if (new FileInfo(temp).Length == 0) return null;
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

    private async Task DownloadAsync(string rawUrl, string target, CancellationToken ct)
    {
        using var request = RemoteTrackCache.CreateRequest(rawUrl);
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct)
            .ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new IOException($"远程歌词 HTTP {(int)response.StatusCode}");

        await using var source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await using var destination = new FileStream(
            target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);
        await source.CopyToAsync(destination, 81920, ct).ConfigureAwait(false);
        await destination.FlushAsync(ct).ConfigureAwait(false);
        if (destination.Length == 0)
            throw new IOException("远程歌词为空");
    }

    private static string ExtensionFor(string remotePath)
    {
        string extension = RemoteSourceRules.ExtensionOf(remotePath).ToLowerInvariant();
        return RemoteSourceRules.IsLyricsSidecar("x" + extension) ? extension : ".lrc";
    }

    public void Dispose()
    {
        if (_ownsHttp) _http.Dispose();
    }
}
