using System.Security.Cryptography;
using System.Text;
using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Audio;
using CatClawMusic.Core.Models;
using CatClawMusic.Core.Remote;
using CatClawMusic.Core.Settings;
using CatClawMusic.Data;
using CatClawMusic.Data.Remote;
using Xunit;

namespace CatClawMusic.Tests.Data;

/// <summary>
/// 远程音频缓存 LRU：按访问时间淘汰最旧完整文件、.part 保留且不计数、未超限不删、
/// 设置上限钳位（100..15000，默认 500）、命中刷新访问时间、GetStats/Clear。
/// 全部用临时目录，不联网。
/// </summary>
public sealed class RemoteCacheEvictionTests
{
    private sealed class FakeSettingsStore(AppSettings settings) : ISettingsStore
    {
        public AppSettings Settings { get; set; } = settings;

        public Task<AppSettings> LoadAsync(CancellationToken ct = default) => Task.FromResult(Settings);

        public Task SaveAsync(AppSettings value, CancellationToken ct = default)
        {
            Settings = value;
            return Task.CompletedTask;
        }
    }

    private sealed class Env : IDisposable
    {
        public Env()
        {
            Root = TestPaths.TempDirectory("remote-lru");
            Paths = new AppPaths(Root);
            CacheDirectory = Path.Combine(Paths.DataDirectory, RemoteCacheManager.CacheDirectoryName);
            Directory.CreateDirectory(CacheDirectory);
        }

        public string Root { get; }

        public AppPaths Paths { get; }

        public string CacheDirectory { get; }

        public string Write(string name, int bytes, TimeSpan age)
        {
            string path = Path.Combine(CacheDirectory, name);
            File.WriteAllBytes(path, new byte[bytes]);
            File.SetLastAccessTimeUtc(path, DateTime.UtcNow - age);
            return path;
        }

        public void Dispose()
        {
            try { Directory.Delete(Root, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 临时目录清理失败不影响测试结论。
            }
        }
    }

    // ── LRU 基本行为 ────────────────────────────────────────────────────────

    [Fact]
    public void EvictsOldestFilesUntilUnderByteLimit()
    {
        using var env = new Env();
        env.Write("old.mp3", 400 * 1024, TimeSpan.FromHours(3));
        env.Write("mid.mp3", 400 * 1024, TimeSpan.FromHours(2));
        env.Write("new.mp3", 400 * 1024, TimeSpan.FromHours(1));
        var manager = new RemoteCacheManager(env.CacheDirectory, () => AudioCacheRules.DefaultCacheSizeMb);

        int deleted = manager.EvictBySize(900 * 1024); // 1.2MB → 删最旧 400KB 后 = 800KB

        Assert.Equal(1, deleted);
        Assert.False(File.Exists(Path.Combine(env.CacheDirectory, "old.mp3")));
        Assert.True(File.Exists(Path.Combine(env.CacheDirectory, "mid.mp3")));
        Assert.True(File.Exists(Path.Combine(env.CacheDirectory, "new.mp3")));
    }

    [Fact]
    public void DoesNotEvictWhenUnderLimit()
    {
        using var env = new Env();
        env.Write("a.mp3", 100 * 1024, TimeSpan.FromDays(2));
        env.Write("b.mp3", 100 * 1024, TimeSpan.FromDays(1));
        var manager = new RemoteCacheManager(env.CacheDirectory, () => AudioCacheRules.DefaultCacheSizeMb);

        int deleted = manager.EvictBySize(1024 * 1024);

        Assert.Equal(0, deleted);
        Assert.Equal(2, Directory.GetFiles(env.CacheDirectory).Length);
    }

    [Fact]
    public void KeepsPartFilesAndExcludesThemFromLimit()
    {
        using var env = new Env();
        env.Write("old.mp3", 600 * 1024, TimeSpan.FromHours(3));
        env.Write("new.mp3", 600 * 1024, TimeSpan.FromHours(1));
        string part = env.Write("download.mp3.part", 5 * 1024 * 1024, TimeSpan.FromDays(9));
        var manager = new RemoteCacheManager(env.CacheDirectory, () => AudioCacheRules.DefaultCacheSizeMb);

        // 只按完整文件算 1.2MB，限 700KB → 删最旧完整文件；.part 再大再旧也不参与。
        int deleted = manager.EvictBySize(700 * 1024);

        Assert.Equal(1, deleted);
        Assert.False(File.Exists(Path.Combine(env.CacheDirectory, "old.mp3")));
        Assert.True(File.Exists(Path.Combine(env.CacheDirectory, "new.mp3")));
        Assert.True(File.Exists(part));
        Assert.Equal(5 * 1024 * 1024, new FileInfo(part).Length);
    }

    [Fact]
    public void DeletesEverythingWhenSingleFileExceedsLimit()
    {
        using var env = new Env();
        env.Write("huge.mp3", 2 * 1024 * 1024, TimeSpan.FromMinutes(1));
        var manager = new RemoteCacheManager(env.CacheDirectory, () => AudioCacheRules.DefaultCacheSizeMb);

        int deleted = manager.EvictBySize(1024 * 1024);

        Assert.Equal(1, deleted);
        Assert.Empty(Directory.GetFiles(env.CacheDirectory));
    }

    // ── 设置上限与钳位 ──────────────────────────────────────────────────────

    [Fact]
    public async Task SettingsLimitIsClampedToRuleBounds()
    {
        using var env = new Env();
        var low = new RemoteCacheManager(env.CacheDirectory, new FakeSettingsStore(
            new AppSettings { RemoteCacheLimitMb = 1 }));
        var high = new RemoteCacheManager(env.CacheDirectory, new FakeSettingsStore(
            new AppSettings { RemoteCacheLimitMb = 999_999 }));
        var empty = new RemoteCacheManager(env.CacheDirectory, new FakeSettingsStore(new AppSettings()));

        Assert.Equal(AudioCacheRules.MinCacheSizeMb, await low.GetLimitMbAsync());
        Assert.Equal(AudioCacheRules.MaxCacheSizeMb, await high.GetLimitMbAsync());
        Assert.Equal(AudioCacheRules.DefaultCacheSizeMb, await empty.GetLimitMbAsync());
    }

    [Fact]
    public void DefaultAppSettingsFieldIsFiveHundredMegabytes()
    {
        Assert.Equal(500, new AppSettings().RemoteCacheLimitMb);
        Assert.Equal(500, AudioCacheRules.DefaultCacheSizeMb);
    }

    // ── 访问时间刷新 / 统计 / 清理 ──────────────────────────────────────────

    [Fact]
    public void RefreshAccessTimeUpdatesLastAccess()
    {
        using var env = new Env();
        string path = env.Write("song.mp3", 128, TimeSpan.FromDays(10));

        RemoteCacheManager.RefreshAccessTime(path);

        DateTime refreshed = File.GetLastAccessTimeUtc(path);
        Assert.True(refreshed > DateTime.UtcNow.AddMinutes(-1));
        Assert.True(refreshed < DateTime.UtcNow.AddMinutes(1));
    }

    [Fact]
    public async Task TrackCacheHitRefreshesAccessTimeAndReportsStats()
    {
        using var env = new Env();
        Song song = HttpSong();
        string cachedPath = CachedPath(env.Paths, song);
        File.WriteAllBytes(cachedPath, new byte[64]);
        File.SetLastAccessTimeUtc(cachedPath, DateTime.UtcNow.AddDays(-7));
        var cache = new RemoteTrackCache(env.Paths, new FakeSettingsStore(
            new AppSettings { RemoteCacheLimitMb = AudioCacheRules.MinCacheSizeMb }));

        string result = await cache.GetLocalPathAsync(song);

        Assert.Equal(cachedPath, result);
        Assert.True(File.GetLastAccessTimeUtc(cachedPath) > DateTime.UtcNow.AddHours(-1));
        RemoteCacheStats stats = await cache.GetStatsAsync();
        Assert.Equal(64, stats.AudioBytes);
        Assert.Equal(1, stats.AudioFiles);
        Assert.Equal(0, stats.CoverBytes + stats.LyricsBytes);
    }

    [Fact]
    public async Task StatsAndClearKeepPartFiles()
    {
        using var env = new Env();
        env.Write("a.mp3", 100, TimeSpan.FromDays(1));
        env.Write("b.mp3", 200, TimeSpan.FromDays(1));
        env.Write("c.mp3.part", 300, TimeSpan.Zero);
        var manager = new RemoteCacheManager(env.CacheDirectory, () => AudioCacheRules.DefaultCacheSizeMb);

        RemoteCacheStats before = await manager.GetStatsAsync();
        Assert.Equal(600, before.AudioBytes);
        Assert.Equal(3, before.AudioFiles);

        RemoteCacheStats after = await manager.ClearAsync();

        Assert.Equal(300, after.AudioBytes); // 只剩 .part
        Assert.Equal(1, after.AudioFiles);
        Assert.Empty(Directory.GetFiles(env.CacheDirectory, "*.mp3"));
        Assert.Single(Directory.GetFiles(env.CacheDirectory, "*.part"));
    }

    [Fact]
    public async Task MissingDirectoryIsHandledSilently()
    {
        string root = TestPaths.TempDirectory("remote-missing");
        try
        {
            string missing = Path.Combine(root, "not-created", "remote-cache");
            var manager = new RemoteCacheManager(missing, () => AudioCacheRules.DefaultCacheSizeMb);

            Assert.Equal(0, manager.EvictBySize(1024));
            Assert.Equal(0, await manager.EvictIfNeededAsync());
            RemoteCacheStats stats = await manager.GetStatsAsync();
            Assert.Equal(0, stats.TotalBytes);
            RemoteCacheStats cleared = await manager.ClearAsync();
            Assert.Equal(0, cleared.TotalBytes);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { /* 忽略 */ }
        }
    }

    // ── 工具 ────────────────────────────────────────────────────────────────

    private static Song HttpSong() => new()
    {
        Id = 42,
        Title = "歌",
        FilePath = "http://server/music/song.mp3",
        Source = SongSource.WebDAV,
        Protocol = ProtocolType.WebDAV,
        RemoteId = "/music/song.mp3",
        FileSizeBytes = 1024,
    };

    /// <summary>复算 RemoteTrackCache 的缓存文件名（SHA256(Protocol|RemoteId) + 扩展名）。</summary>
    private static string CachedPath(AppPaths paths, Song song)
    {
        string directory = Path.Combine(paths.DataDirectory, RemoteCacheManager.CacheDirectoryName);
        Directory.CreateDirectory(directory);
        string extension = RemoteSourceRules.ExtensionOf(song.RemoteId ?? "");
        if (!RemoteSourceRules.IsAudioFile("x" + extension))
            extension = RemoteSourceRules.ExtensionOf(song.FilePath);
        if (!RemoteSourceRules.IsAudioFile("x" + extension)) extension = ".mp3";
        string key = $"{song.Protocol}|{song.RemoteId}";
        if (string.IsNullOrWhiteSpace(song.RemoteId)) key += "|" + song.FilePath;
        string name = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key))).ToLowerInvariant();
        return Path.Combine(directory, name + extension);
    }

    // ── Range 整份响应缓存清理（回填结束调用） ───────────────────────────────

    private sealed class StubHandler : HttpMessageHandler
    {
        public int Requests;
        public byte[] Body { get; set; } = Array.Empty<byte>();

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Requests);
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(Body),
            });
        }
    }

    [Fact]
    public async Task RangeReaderClearsWholeResponseCache()
    {
        var handler = new StubHandler { Body = Enumerable.Range(0, 100).Select(index => (byte)index).ToArray() };
        var reader = new RemoteRangeReader(new HttpClient(handler));

        byte[]? first = await reader.ReadRangeAsync(HttpSong(), 10, 5);
        byte[]? second = await reader.ReadRangeAsync(HttpSong(), 20, 5);
        Assert.Equal(handler.Body.Skip(10).Take(5), first);
        Assert.Equal(handler.Body.Skip(20).Take(5), second);
        Assert.Equal(1, handler.Requests); // 200 整份缓存：两次切片只请求一次

        int cleared = reader.ClearWholeResponseCache();
        Assert.Equal(1, cleared);

        byte[]? third = await reader.ReadRangeAsync(HttpSong(), 30, 5);
        Assert.Equal(handler.Body.Skip(30).Take(5), third);
        Assert.Equal(2, handler.Requests); // 清空后需要重新请求
    }

    private sealed class FakeRangeReader : IRemoteRangeReader
    {
        public int ClearCalls;

        public Task<byte[]?> ReadRangeAsync(
            Song song, long offset, int length, CancellationToken ct = default)
            => Task.FromResult<byte[]?>(null);

        public int ClearWholeResponseCache()
        {
            Interlocked.Increment(ref ClearCalls);
            return 0;
        }
    }

    private sealed class PassThroughArtworkCache : IRemoteArtworkCache
    {
        public Task<string?> GetLocalPathAsync(string cacheKey, string url, CancellationToken ct = default)
            => Task.FromResult<string?>(null);
    }

    private sealed class PassThroughLyricsCache : IRemoteLyricsCache
    {
        public Task<string?> GetLocalPathAsync(
            string cacheKey, string url, string remotePath, CancellationToken ct = default)
            => Task.FromResult<string?>(null);

        public Task<string?> SaveTextAsync(
            string cacheKey, string remoteId, string text, CancellationToken ct = default)
            => Task.FromResult<string?>(null);
    }

    [Fact]
    public async Task BackfillEndClearsRangeWholeResponseCache()
    {
        using var test = new TestDatabase();
        var range = new FakeRangeReader();
        var service = new RemoteSourceService(
            test.Db,
            new PassThroughArtworkCache(),
            new PassThroughLyricsCache(),
            new RemoteTrackCache(test.Paths),
            (_, _) => Task.FromResult<CatClawMusic.Core.Library.AudioTagSnapshot?>(null),
            range);

        var result = await service.BackfillMetadataAsync(new ConnectionProfile
        {
            Protocol = ProtocolType.WebDAV,
        });

        Assert.Equal(0, result.Total);
        Assert.Equal(1, range.ClearCalls); // 回填结束（即使 0 行）也清空 Range 整份缓存
    }
}