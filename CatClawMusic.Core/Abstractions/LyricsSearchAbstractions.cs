namespace CatClawMusic.Core.Abstractions;

/// <summary>
/// 在线歌词搜索目标，字段与 Android <c>lyrico/search/LyricsRanking.kt</c> 的 <c>LyricsTarget</c> 一致。
/// DurationMs 单位是毫秒：<see cref="Models.Song.DurationSeconds"/> 需 ×1000 后再传。
/// </summary>
public sealed record LyricsSearchTarget(
    string Title,
    string Artist = "",
    string Album = "",
    long DurationMs = 0);

/// <summary>
/// 一条在线歌词候选。
///
/// 歌词正文只保留**原始文本**：有同步歌词时是带行时间戳的 LRC，否则是无时间戳纯文本；
/// 结构化解析交给播放侧现成的 <see cref="Lyrics.LyricsEncoding.ParseContent"/>，这里不做二次建模。
/// </summary>
public sealed record LyricsSearchCandidate
{
    /// <summary>来源标识：<c>lrclib</c> 或插件 id。</summary>
    public string SourceId { get; init; } = "";

    /// <summary>来源显示名，界面徽标用（<c>LRCLIB</c>）。</summary>
    public string SourceName { get; init; } = "";

    public string TrackTitle { get; init; } = "";

    public string Artist { get; init; } = "";

    public string Album { get; init; } = "";

    public long DurationMs { get; init; }

    /// <summary>歌词原文：同步歌词为 LRC，纯文本无时间戳。</summary>
    public string LyricsText { get; init; } = "";

    /// <summary>正文里是否检测到行时间戳（<c>[mm:ss</c> 或 <c>&lt;mm:ss</c>）。</summary>
    public bool HasSyncedLyrics { get; init; }

    /// <summary>是否逐字（词级时间戳）；LRCLIB 不提供，插件源可能给。</summary>
    public bool IsWordByWord { get; init; }

    /// <summary>纯音乐条目：LRCLIB 会返回 <c>instrumental=true</c>，没有可用歌词。</summary>
    public bool IsInstrumental { get; init; }

    /// <summary>排序分（越高越靠前），由 <see cref="Lyrics.LyricsRanking"/> 计算。</summary>
    public double Score { get; init; }

    /// <summary>是否能逐行/逐字滚动显示，对齐 Android <c>LyricsCandidate.isSynced</c>。</summary>
    public bool IsSynced => HasSyncedLyrics || IsWordByWord;

    /// <summary>是否有可写盘的歌词内容。</summary>
    public bool HasContent => !string.IsNullOrWhiteSpace(LyricsText);
}

/// <summary>
/// 在线歌词候选源（当前实现：LRCLIB）。
///
/// 契约：
/// 1. 网络/解析失败**不抛异常**，返回空集合/null，并把原因写进 <see cref="LastError"/>，由 UI 决定提示文案；
///    只有调用方自己的 <see cref="CancellationToken"/> 被取消时才会抛 <see cref="OperationCanceledException"/>。
/// 2. <see cref="SearchAsync"/> 的返回值已按 <see cref="Lyrics.LyricsRanking"/> 打分排序并去重。
/// 3. 写入音频/侧车文件不在这里：调用方拿 <see cref="LyricsSearchCandidate.LyricsText"/>，
///    交给 <see cref="ISongFileTools.ApplyLyricsAsync"/>（需要落成临时文件）或歌词缓存层。
/// </summary>
public interface ILyricsSearchService
{
    /// <summary>最近一次请求的失败原因；成功后会被清空。</summary>
    string? LastError { get; }

    /// <summary>按 歌名+艺人(+专辑) 模糊搜索，返回已排序候选（可能为空）。</summary>
    Task<IReadOnlyList<LyricsSearchCandidate>> SearchAsync(
        LyricsSearchTarget target,
        int limit = 20,
        CancellationToken ct = default);

    /// <summary>按 歌名+艺人+时长(+专辑) 精确取词；条件不足或未命中返回 null。</summary>
    Task<LyricsSearchCandidate?> GetExactAsync(
        LyricsSearchTarget target,
        CancellationToken ct = default);

    /// <summary>
    /// 自动匹配（批量「匹配歌词」用）：先精确取，未命中再退回搜索结果第一条。
    /// 对齐 Android <c>LyricsSearchService.autoMatch</c>。
    /// </summary>
    async Task<LyricsSearchCandidate?> AutoMatchAsync(
        LyricsSearchTarget target,
        CancellationToken ct = default)
    {
        LyricsSearchCandidate? exact = await GetExactAsync(target, ct).ConfigureAwait(false);
        if (exact is { HasContent: true }) return exact;

        IReadOnlyList<LyricsSearchCandidate> found = await SearchAsync(target, 20, ct).ConfigureAwait(false);
        return found.Count > 0 ? found[0] : null;
    }
}
