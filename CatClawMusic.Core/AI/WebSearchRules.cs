using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Net;

namespace CatClawMusic.Core.AI;

/// <summary>
/// 联网搜索的纯规则，逐条对齐 Android <c>core/ai/WebSearch.kt</c> 里可复用的部分：
/// 三个搜索引擎的 HTML 解析、跳转链接解包、MCP 响应剥壳、查询串构造、跨源去重与排序。
///
/// 关于「打分/排序」：Android 没有数值打分 — 排序 = **源优先级（Bing → 百度 → DuckDuckGo）+ 大小写不敏感去重 + 上限 8**，
/// 「够 3 条就停」的短路逻辑在编排层（Android 编排层按优先级 await，Windows 见 Data/WebSearchClient）。
/// 本文件提供 <see cref="MergeSources"/> 保证这个顺序是确定的。
///
/// Windows 新增两处（Android 没有，不改变解析结果）：
/// ① <see cref="NormalizeQuery"/> 额外把查询内部连续空白压成单个空格（URL 更稳定）；
/// ② <see cref="TruncateSnippet"/> 把超长摘要截到 200 字符 —— 每条都进 prompt，摘要太长纯烧 token。
/// </summary>
public static class WebSearchRules
{
    /// <summary>结果总数上限（Android <c>MAX_RESULTS = 8</c>）。</summary>
    public const int MaxResults = 8;

    /// <summary>Bing 够这么多条就不等慢源（Android <c>ENOUGH = 3</c>）。</summary>
    public const int EnoughResults = 3;

    /// <summary>Exa 正文短于这个长度就当没命中，回落 HTML 三源（Android <c>MIN_EXA_CHARS = 50</c>）。</summary>
    public const int MinExaChars = 50;

    /// <summary>单页 HTML 参与解析的最大字符数（Android <c>MAX_HTML = 2 MB</c>）。</summary>
    public const int MaxHtmlChars = 2 * 1024 * 1024;

    /// <summary>单条摘要上限（Windows 新增）。</summary>
    public const int MaxSnippetChars = 200;

    /// <summary>搜索页地址（与 Android 一致用 cn.bing.com；相对链接补全用下面的 <see cref="BingBaseUrl"/>）。</summary>
    public const string BingSearchUrl = "https://cn.bing.com/search";
    public const string BingBaseUrl = "https://www.bing.com";
    public const string BaiduBaseUrl = "https://www.baidu.com";
    public const string DuckDuckGoBaseUrl = "https://duckduckgo.com";

    private static readonly Regex BingBlock = new(@"(?s)<li class=""b_algo.*?</li>", RegexOptions.Compiled);
    private static readonly Regex BingAnchor = new(
        @"(?is)<h2[^>]*>\s*<a[^>]*href=""([^""]+)""[^>]*>(.*?)</a>", RegexOptions.Compiled);
    private static readonly Regex BingSnippet = new(@"(?is)<p[^>]*>(.*?)</p>", RegexOptions.Compiled);
    private static readonly Regex BaiduBlock = new(
        @"(?is)<h3[^>]*>.*?<a[^>]*href=""([^""]+)""[^>]*>(.*?)</a>.*?</h3>", RegexOptions.Compiled);
    private static readonly Regex DuckDuckGoBlock = new(
        @"(?is)<a[^>]*class=""result__a""[^>]*href=""([^""]+)""[^>]*>(.*?)</a>", RegexOptions.Compiled);
    private static readonly Regex DuckDuckGoSnippet = new(
        @"(?is)<a[^>]*class=""result__snippet""[^>]*>(.*?)</a>", RegexOptions.Compiled);
    private static readonly Regex TagPattern = new(@"(?s)<[^>]*>", RegexOptions.Compiled);
    private static readonly Regex Whitespace = new(@"\s+", RegexOptions.Compiled);

    // ────────────────────────── 查询构造 ──────────────────────────

    /// <summary>规整查询串；空白返回 null（调用方据此直接报「请提供搜索关键词」且不发请求）。</summary>
    public static string? NormalizeQuery(string? query)
    {
        if (string.IsNullOrWhiteSpace(query)) return null;
        string collapsed = Whitespace.Replace(query.Trim(), " ");
        return collapsed.Length == 0 ? null : collapsed;
    }

    /// <summary>URL 编码（与 Android <c>URLEncoder(...).replace("+","%20")</c> 等价：空格是 %20）。</summary>
    public static string EncodeQuery(string query) => Uri.EscapeDataString((query ?? "").Trim());

    public static string BuildBingUrl(string query) =>
        $"{BingSearchUrl}?q={EncodeQuery(query)}&mkt=zh-CN&setlang=zh-hans&count=10";

    public static string BuildBaiduUrl(string query) =>
        $"{BaiduBaseUrl}/s?wd={EncodeQuery(query)}&rn=10";

    public static string BuildDuckDuckGoUrl(string query) =>
        $"https://html.duckduckgo.com/html/?q={EncodeQuery(query)}";

    // ────────────────────────── 文本清洗 ──────────────────────────

    /// <summary>标签剥掉 + 实体解开 + 空白压平：三个源共用（对齐 Android <c>cleanText</c>）。</summary>
    public static string CleanText(string? input) =>
        Whitespace.Replace(HtmlText.DecodeEntities(TagPattern.Replace(input ?? "", " ")), " ").Trim();

    /// <summary>摘要截断（Windows 新增）：超长截到 <see cref="MaxSnippetChars"/> 并加省略号。</summary>
    public static string TruncateSnippet(string? snippet, int maxChars = MaxSnippetChars)
    {
        string value = (snippet ?? "").Trim();
        if (maxChars <= 0 || value.Length <= maxChars) return value;
        return value[..maxChars] + "…";
    }

    // ────────────────────────── 三个搜索引擎的解析 ──────────────────────────

    /// <summary>Bing 结果页：<c>&lt;li class="b_algo"&gt;</c> 块，取 h2/a 的链接与标题、第一个 p 作摘要。</summary>
    public static IReadOnlyList<WebSearchHit> ParseBing(string? html)
    {
        var results = new List<WebSearchHit>();
        if (string.IsNullOrEmpty(html)) return results;

        foreach (Match block in BingBlock.Matches(Clip(html)))
        {
            Match anchor = BingAnchor.Match(block.Value);
            if (!anchor.Success) continue;

            string title = CleanText(anchor.Groups[2].Value);
            if (title.Length == 0) continue;

            string url = Absolutize(anchor.Groups[1].Value, BingBaseUrl);
            if (url.Length == 0) continue;

            Match snippet = BingSnippet.Match(block.Value);
            results.Add(new WebSearchHit(
                title,
                url,
                snippet.Success ? CleanText(snippet.Groups[1].Value) : ""));
            if (results.Count >= MaxResults) break;
        }
        return results;
    }

    /// <summary>百度结果页：<c>&lt;h3&gt;…&lt;a&gt;</c> 结构；相对链接补 <see cref="BaiduBaseUrl"/>。</summary>
    public static IReadOnlyList<WebSearchHit> ParseBaidu(string? html)
    {
        var results = new List<WebSearchHit>();
        if (string.IsNullOrEmpty(html)) return results;

        foreach (Match match in BaiduBlock.Matches(Clip(html)))
        {
            string title = CleanText(match.Groups[2].Value);
            if (title.Length == 0) continue;

            string url = Absolutize(match.Groups[1].Value, BaiduBaseUrl);
            if (url.Length == 0) continue;

            results.Add(new WebSearchHit(title, url));
            if (results.Count >= MaxResults) break;
        }
        return results;
    }

    /// <summary>DuckDuckGo HTML 页：标题与摘要是两组独立节点，按下标配对。</summary>
    public static IReadOnlyList<WebSearchHit> ParseDuckDuckGo(string? html)
    {
        var results = new List<WebSearchHit>();
        if (string.IsNullOrEmpty(html)) return results;

        string page = Clip(html);
        var snippets = DuckDuckGoSnippet.Matches(page)
            .Select(match => CleanText(match.Groups[1].Value))
            .ToList();

        int index = 0;
        foreach (Match block in DuckDuckGoBlock.Matches(page))
        {
            string title = CleanText(block.Groups[2].Value);
            if (title.Length == 0)
            {
                index++;
                continue;
            }

            string url = UnwrapDuckDuckGo(block.Groups[1].Value);
            if (url.Length == 0)
            {
                index++;
                continue;
            }

            results.Add(new WebSearchHit(
                title,
                url,
                index < snippets.Count ? snippets[index] : ""));
            index++;
            if (results.Count >= MaxResults) break;
        }
        return results;
    }

    // ────────────────────────── 链接归一 ──────────────────────────

    /// <summary>DDG 给的是跳转链接 <c>//duckduckgo.com/l/?uddg=&lt;编码后的真地址&gt;</c>，不解开模型会读到一条没用的跳转。</summary>
    public static string UnwrapDuckDuckGo(string? raw)
    {
        string url = (raw ?? "").Trim();
        if (url.Length == 0) return "";

        if (!url.Contains("/l/?uddg=", StringComparison.OrdinalIgnoreCase))
            return Absolutize(url, DuckDuckGoBaseUrl);

        int marker = url.IndexOf("uddg=", StringComparison.OrdinalIgnoreCase);
        string target = url[(marker + "uddg=".Length)..];
        int amp = target.IndexOf('&');
        if (amp >= 0) target = target[..amp];

        // URLDecoder 语义：'+' 是空格，%XX 按 UTF-8 解；失败原样返回。
        target = target.Replace("+", " ");
        try
        {
            string decoded = Uri.UnescapeDataString(target);
            return decoded.Length > 0 ? decoded : url;
        }
        catch (UriFormatException)
        {
            return url;
        }
    }

    /// <summary>协议相对 → https；站内绝对路径 → 补站点；其余原样。</summary>
    public static string Absolutize(string? url, string baseUrl)
    {
        string value = (url ?? "").Trim();
        if (value.Length == 0) return "";
        if (value.StartsWith("//", StringComparison.Ordinal)) return "https:" + value;
        if (value.StartsWith("/", StringComparison.Ordinal)) return baseUrl + value;
        return value;
    }

    // ────────────────────────── Exa MCP ──────────────────────────

    /// <summary>
    /// Exa 走 MCP：响应可能是裸 JSON，也可能是 SSE（若干 <c>data: {...}</c> 行）。
    /// 两种都从 <c>result.content[].text</c>（或顶层 <c>content</c>）取文本，多段用换行拼。
    /// </summary>
    public static string? ParseMcpText(string? body)
    {
        if (string.IsNullOrWhiteSpace(body)) return null;

        IEnumerable<string> candidates = body.Contains("data:", StringComparison.Ordinal)
            ? body.Split('\n')
                .Where(line => line.StartsWith("data:", StringComparison.Ordinal))
                .Select(line => line["data:".Length..].Trim())
            : new[] { body };

        foreach (string raw in candidates)
        {
            if (raw.Length == 0 || string.Equals(raw, "[DONE]", StringComparison.Ordinal)) continue;

            JsonDocument document;
            try
            {
                document = JsonDocument.Parse(raw, new JsonDocumentOptions
                {
                    AllowTrailingCommas = true,
                    CommentHandling = JsonCommentHandling.Skip,
                });
            }
            catch (JsonException)
            {
                continue;
            }

            using (document)
            {
                if (document.RootElement.ValueKind != JsonValueKind.Object) continue;
                JsonElement root = document.RootElement;

                JsonElement content = default;
                bool found = root.TryGetProperty("result", out JsonElement result) &&
                             result.ValueKind == JsonValueKind.Object &&
                             result.TryGetProperty("content", out content) &&
                             content.ValueKind == JsonValueKind.Array;
                if (!found)
                {
                    found = root.TryGetProperty("content", out content) &&
                            content.ValueKind == JsonValueKind.Array;
                }
                if (!found) continue;

                var texts = new List<string>();
                foreach (JsonElement item in content.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object) continue;
                    if (!item.TryGetProperty("text", out JsonElement text) ||
                        text.ValueKind != JsonValueKind.String)
                    {
                        continue;
                    }
                    string? value = text.GetString();
                    if (!string.IsNullOrEmpty(value)) texts.Add(value);
                }

                if (texts.Count > 0) return string.Join("\n", texts);
            }
        }
        return null;
    }

    // ────────────────────────── 跨源合并 ──────────────────────────

    /// <summary>
    /// 按源优先级合并（参数顺序即优先级）：大小写不敏感 URL 去重、空标题/空链接丢弃、
    /// 摘要截断、总数封顶 <see cref="MaxResults"/>。对齐 Android <c>add()</c> + LinkedHashMap 的语义。
    /// </summary>
    public static IReadOnlyList<WebSearchHit> MergeSources(params IReadOnlyList<WebSearchHit>[] groups)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var merged = new List<WebSearchHit>(MaxResults);

        foreach (IReadOnlyList<WebSearchHit> group in groups)
        {
            if (group is null) continue;
            foreach (WebSearchHit raw in group)
            {
                if (merged.Count >= MaxResults) return merged;

                string title = CleanText(raw.Title);
                if (title.Length == 0) continue;

                string url = (raw.Url ?? "").Trim();
                if (url.Length == 0) continue;
                if (!seen.Add(url)) continue;

                merged.Add(new WebSearchHit(title, url, TruncateSnippet(raw.Snippet)));
            }
        }
        return merged;
    }

    /// <summary>工具结果里的一行：<c>title|url|snippet</c>（与 Android <c>WebSearch</c> 工具一致）。</summary>
    public static string FormatResultLine(WebSearchHit hit) =>
        $"{hit.Title}|{hit.Url}|{hit.Snippet}";

    /// <summary>把 HTML 截到解析上限（Android <c>clip(html)</c>）。</summary>
    private static string Clip(string html) =>
        html.Length <= MaxHtmlChars ? html : html[..MaxHtmlChars];

    /// <summary>MCP JSON-RPC 请求体（与 Android <c>exaSearch</c> 的字段逐项一致）。</summary>
    public static string BuildExaRequestPayload(string query)
    {
        var builder = new StringBuilder(256);
        builder.Append("""{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"web_search_exa","arguments":{""");
        builder.Append("\"query\":\"").Append(JsonEscape(query)).Append("\",");
        builder.Append("\"type\":\"auto\",");
        builder.Append("\"numResults\":8,");
        builder.Append("\"livecrawl\":\"fallback\",");
        builder.Append("\"contextMaxCharacters\":10000}}}");
        return builder.ToString();
    }

    private static string JsonEscape(string value) =>
        value.Replace("\\", "\\\\").Replace("\"", "\\\"");
}
