using CatClawMusic.Core.Abstractions;

namespace CatClawMusic.Data.Remote;

/// <summary>远程缓存目录的统计与清理；目录规则与 RemoteTrackCache/Artwork/Lyrics 保持一致。</summary>
public sealed class RemoteCacheService(IAppPaths paths) : IRemoteCacheService
{
    private string AudioDirectory => Path.Combine(paths.DataDirectory, "remote-cache");
    private string LyricsDirectory => Path.Combine(paths.DataDirectory, "remote-cache", "lyrics");
    private string CoversDirectory => Path.Combine(paths.CoversDirectory, "remote");

    public Task<RemoteCacheStats> GetStatsAsync(CancellationToken ct = default) =>
        Task.Run(() => Measure(ct), ct);

    public async Task<RemoteCacheStats> ClearAsync(RemoteCacheKind kind, CancellationToken ct = default)
    {
        await Task.Run(() =>
        {
            if (kind is RemoteCacheKind.Audio or RemoteCacheKind.All)
                DeleteChildren(AudioDirectory, includeLyrics: false, ct);
            if (kind is RemoteCacheKind.Lyrics or RemoteCacheKind.All)
                DeleteChildren(LyricsDirectory, includeLyrics: true, ct);
            if (kind is RemoteCacheKind.Covers or RemoteCacheKind.All)
                DeleteChildren(CoversDirectory, includeLyrics: true, ct);
        }, ct).ConfigureAwait(false);
        return await GetStatsAsync(ct).ConfigureAwait(false);
    }

    private RemoteCacheStats Measure(CancellationToken ct)
    {
        var audio = MeasureFiles(AudioDirectory, excludeDirectory: LyricsDirectory, ct);
        var lyrics = MeasureFiles(LyricsDirectory, excludeDirectory: null, ct);
        var covers = MeasureFiles(CoversDirectory, excludeDirectory: null, ct);
        return new RemoteCacheStats(audio.Bytes, audio.Files, covers.Bytes, covers.Files, lyrics.Bytes, lyrics.Files);
    }

    private static (long Bytes, int Files) MeasureFiles(string dir, string? excludeDirectory, CancellationToken ct)
    {
        if (!Directory.Exists(dir)) return (0, 0);
        long bytes = 0;
        int files = 0;
        foreach (string path in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
        {
            ct.ThrowIfCancellationRequested();
            if (excludeDirectory is not null &&
                Path.GetFullPath(path).StartsWith(
                    Path.GetFullPath(excludeDirectory) + Path.DirectorySeparatorChar,
                    StringComparison.OrdinalIgnoreCase))
                continue;
            try
            {
                bytes += new FileInfo(path).Length;
                files++;
            }
            catch (IOException)
            {
                // 正在播放的文件可能短暂不可读；统计时跳过。
            }
        }
        return (bytes, files);
    }

    private static void DeleteChildren(string dir, bool includeLyrics, CancellationToken ct)
    {
        if (!Directory.Exists(dir)) return;
        foreach (string file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
        {
            ct.ThrowIfCancellationRequested();
            if (!includeLyrics && Path.GetFullPath(file).StartsWith(
                    Path.GetFullPath(Path.Combine(dir, "lyrics")) + Path.DirectorySeparatorChar,
                    StringComparison.OrdinalIgnoreCase))
                continue;
            try { File.Delete(file); } catch (IOException) { /* 正在播放时跳过，下次再清 */ }
        }
    }
}
