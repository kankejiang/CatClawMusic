using System.Net.Http;
using System.Text;
using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.AI;
using CatClawMusic.Core.Net;

namespace CatClawMusic.Data.AI;

/// <summary>
/// 联网搜索的可调参数。AppSettings 不加字段，由 CompositionRoot/调用方按需传入
/// （默认值即产品默认：开启三个 HTML 源，Exa 关闭）。
/// </summary>
public sealed class WebSearchOptions
{
    public bool EnableBing { get; init; } = true;

    public bool EnableBaidu { get; init; } = true;

    public bool EnableDuckDuckGo { get; init; } = true;

    /// <summary>Exa MCP 端点；Android 用 <c>https://mcp.exa.ai/mcp</c>（免 key）。</summary>
    public string ExaEndpoint { get; init; } = "https://mcp.exa.ai/mcp";

    /// <summary>Exa Key。非空即启用 Exa 并附 <c>Authorization: Bearer</c>。</summary>
    public string? ExaApiKey { get; init; }

    /// <summary>
    /// 显式启用免 key 的 Exa MCP。**默认关闭**：Android 会无条件先打一次 mcp.exa.ai，
    /// 桌面端默认不向第三方 MCP 端点发请求（隐私/合规），需要时打开这个开关或给 Key。
    /// </summary>
    public bool EnableExa { get; init; }

    /// <summary>单源超时（任务要求 15s；Android OkHttpWebGateway 的 callTimeout 也是 15s）。</summary>
    public TimeSpan PerSourceTimeout { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>单页最多读多少字节（畸形页面能返回几十 MB）。</summary>
    public int MaxHtmlBytes { get; init; } = RemoteHttp.MaxHtmlBytes;
}

/// <summary>
/// 联网搜索客户端，实现 Android <c>core/ai/WebSearch.kt</c> 的编排策略：
///
/// 1. **可选 Exa 优先**：命中且正文够长（&gt;50 字符）直接返回，不再抓搜索页；
/// 2. 否则**并发**抓 Bing / 百度 / DuckDuckGo 的 HTML，各自 15s 超时；
/// 3. 按源优先级（Bing → 百度 → DDG）合并、大小写不敏感去重、封顶 8 条；
/// 4. 失败收敛成 <see cref="WebSearchOutcome"/>，不抛异常（只有调用方取消会抛）。
///
/// 与 Android 的差异：Exa 默认关闭（见 <see cref="WebSearchOptions.EnableExa"/>）；HTML 只读
/// <see cref="WebSearchOptions.MaxHtmlBytes"/> 字节再解析（Android 网关同样 400 KB 上限）。
/// </summary>
public sealed class WebSearchClient : IWebSearchService, IDisposable
{
    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly WebSearchOptions _options;

    public WebSearchClient(HttpClient? http = null, WebSearchOptions? options = null)
    {
        _ownsHttp = http is null;
        _http = http ?? new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        _options = options ?? new WebSearchOptions();
    }

    /// <inheritdoc />
    public string? LastError { get; private set; }

    private bool UseExa =>
        _options.EnableExa || !string.IsNullOrWhiteSpace(_options.ExaApiKey);

    /// <inheritdoc />
    public async Task<WebSearchOutcome> SearchAsync(string query, CancellationToken ct = default)
    {
        LastError = null;
        string? normalized = WebSearchRules.NormalizeQuery(query);
        if (normalized is null) return WebSearchOutcome.Failed("请提供搜索关键词");

        var notes = new List<string>();

        if (UseExa)
        {
            string? exa = await TryExaAsync(normalized, notes, ct).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(exa) && exa.Length > WebSearchRules.MinExaChars)
            {
                return WebSearchOutcome.Exa(exa);
            }
        }

        var tasks = new List<Task<SourceResult>>(3);
        if (_options.EnableBing)
        {
            tasks.Add(FetchSourceAsync("bing", WebSearchRules.BuildBingUrl(normalized),
                WebSearchRules.ParseBing, ct));
        }
        if (_options.EnableBaidu)
        {
            tasks.Add(FetchSourceAsync("baidu", WebSearchRules.BuildBaiduUrl(normalized),
                WebSearchRules.ParseBaidu, ct));
        }
        if (_options.EnableDuckDuckGo)
        {
            tasks.Add(FetchSourceAsync("duckduckgo", WebSearchRules.BuildDuckDuckGoUrl(normalized),
                WebSearchRules.ParseDuckDuckGo, ct));
        }

        if (tasks.Count == 0) return WebSearchOutcome.Failed("没有启用任何搜索源");

        SourceResult[] results = await Task.WhenAll(tasks).ConfigureAwait(false);
        var failed = results.Where(result => result.Error is not null).ToList();
        notes.AddRange(failed.Select(result => result.Error!));

        // Task.WhenAll 保持 tasks 的加入顺序 = 源优先级，所以合并顺序是确定的。
        IReadOnlyList<WebSearchHit> merged =
            WebSearchRules.MergeSources(results.Select(result => result.Hits).ToArray());

        if (merged.Count > 0)
        {
            LastError = notes.Count > 0 ? string.Join("；", notes) : null;
            return WebSearchOutcome.FromHits(merged);
        }

        if (failed.Count == results.Length)
        {
            return WebSearchOutcome.Failed(
                "联网搜索暂不可用（所有搜索源都无法访问，请稍后重试）：" + failed[0].Error);
        }

        LastError = notes.Count > 0 ? string.Join("；", notes) : null;
        return WebSearchOutcome.Empty();
    }

    private sealed record SourceResult(string Key, IReadOnlyList<WebSearchHit> Hits, string? Error);

    /// <summary>单源：带超时、把失败收成备注（一个源失败不该影响其它源）。</summary>
    private async Task<SourceResult> FetchSourceAsync(
        string key,
        string url,
        Func<string, IReadOnlyList<WebSearchHit>> parse,
        CancellationToken ct)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(_options.PerSourceTimeout);

        try
        {
            string? html = await GetHtmlAsync(url, timeoutCts.Token).ConfigureAwait(false);
            if (html is null) return new SourceResult(key, Array.Empty<WebSearchHit>(), $"{key} 无可读内容");
            try
            {
                return new SourceResult(key, parse(html), null);
            }
            catch (Exception ex)
            {
                return new SourceResult(key, Array.Empty<WebSearchHit>(), $"{key} 解析失败：{ex.Message}");
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new SourceResult(
                key,
                Array.Empty<WebSearchHit>(),
                $"{key} 超时（{_options.PerSourceTimeout.TotalSeconds:0}s）");
        }
        catch (OperationCanceledException)
        {
            throw; // 调用方取消按 .NET 约定上抛
        }
        catch (Exception ex)
        {
            return new SourceResult(key, Array.Empty<WebSearchHit>(), $"{key} 请求失败：{ex.Message}");
        }
    }

    /// <summary>可选 Exa MCP：命中返回正文，失败/过短返回 null 并记备注（随后回落 HTML 源）。</summary>
    private async Task<string?> TryExaAsync(string query, List<string> notes, CancellationToken ct)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(_options.PerSourceTimeout);

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, _options.ExaEndpoint)
            {
                Content = new StringContent(
                    WebSearchRules.BuildExaRequestPayload(query),
                    Encoding.UTF8,
                    "application/json"),
            };
            foreach ((string header, string value) in RemoteHttp.JsonPostHeaders)
            {
                if (string.Equals(header, "Content-Type", StringComparison.OrdinalIgnoreCase)) continue;
                request.Headers.TryAddWithoutValidation(header, value);
            }
            if (!string.IsNullOrWhiteSpace(_options.ExaApiKey))
            {
                request.Headers.TryAddWithoutValidation(
                    "Authorization", "Bearer " + _options.ExaApiKey!.Trim());
            }

            using HttpResponseMessage response = await _http
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                notes.Add($"exa 请求失败：HTTP {(int)response.StatusCode}");
                return null;
            }

            string body = await ReadLimitedAsync(response, timeoutCts.Token).ConfigureAwait(false);
            return WebSearchRules.ParseMcpText(body);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            notes.Add($"exa 超时（{_options.PerSourceTimeout.TotalSeconds:0}s）");
            return null;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            notes.Add("exa 请求失败：" + ex.Message);
            return null;
        }
    }

    private async Task<string?> GetHtmlAsync(string url, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        foreach ((string header, string value) in RemoteHttp.HtmlHeaders)
        {
            request.Headers.TryAddWithoutValidation(header, value);
        }

        using HttpResponseMessage response = await _http
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct)
            .ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"HTTP {(int)response.StatusCode}");
        }
        return await ReadLimitedAsync(response, ct).ConfigureAwait(false);
    }

    /// <summary>只读前 N 字节再按 UTF-8 解（畸形页面可能几十 MB，全读会先吃内存再让正则回溯爆掉）。</summary>
    private async Task<string> ReadLimitedAsync(HttpResponseMessage response, CancellationToken ct)
    {
        await using Stream stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        int limit = Math.Max(1, _options.MaxHtmlBytes);
        var buffer = new byte[Math.Min(limit, 16 * 1024)];
        using var output = new MemoryStream(Math.Min(limit, 64 * 1024));

        while (output.Length < limit)
        {
            int room = (int)Math.Min(buffer.Length, limit - output.Length);
            int read = await stream.ReadAsync(buffer.AsMemory(0, room), ct).ConfigureAwait(false);
            if (read <= 0) break;
            output.Write(buffer, 0, read);
        }

        return Encoding.UTF8.GetString(output.ToArray());
    }

    public void Dispose()
    {
        if (_ownsHttp) _http.Dispose();
    }
}
