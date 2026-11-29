using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Audio;
using CatClawMusic.Core.Settings;

namespace CatClawMusic.Data.Remote;

/// <summary>
/// 远程音频整首缓存（<c>{DataDirectory}\remote-cache</c>）的长期治理：
/// 按 <see cref="AudioCacheRules"/> 的字节上限与 LRU 规则淘汰最旧完整文件（<c>.part</c> 不参与、不删），
/// 命中时刷新访问时间，另提供统计/清理。
///
/// 失败全部静默（缓存治理不能影响播放）；上限来自 <see cref="AppSettings.RemoteCacheLimitMb"/>，
/// 每次读取都用 <see cref="AudioCacheRules.ClampSizeMb"/> 钳位（100..15000 MB，默认 500）。
/// </summary>
public sealed class RemoteCacheManager
{
    /// <summary>远程音频缓存子目录名（与 <see cref="RemoteTrackCache"/>/<see cref="RemoteCacheService"/> 一致）。</summary>
    public const string CacheDirectoryName = "remote-cache";

    /// <summary>设置读取节流间隔：同一进程内避免每次缓存命中都读一遍 settings.json。</summary>
    private static readonly TimeSpan LimitCacheDuration = TimeSpan.FromSeconds(5);

    private readonly Func<string> _directoryProvider;
    private readonly ISettingsStore? _settings;
    private readonly Func<int>? _limitOverride;
    private readonly object _limitGate = new();
    private int? _cachedLimitMb;
    private DateTimeOffset _cachedLimitAt;

    /// <summary>生产用：目录 = <see cref="IAppPaths.DataDirectory"/> + <c>remote-cache</c>，上限读应用设置。</summary>
    public RemoteCacheManager(IAppPaths paths, ISettingsStore? settings = null)
        : this(
            () => Path.Combine((paths ?? throw new ArgumentNullException(nameof(paths))).DataDirectory,
                CacheDirectoryName),
            settings,
            limitOverride: null)
    {
    }

    /// <summary>测试/诊断用：直接指定目录与上限来源（MB，仍会钳位）。</summary>
    public RemoteCacheManager(string cacheDirectory, Func<int> limitMbProvider)
        : this(
            () => cacheDirectory ?? throw new ArgumentNullException(nameof(cacheDirectory)),
            settings: null,
            limitMbProvider ?? throw new ArgumentNullException(nameof(limitMbProvider)))
    {
    }

    /// <summary>测试/诊断用：直接指定目录与设置来源（上限仍按 AudioCacheRules 钳位）。</summary>
    public RemoteCacheManager(string cacheDirectory, ISettingsStore? settings)
        : this(
            () => cacheDirectory ?? throw new ArgumentNullException(nameof(cacheDirectory)),
            settings,
            limitOverride: null)
    {
    }

    private RemoteCacheManager(Func<string> directoryProvider, ISettingsStore? settings, Func<int>? limitOverride)
    {
        _directoryProvider = directoryProvider;
        _settings = settings;
        _limitOverride = limitOverride;
    }

    /// <summary>缓存目录绝对路径（可能尚不存在）。</summary>
    public string DirectoryPath => _directoryProvider();

    /// <summary>
    /// 当前生效的上限（MB，已钳位）：优先测试注入值，其次应用设置（5 秒节流），读不到时用默认 500。
    /// </summary>
    public async Task<int> GetLimitMbAsync(CancellationToken ct = default) =>
        await ResolveLimitMbAsync(ct).ConfigureAwait(false);

    /// <summary>
    /// 读取上限后按设置值执行一次 LRU 淘汰。返回删除的完整文件数；任何失败静默。
    /// </summary>
    public async Task<int> EvictIfNeededAsync(CancellationToken ct = default)
    {
        int limitMb = await ResolveLimitMbAsync(ct).ConfigureAwait(false);
        return Evict(limitMb, ct);
    }

    /// <summary>按 MB 上限执行 LRU 淘汰（内部会钳位到 100..15000）。返回删除的完整文件数。</summary>
    public int Evict(int limitMb, CancellationToken ct = default) =>
        EvictBySize(AudioCacheRules.SizeBytes(limitMb), ct);

    /// <summary>
    /// 按字节上限执行 LRU 淘汰（测试/诊断可直接用小上限验证）。
    /// 统计只算顶层完整文件；<c>.part</c> 临时文件不计入、不删除（可能正在写）。
    /// </summary>
    public int EvictBySize(long maxBytes, CancellationToken ct = default)
    {
        if (maxBytes <= 0) return 0;
        try
        {
            string directory = DirectoryPath;
            List<AudioCacheEntry> entries = ScanCompleteEntries(directory, ct);
            IReadOnlyList<string> victims = AudioCacheRules.PlanEviction(entries, maxBytes);
            int deleted = 0;
            foreach (string key in victims)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    string path = Path.Combine(directory, key);
                    if (!File.Exists(path)) continue;
                    File.Delete(path);
                    deleted++;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // 正在播放/被占用的缓存文件删不掉：跳过，下次再试。
                }
            }
            return deleted;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return 0;
        }
    }

    /// <summary>远程音频缓存统计（只统计 <c>remote-cache</c> 顶层的完整文件与 .part 临时文件）。</summary>
    public Task<RemoteCacheStats> GetStatsAsync(CancellationToken ct = default) =>
        Task.Run(() =>
        {
            try
            {
                (long bytes, int files) = Measure(DirectoryPath, ct);
                return new RemoteCacheStats(bytes, files, 0, 0, 0, 0);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                return new RemoteCacheStats(0, 0, 0, 0, 0, 0);
            }
        }, ct);

    /// <summary>清空远程音频缓存里的完整文件（<c>.part</c> 留给正在进行的下载），返回清理后统计。</summary>
    public async Task<RemoteCacheStats> ClearAsync(CancellationToken ct = default)
    {
        await Task.Run(() =>
        {
            try
            {
                string directory = DirectoryPath;
                if (!Directory.Exists(directory)) return;
                foreach (string path in Directory.EnumerateFiles(directory, "*", SearchOption.TopDirectoryOnly))
                {
                    ct.ThrowIfCancellationRequested();
                    if (path.EndsWith(AudioCacheRules.PartExtension, StringComparison.OrdinalIgnoreCase))
                        continue;
                    try { File.Delete(path); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        // 正在播放时跳过，下次再清。
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                // 清理失败静默。
            }
        }, ct).ConfigureAwait(false);
        return await GetStatsAsync(ct).ConfigureAwait(false);
    }

    /// <summary>缓存命中时刷新访问时间（LRU 判据）；失败静默。</summary>
    public static void RefreshAccessTime(string? filePath)
    {
        if (string.IsNullOrEmpty(filePath)) return;
        try
        {
            if (File.Exists(filePath)) File.SetLastAccessTimeUtc(filePath, DateTime.UtcNow);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 部分文件系统（FAT/网络盘）不允许改时间戳：忽略。
        }
    }

    /// <summary>扫描缓存目录顶层的完整文件（不含 <c>.part</c>，也不递归进 lyrics/covers 子目录）。</summary>
    public static List<AudioCacheEntry> ScanCompleteEntries(string directory, CancellationToken ct = default)
    {
        var result = new List<AudioCacheEntry>();
        if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory)) return result;
        foreach (string path in Directory.EnumerateFiles(directory, "*", SearchOption.TopDirectoryOnly))
        {
            ct.ThrowIfCancellationRequested();
            string name = Path.GetFileName(path);
            if (name.EndsWith(AudioCacheRules.PartExtension, StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                var info = new FileInfo(path);
                if (!info.Exists) continue;
                result.Add(new AudioCacheEntry(
                    name,
                    info.Length,
                    new DateTimeOffset(info.LastAccessTimeUtc)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 被占用/无权限：跳过该文件。
            }
        }
        return result;
    }

    private async Task<int> ResolveLimitMbAsync(CancellationToken ct)
    {
        if (_limitOverride is not null) return AudioCacheRules.ClampSizeMb(_limitOverride());
        if (_settings is null) return AudioCacheRules.DefaultCacheSizeMb;

        lock (_limitGate)
        {
            if (_cachedLimitMb is int cached &&
                DateTimeOffset.UtcNow - _cachedLimitAt < LimitCacheDuration)
                return cached;
        }

        int limit = AudioCacheRules.DefaultCacheSizeMb;
        try
        {
            AppSettings settings = await _settings.LoadAsync(ct).ConfigureAwait(false);
            limit = settings.RemoteCacheLimitMb;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // settings.json 损坏/不可读：回默认上限。
        }

        limit = AudioCacheRules.ClampSizeMb(limit);
        lock (_limitGate)
        {
            _cachedLimitMb = limit;
            _cachedLimitAt = DateTimeOffset.UtcNow;
        }
        return limit;
    }

    private static (long Bytes, int Files) Measure(string directory, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory)) return (0, 0);
        long bytes = 0;
        int files = 0;
        foreach (string path in Directory.EnumerateFiles(directory, "*", SearchOption.TopDirectoryOnly))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                bytes += new FileInfo(path).Length;
                files++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 正在播放的文件可能短暂不可读；统计时跳过。
            }
        }
        return (bytes, files);
    }
}
