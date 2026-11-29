using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Batch;
using CatClawMusic.Core.Lyrics;
using CatClawMusic.Core.Plugins;

namespace CatClawMusic.Data.Plugins;

/// <summary>封面源：批量「匹配封面」只依赖这个接口，测试可注入假源。</summary>
public interface ICoverSource
{
    Task<IReadOnlyList<CoverCandidate>> SearchAsync(
        LyricsSearchTarget target,
        CancellationToken ct = default);
}

/// <summary>元数据源：批量「匹配元数据」只依赖这个接口（返回插件歌曲命中，供三级匹配器挑最优）。</summary>
public interface IPluginSongSearch
{
    Task<IReadOnlyList<LyricoSongHit>> SearchAsync(
        LyricsSearchTarget target,
        CancellationToken ct = default);
}

/// <summary>
/// 插件封面/元数据搜索：遍历已安装且可用的插件（<see cref="IPluginRuntime"/> 扫描 + 按需启动），
/// 对目标歌调 v2 <c>search</c>，复用命中里的 <c>cover_url</c>（一次请求同时满足封面与元数据，同 Android）。
///
/// Windows 差异：没有可用插件命中时，**封面**允许回落到 <see cref="INeteaseService.SearchSongsAsync"/>
/// 的封面（Android 只有插件源）；元数据匹配不回落——那需要完整 metadata 接口，留待后续。
///
/// 失败收敛：单个插件超时/异常只跳过该源并记日志，不抛到批量执行器；只有调用方取消才抛。
/// </summary>
public sealed class PluginCoverSearchService : ICoverSource, IPluginSongSearch
{
    public const string NeteaseSourceId = "netease";

    /// <summary>单插件预算（Android 每个源 12s，避免一个卡死的源拖住整批）。</summary>
    public static readonly TimeSpan DefaultPerSourceTimeout = TimeSpan.FromSeconds(12);

    private const int MaxHitsPerPlugin = 10;

    private readonly IPluginRuntime _runtime;
    private readonly INeteaseService? _neteaseFallback;
    private readonly TimeSpan _perSourceTimeout;
    private readonly Action<string>? _log;
    private bool _scanned;

    public PluginCoverSearchService(
        IPluginRuntime runtime,
        INeteaseService? neteaseFallback = null,
        TimeSpan? perSourceTimeout = null,
        Action<string>? log = null)
    {
        _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
        _neteaseFallback = neteaseFallback;
        _perSourceTimeout = perSourceTimeout ?? DefaultPerSourceTimeout;
        _log = log;
    }

    /// <summary>
    /// 清掉「已扫描」标记：批量期间同一实例只扫一次目录（与 Android 的 availablePlugins 缓存同思路），
    /// 插件页新装插件后调这个再搜即可看到。
    /// </summary>
    public void InvalidateScanCache() => _scanned = false;

    /// <summary>封面候选（公开命名版本，便于测试/诊断直接调用）。</summary>
    public Task<IReadOnlyList<CoverCandidate>> SearchCoversAsync(
        LyricsSearchTarget target,
        CancellationToken ct = default) => ((ICoverSource)this).SearchAsync(target, ct);

    /// <summary>插件歌曲命中（公开命名版本，批量元数据/诊断直接调用）。</summary>
    public Task<IReadOnlyList<LyricoSongHit>> SearchHitsAsync(
        LyricsSearchTarget target,
        CancellationToken ct = default) => ((IPluginSongSearch)this).SearchAsync(target, ct);

    async Task<IReadOnlyList<LyricoSongHit>> IPluginSongSearch.SearchAsync(
        LyricsSearchTarget target,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(target);
        IReadOnlyList<SourcedHit> hits = await SearchPluginHitsAsync(target, ct).ConfigureAwait(false);
        return hits.Select(hit => hit.Hit).ToList();
    }

    async Task<IReadOnlyList<CoverCandidate>> ICoverSource.SearchAsync(
        LyricsSearchTarget target,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(target);
        IReadOnlyList<SourcedHit> hits = await SearchPluginHitsAsync(target, ct).ConfigureAwait(false);

        var candidates = new List<CoverCandidate>(hits.Count);
        foreach (SourcedHit hit in hits)
        {
            if (string.IsNullOrWhiteSpace(hit.CoverUrl)) continue;
            candidates.Add(new CoverCandidate(
                hit.SourceId,
                hit.SourceName,
                hit.CoverUrl.Trim(),
                hit.Hit.Title,
                hit.Hit.Artist,
                hit.Hit.Album,
                LyricoSongMatcher.Score(target, hit.Hit)));
        }

        if (candidates.Count == 0 && _neteaseFallback is not null)
            candidates.AddRange(await SearchNeteaseFallbackAsync(target, ct).ConfigureAwait(false));

        return CoverCandidateRules.Rank(candidates, CoverCandidateRules.MaxCandidates);
    }

    /// <summary>逐个插件搜索；单源预算内没回来就跳过。返回结果保留来源显示名（消息里要显示「来自 X」）。</summary>
    private async Task<IReadOnlyList<SourcedHit>> SearchPluginHitsAsync(
        LyricsSearchTarget target,
        CancellationToken ct)
    {
        string keyword = BuildKeyword(target);
        if (keyword.Length == 0) return Array.Empty<SourcedHit>();

        var results = new List<SourcedHit>();
        if (!_scanned)
        {
            try
            {
                await _runtime.ScanAsync(ct).ConfigureAwait(false);
                _scanned = true;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception error)
            {
                _log?.Invoke("插件扫描失败：" + error.Message);
                return results;
            }
        }

        foreach (PluginDescriptor descriptor in _runtime.Plugins)
        {
            ct.ThrowIfCancellationRequested();
            PluginManifest? manifest = descriptor.Manifest;
            if (manifest is null || descriptor.Problem is not null) continue;
            if (!SupportsSearch(manifest)) continue;

            using var sourceCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            sourceCts.CancelAfter(_perSourceTimeout);
            try
            {
                IPluginHost? host = await _runtime.StartAsync(manifest.Id, sourceCts.Token).ConfigureAwait(false);
                if (host is null) continue;
                IReadOnlyList<PluginRpcSong> songs = await host
                    .SearchAsync(keyword, PluginPayloads.FirstPage, MaxHitsPerPlugin, sourceCts.Token)
                    .ConfigureAwait(false);
                string sourceName = string.IsNullOrWhiteSpace(manifest.Name) ? manifest.Id : manifest.Name;
                foreach (PluginRpcSong song in songs)
                {
                    var hit = new LyricoSongHit(
                        song.Id,
                        song.Title,
                        song.Artist,
                        song.Album,
                        song.DurationMs,
                        song.CoverUrl ?? "",
                        song.ToJson().ToJsonString());
                    if (!hit.HasIdentity) continue;
                    results.Add(new SourcedHit(hit, manifest.Id, sourceName, song.CoverUrl ?? ""));
                }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                _log?.Invoke($"插件 {manifest.Id} 搜索超时（{_perSourceTimeout.TotalSeconds:0}s），已跳过");
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception error)
            {
                _log?.Invoke($"插件 {manifest.Id} 搜索失败：{error.Message}");
            }
        }
        return results;
    }

    /// <summary>
    /// Windows 差异：无插件封面命中时用网易云搜索结果兜底。
    /// 只取封面（元数据匹配仍要求插件源），失败静默返回空。
    /// </summary>
    private async Task<IReadOnlyList<CoverCandidate>> SearchNeteaseFallbackAsync(
        LyricsSearchTarget target,
        CancellationToken ct)
    {
        string keyword = BuildKeyword(target);
        if (keyword.Length == 0 || _neteaseFallback is null) return Array.Empty<CoverCandidate>();
        try
        {
            IReadOnlyList<OnlineTrack>? tracks = await _neteaseFallback
                .SearchSongsAsync(keyword, page: 1, pageSize: MaxHitsPerPlugin, ct)
                .ConfigureAwait(false);
            if (tracks is null) return Array.Empty<CoverCandidate>();

            var candidates = new List<CoverCandidate>();
            foreach (OnlineTrack track in tracks)
            {
                if (string.IsNullOrWhiteSpace(track.CoverUrl)) continue;
                var hit = new LyricoSongHit(
                    track.Id,
                    track.Title,
                    track.Artist,
                    track.Album,
                    track.DurationSeconds > 0 ? track.DurationSeconds * 1000L : 0,
                    track.CoverUrl!,
                    "{}");
                if (!hit.HasIdentity) continue;
                candidates.Add(new CoverCandidate(
                    NeteaseSourceId,
                    "网易云音乐",
                    track.CoverUrl!.Trim(),
                    track.Title,
                    track.Artist,
                    track.Album,
                    LyricoSongMatcher.Score(target, hit)));
            }
            return candidates;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception error)
        {
            _log?.Invoke("网易云封面回落失败：" + error.Message);
            return Array.Empty<CoverCandidate>();
        }
    }

    private static string BuildKeyword(LyricsSearchTarget target)
    {
        string title = (target.Title ?? "").Trim();
        string artist = (target.Artist ?? "").Trim();
        if (title.Length == 0) return artist;
        return artist.Length == 0 ? title : title + " " + artist;
    }

    private static bool SupportsSearch(PluginManifest manifest)
    {
        // 清单没写能力 = 不限制（与 PluginMusicHost.Supports 同语义）
        if (manifest.Capabilities.Count == 0) return true;
        return manifest.Capabilities.Any(capability =>
            string.Equals(capability, "search", StringComparison.OrdinalIgnoreCase));
    }

    private sealed record SourcedHit(
        LyricoSongHit Hit,
        string SourceId,
        string SourceName,
        string CoverUrl);
}
