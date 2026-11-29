using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Lyrics;
using CatClawMusic.Core.Plugins;

namespace CatClawMusic.Data.Plugins;

/// <summary>
/// 插件**歌词源适配器**：把一个已初始化的 v2 插件（<see cref="IPluginHost"/>）包装成
/// <see cref="IPluginSourceAdapter"/>，输出与 LRCLIB 同形的 <see cref="LyricsSearchCandidate"/>，
/// 供下一轮把插件源合并进 <see cref="ILyricsSearchService"/>（本轮不接线）。
///
/// 两步取词（与 Lyrico 脚本插件的既定协议一致，跳不得）：
/// <list type="number">
/// <item><c>search</c> 拿到该插件自己的歌曲记录（含它需要的真实 id/extra）；</item>
/// <item>用那条记录调 <c>get_lyrics</c> —— 直接拿标题当 id 调取词，很多源会返回空。</item>
/// </list>
/// 回退：<c>search</c> 不可用/没命中时，仍用标题/艺人直接调 <c>get_lyrics</c>，
/// 兼容「自己会搜索」的插件。
/// 失败一律收敛成空集合（一个源坏了不该让整次搜词失败），只有调用方取消才抛。
/// </summary>
public sealed class PluginLyricsSourceAdapter : IPluginSourceAdapter
{
    private const string CapabilityLyrics = "lyrics";
    private const string CapabilitySearch = "search";

    /// <summary>命中后最多再试几首（首首失败才轮到下一首，正常路径只打一次取词请求）。</summary>
    private const int MaxAttempts = 3;

    private readonly IPluginHost _host;

    public PluginLyricsSourceAdapter(IPluginHost host) =>
        _host = host ?? throw new ArgumentNullException(nameof(host));

    public string SourceId => _host.Manifest.Id;

    public string SourceName =>
        string.IsNullOrWhiteSpace(_host.Manifest.Name) ? _host.Manifest.Id : _host.Manifest.Name;

    /// <summary>插件已启动并完成协议协商才算「启用」。</summary>
    public bool IsEnabled => _host.IsInitialized;

    public async Task<IReadOnlyList<LyricsSearchCandidate>> SearchLyricsAsync(
        LyricsSearchTarget target,
        int limit = 20,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (!IsEnabled || !_host.Supports(CapabilityLyrics)) return Array.Empty<LyricsSearchCandidate>();

        int take = Math.Clamp(limit, 1, 100);
        try
        {
            (List<PluginRpcSong> songs, List<LyricoSongHit> hits) = await FindHitsAsync(target, ct)
                .ConfigureAwait(false);

            var attempts = new List<PluginRpcSong>();
            int bestIndex = PickBestIndex(target, hits);
            if (bestIndex >= 0) attempts.Add(songs[bestIndex]);
            for (int index = 0; index < songs.Count && attempts.Count < MaxAttempts; index++)
            {
                if (index == bestIndex) continue;
                if (attempts.Any(song => SameSong(song, songs[index]))) continue;
                attempts.Add(songs[index]);
            }
            // 搜不到歌也不放弃：直接拿标题试一次（兼容「自己会搜索」的插件）。
            if (attempts.Count == 0) attempts.Add(DirectSong(target));

            var candidates = new List<LyricsSearchCandidate>();
            foreach (PluginRpcSong song in attempts)
            {
                ct.ThrowIfCancellationRequested();
                PluginPayloads.LyricsStreams? streams = await _host.GetLyricsAsync(song, ct).ConfigureAwait(false);
                string text = streams?.PrimaryText ?? "";
                if (string.IsNullOrWhiteSpace(text)) continue;

                candidates.Add(new LyricsSearchCandidate
                {
                    SourceId = SourceId,
                    SourceName = SourceName,
                    TrackTitle = FirstNonEmpty(song.Title, target.Title),
                    Artist = FirstNonEmpty(song.Artist, target.Artist),
                    Album = FirstNonEmpty(song.Album, target.Album),
                    DurationMs = song.DurationMs > 0 ? song.DurationMs : target.DurationMs,
                    LyricsText = text,
                    HasSyncedLyrics = LyricsSearchRules.LooksSyncedLyrics(text),
                    IsWordByWord = false,
                    IsInstrumental = false,
                });
            }

            return LyricsRanking.Rank(target, candidates).Take(take).ToList();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // 插件异常/协议怪响应：当作该源此刻没结果，不影响其它源。
            return Array.Empty<LyricsSearchCandidate>();
        }
    }

    /// <summary>搜索命中（songs 与便于打分的 <see cref="LyricoSongHit"/> 一一对应）；失败/无搜索能力返回空。</summary>
    private async Task<(List<PluginRpcSong> Songs, List<LyricoSongHit> Hits)> FindHitsAsync(
        LyricsSearchTarget target,
        CancellationToken ct)
    {
        if (!_host.Supports(CapabilitySearch)) return (new List<PluginRpcSong>(), new List<LyricoSongHit>());

        string keyword = JoinKeyword(target.Title, target.Artist);
        if (keyword.Length == 0) return (new List<PluginRpcSong>(), new List<LyricoSongHit>());

        IReadOnlyList<PluginRpcSong> found = await _host
            .SearchAsync(keyword, PluginPayloads.FirstPage, PluginPayloads.DefaultSearchPageSize, ct)
            .ConfigureAwait(false);

        // 「歌名 + 歌手」查不到时退回纯歌名再搜一次：不少源对多关键词做 AND 匹配，
        // 歌手名带 feat./多艺人时整条搜不到，纯歌名却能命中。只在首轮 0 结果时多发一次。
        if (found.Count == 0 && !string.Equals(keyword, target.Title.Trim(), StringComparison.Ordinal))
        {
            string titleOnly = target.Title.Trim();
            if (titleOnly.Length > 0 && titleOnly != keyword)
                found = await _host
                    .SearchAsync(titleOnly, PluginPayloads.FirstPage, PluginPayloads.DefaultSearchPageSize, ct)
                    .ConfigureAwait(false);
        }

        var songs = found.ToList();
        var hits = songs.Select(ToLyricoHit).ToList();
        return (songs, hits);
    }

    private static int PickBestIndex(LyricsSearchTarget target, List<LyricoSongHit> hits)
    {
        if (hits.Count == 0) return -1;
        LyricoSongHit? best = LyricoSongMatcher.PickBest(target, hits);
        return best is null ? -1 : hits.IndexOf(best);
    }

    private static LyricoSongHit ToLyricoHit(PluginRpcSong song) => new(
        song.Id,
        song.Title,
        song.Artist,
        song.Album,
        song.DurationMs,
        song.CoverUrl,
        song.ToJson().ToJsonString());

    /// <summary>搜索不可用/无命中时的直调参数：平台用插件 id，id 留空（插件自己按标题找）。</summary>
    private PluginRpcSong DirectSong(LyricsSearchTarget target) => new(
        Id: "",
        Platform: _host.Manifest.Id,
        Title: target.Title,
        Artist: target.Artist,
        Album: target.Album,
        DurationMs: target.DurationMs);

    private static bool SameSong(PluginRpcSong a, PluginRpcSong b) =>
        string.Equals(a.Id, b.Id, StringComparison.Ordinal) &&
        string.Equals(a.Platform, b.Platform, StringComparison.Ordinal);

    private static string JoinKeyword(string title, string artist)
    {
        string trimmedTitle = (title ?? "").Trim();
        string trimmedArtist = (artist ?? "").Trim();
        if (trimmedTitle.Length == 0) return trimmedArtist;
        return trimmedArtist.Length == 0 ? trimmedTitle : trimmedTitle + " " + trimmedArtist;
    }

    private static string FirstNonEmpty(string? first, string? second) =>
        !string.IsNullOrWhiteSpace(first) ? first! : second ?? "";
}
