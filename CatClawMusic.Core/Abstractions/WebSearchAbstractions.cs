namespace CatClawMusic.Core.Abstractions;

/// <summary>一条联网搜索结果（字段名与 Android <c>WebHit</c> / C# 匿名对象一致：title / url / snippet）。</summary>
public sealed record WebSearchHit(string Title, string Url, string Snippet = "");

/// <summary>搜索的四种结局，分开建模是为了让工具层不必靠「空列表」猜原因。</summary>
public enum WebSearchKind
{
    /// <summary>Exa 托管搜索命中，直接带 LLM-ready 正文。</summary>
    Exa,

    /// <summary>HTML 三源（Bing/百度/DuckDuckGo）解析出的结果列表。</summary>
    Hits,

    /// <summary>搜索源都可达，但确实没有结果。</summary>
    None,

    /// <summary>无法完成搜索（关键词为空 / 全部源不可达）。</summary>
    Failed,
}

/// <summary>
/// 一次联网搜索的结果，对齐 Android <c>WebOutcome</c>
/// （Exa(content) / Hits(results) / None / Failed(reason)）。
/// </summary>
public sealed record WebSearchOutcome(
    WebSearchKind Kind,
    IReadOnlyList<WebSearchHit>? Hits = null,
    string? ExaContent = null,
    string? Error = null)
{
    public IReadOnlyList<WebSearchHit> Results => Hits ?? Array.Empty<WebSearchHit>();

    public bool IsSuccess => Kind is WebSearchKind.Exa or WebSearchKind.Hits;

    public static WebSearchOutcome Exa(string content) => new(WebSearchKind.Exa, ExaContent: content);

    public static WebSearchOutcome FromHits(IReadOnlyList<WebSearchHit> hits) =>
        new(WebSearchKind.Hits, Hits: hits);

    public static WebSearchOutcome Empty() => new(WebSearchKind.None);

    public static WebSearchOutcome Failed(string error) => new(WebSearchKind.Failed, Error: error);
}

/// <summary>
/// 联网搜索入口。契约：网络/解析失败**不抛异常**，以 <see cref="WebSearchOutcome.Failed"/> 返回
/// 并把原因写进 <see cref="LastError"/>；只有调用方自己的 <c>ct</c> 被取消才抛 <see cref="OperationCanceledException"/>。
/// </summary>
public interface IWebSearchService
{
    /// <summary>最近一次搜索的失败/降级原因；成功后会被清空。</summary>
    string? LastError { get; }

    /// <summary>搜索关键词；空/空白返回 <see cref="WebSearchOutcome.Failed"/> 且不发任何请求。</summary>
    Task<WebSearchOutcome> SearchAsync(string query, CancellationToken ct = default);
}
