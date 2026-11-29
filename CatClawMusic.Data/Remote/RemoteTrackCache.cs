using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Models;
using CatClawMusic.Core.Remote;

namespace CatClawMusic.Data.Remote;

/// <summary>
/// 把远程曲目落到本地缓存再交给 MediaFoundation。WebDAV URL 里的 Basic Auth
/// userinfo 会在请求前剥离，改成 Authorization 头，避免 MF 直接读 URL 时报 ACCESSDENIED。
/// SMB 的 UNC 路径也先复制到本地：MediaFoundation 直接打开 UNC 在部分机器上会报 0x80070003。
/// 缓存目录由 <see cref="RemoteCacheManager"/> 按设置的上限做 LRU 淘汰（命中刷新访问时间）。
/// </summary>
public sealed class RemoteTrackCache(IAppPaths paths, ISettingsStore? settings = null) : IRemoteTrackCache
{
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _gates = new();
    private readonly HttpClient _http = new();
    private readonly RemoteCacheManager _cache = new(paths, settings);

    public async Task<string> GetLocalPathAsync(Song song, CancellationToken ct = default)
    {
        if (!song.IsRemote) return song.FilePath;
        if (string.IsNullOrWhiteSpace(song.FilePath)) return song.FilePath;
        bool isHttp = song.FilePath.StartsWith("http", StringComparison.OrdinalIgnoreCase);
        bool isUnc = song.FilePath.StartsWith(@"\\") || song.FilePath.StartsWith("//");
        if (!isHttp && !isUnc) return song.FilePath;

        string dir = Path.Combine(paths.DataDirectory, "remote-cache");
        Directory.CreateDirectory(dir);
        string extension = ExtensionFor(song);
        string key = $"{song.Protocol}|{song.RemoteId}";
        if (string.IsNullOrWhiteSpace(song.RemoteId)) key += "|" + song.FilePath;
        string name = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key))).ToLowerInvariant();
        string finalPath = Path.Combine(dir, name + extension);
        if (File.Exists(finalPath) && new FileInfo(finalPath).Length > 0)
            return await TouchAndEvictAsync(finalPath, ct).ConfigureAwait(false);

        var gate = _gates.GetOrAdd(name, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (File.Exists(finalPath) && new FileInfo(finalPath).Length > 0)
                return await TouchAndEvictAsync(finalPath, ct).ConfigureAwait(false);
            string temp = finalPath + "." + Guid.NewGuid().ToString("N") + ".part";
            try
            {
                if (isHttp)
                    await DownloadAsync(song.FilePath, temp, ct).ConfigureAwait(false);
                else
                    await CopyLocalAsync(song.FilePath, temp, ct).ConfigureAwait(false);
                File.Move(temp, finalPath, overwrite: true);
                return await TouchAndEvictAsync(finalPath, ct).ConfigureAwait(false);
            }
            finally
            {
                try { if (File.Exists(temp)) File.Delete(temp); } catch { /* 缓存清理失败不影响播放 */ }
            }
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>远程音频整首缓存统计（设置页/诊断用）；失败静默返回 0。</summary>
    public Task<RemoteCacheStats> GetStatsAsync(CancellationToken ct = default) => _cache.GetStatsAsync(ct);

    /// <summary>清空远程音频整首缓存（保留正在写的 .part），返回清理后统计。</summary>
    public Task<RemoteCacheStats> ClearAsync(CancellationToken ct = default) => _cache.ClearAsync(ct);

    private async Task<string> TouchAndEvictAsync(string finalPath, CancellationToken ct)
    {
        // 命中/写入都刷新访问时间，否则 LRU 永远淘汰不到常用文件。
        RemoteCacheManager.RefreshAccessTime(finalPath);
        await _cache.EvictIfNeededAsync(ct).ConfigureAwait(false);
        return finalPath;
    }

    private static async Task CopyLocalAsync(string sourcePath, string target, CancellationToken ct)
    {
        await using var source = new FileStream(
            sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        if (source.Length == 0) throw new IOException("远程音频为空");
        await using var destination = new FileStream(
            target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);
        await source.CopyToAsync(destination, 81920, ct).ConfigureAwait(false);
        await destination.FlushAsync(ct).ConfigureAwait(false);
    }

    private async Task DownloadAsync(string rawUrl, string target, CancellationToken ct)
    {
        using var request = CreateRequest(rawUrl);
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct)
            .ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new IOException($"远程音频 HTTP {(int)response.StatusCode}");
        if (response.Content.Headers.ContentLength is 0)
            throw new IOException("远程音频为空");

        await using var source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await using var destination = new FileStream(
            target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);
        await source.CopyToAsync(destination, 81920, ct).ConfigureAwait(false);
        await destination.FlushAsync(ct).ConfigureAwait(false);
    }

    /// <summary>URL userinfo 只用于生成 Basic Auth 头，不能留在请求 URI 里。</summary>
    internal static HttpRequestMessage CreateRequest(string rawUrl)
    {
        var uri = new Uri(rawUrl);
        string? basic = null;
        if (uri.UserInfo.Length > 0)
        {
            string userInfo = Uri.UnescapeDataString(uri.UserInfo);
            basic = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(userInfo));
        }

        var clean = new UriBuilder(uri) { UserName = "", Password = "" }.Uri;
        var request = new HttpRequestMessage(HttpMethod.Get, clean);
        if (basic is not null)
            request.Headers.Authorization = AuthenticationHeaderValue.Parse(basic);
        return request;
    }

    private static string ExtensionFor(Song song)
    {
        string fromRemote = RemoteSourceRules.ExtensionOf(song.RemoteId ?? "");
        if (RemoteSourceRules.IsAudioFile("x" + fromRemote)) return fromRemote.ToLowerInvariant();
        string fromUrl = RemoteSourceRules.ExtensionOf(song.FilePath);
        if (RemoteSourceRules.IsAudioFile("x" + fromUrl)) return fromUrl.ToLowerInvariant();
        return ".mp3";
    }
}
