using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Lyrics;
using CatClawMusic.Core.Plugins;
using CatClawMusic.Data.Plugins;

namespace CatClawMusic.Data.Lyrics;

/// <summary>
/// 歌词搜索聚合器：LRCLIB 远程源 + 已安装 v2 插件源，合并、打分、去重后返回。
///
/// 来源选择对齐 Android <c>LyricsSearchService</c>（多源并发、先到先返回的合并思路）：
/// - 远程源与各插件源**并发**查询；单个插件失败只丢该源，不影响其它源；
/// - 结果统一走 <see cref="LyricsRanking.Rank"/> 打分 + <see cref="LyricsRanking.Dedupe"/> 去重；
/// - 插件按需启动（<see cref="IPluginRuntime.StartAsync"/> 内部缓存会话），首次搜索才做磁盘扫描。
///
/// 失败语义与 <see cref="ILyricsSearchService"/> 一致：不抛网络/插件异常，只把原因写进 <see cref="LastError"/>；
/// 调用方取消会抛 <see cref="OperationCanceledException"/>。
/// </summary>
public sealed class LyricsSearchAggregator : ILyricsSearchService
{
    private readonly ILyricsSearchService _remote;
    private readonly IPluginRuntime _runtime;
    private readonly SemaphoreSlim _scanGate = new(1, 1);
    private bool _scanned;
    private string? _lastError;

    public LyricsSearchAggregator(ILyricsSearchService remote, IPluginRuntime runtime)
    {
        _remote = remote;
        _runtime = runtime;
    }

    public string? LastError => _lastError;

    public async Task<IReadOnlyList<LyricsSearchCandidate>> SearchAsync(
        LyricsSearchTarget target,
        int limit = 20,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        int take = Math.Clamp(limit, 1, 100);

        Task<IReadOnlyList<LyricsSearchCandidate>> remoteTask = _remote.SearchAsync(target, take, ct);
        Task<IReadOnlyList<IReadOnlyList<LyricsSearchCandidate>>> pluginsTask = SearchPluginsAsync(target, take, ct);
        await Task.WhenAll(remoteTask, pluginsTask).ConfigureAwait(false);

        var merged = new List<LyricsSearchCandidate>();
        merged.AddRange(await remoteTask.ConfigureAwait(false));
        foreach (IReadOnlyList<LyricsSearchCandidate> pluginResults in await pluginsTask.ConfigureAwait(false))
            merged.AddRange(pluginResults);

        IReadOnlyList<LyricsSearchCandidate> ranked =
            LyricsRanking.Dedupe(LyricsRanking.Rank(target, merged));
        string? remoteError = _remote.LastError;
        _lastError = ranked.Count == 0 && !string.IsNullOrWhiteSpace(remoteError) ? remoteError : null;
        return ranked.Take(take).ToList();
    }

    public async Task<LyricsSearchCandidate?> GetExactAsync(
        LyricsSearchTarget target, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        LyricsSearchCandidate? exact = await _remote.GetExactAsync(target, ct).ConfigureAwait(false);
        if (exact is { HasContent: true }) return exact;

        // 远程没有精确命中时，从合并结果里取排名第一的候选（插件源可能只有模糊搜索能力）。
        IReadOnlyList<LyricsSearchCandidate> merged = await SearchAsync(target, 5, ct).ConfigureAwait(false);
        return merged.Count > 0 ? merged[0] : null;
    }

    private async Task<IReadOnlyList<IReadOnlyList<LyricsSearchCandidate>>> SearchPluginsAsync(
        LyricsSearchTarget target, int limit, CancellationToken ct)
    {
        IReadOnlyList<PluginDescriptor> plugins;
        try
        {
            plugins = await EnsureScannedAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // 插件目录不可读：当作没有插件源（远程源结果照常返回）。
            return Array.Empty<IReadOnlyList<LyricsSearchCandidate>>();
        }

        List<PluginDescriptor> available = plugins
            .Where(descriptor => descriptor.Problem is null && descriptor.Manifest is not null)
            .ToList();
        if (available.Count == 0) return Array.Empty<IReadOnlyList<LyricsSearchCandidate>>();

        Task<IReadOnlyList<LyricsSearchCandidate>>[] tasks = available
            .Select(descriptor => SearchOnePluginAsync(descriptor.Manifest!.Id, target, limit, ct))
            .ToArray();
        return await Task.WhenAll(tasks).ConfigureAwait(false);
    }

    private async Task<IReadOnlyList<LyricsSearchCandidate>> SearchOnePluginAsync(
        string pluginId, LyricsSearchTarget target, int limit, CancellationToken ct)
    {
        try
        {
            IPluginHost? host = await _runtime.StartAsync(pluginId, ct).ConfigureAwait(false);
            if (host is null) return Array.Empty<LyricsSearchCandidate>();
            var adapter = new PluginLyricsSourceAdapter(host);
            if (!adapter.IsEnabled) return Array.Empty<LyricsSearchCandidate>();
            return await adapter.SearchLyricsAsync(target, limit, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // 单个插件源失败只丢这一份结果。
            return Array.Empty<LyricsSearchCandidate>();
        }
    }

    private async Task<IReadOnlyList<PluginDescriptor>> EnsureScannedAsync(CancellationToken ct)
    {
        if (_scanned) return _runtime.Plugins;
        await _scanGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!_scanned)
            {
                await _runtime.ScanAsync(ct).ConfigureAwait(false);
                _scanned = true;
            }
            return _runtime.Plugins;
        }
        finally
        {
            _scanGate.Release();
        }
    }
}
