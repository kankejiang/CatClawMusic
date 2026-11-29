using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.AI;

namespace CatClawMusic.Data.AI;

/// <summary>
/// <c>web_search</c> 工具，由 Agent 主循环调用（只读，可与同轮其它只读工具并行）。
/// 结果 JSON 形状与 Android <c>MusicAgentTools.WebSearch</c> 逐键对齐：
/// 成功 → <c>{"success":true,"query":…,"results":["标题|链接|摘要",…],"message":…}</c>；
/// Exa → <c>{"success":true,"query":…,"content":…,"message":"搜索完成（Exa AI 搜索）"}</c>；
/// 无结果 → <c>{"success":false,…,"message":"已搜索「q」但未找到相关结果…"}</c>；
/// 失败 → <c>{"error":…}</c>。
///
/// 与 Android 的差异：描述里去掉了 <c>fetch_web_page</c> 的引导（Windows 暂无该工具），
/// 其余键名/文案保持一致，便于两端读同一份日志与 prompt 迁移。
/// </summary>
public sealed class WebSearchTool : IAgentTool
{
    public const string ToolName = "web_search";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly IWebSearchService _search;

    public WebSearchTool(IWebSearchService search)
    {
        _search = search ?? throw new ArgumentNullException(nameof(search));
    }

    public string Name => ToolName;

    public string Description =>
        "在互联网上搜索信息，返回标题、链接与摘要，可以搜索新闻、知识、音乐资讯等内容。" +
        "当用户询问实时信息、最新资讯或你不确定的知识时使用此工具。";

    public IReadOnlyDictionary<string, ToolParamSchema> Properties { get; } =
        new Dictionary<string, ToolParamSchema>(StringComparer.Ordinal)
        {
            ["query"] = new("string", "搜索关键词"),
        };

    public IReadOnlyList<string> Required { get; } = new[] { "query" };

    public bool IsReadOnly => true;

    public async Task<string> ExecuteAsync(string argumentsJson, CancellationToken ct = default)
    {
        string query = ExtractQuery(argumentsJson);
        if (query.Length == 0) return Error("请提供搜索关键词");

        WebSearchOutcome outcome;
        try
        {
            outcome = await _search.SearchAsync(query, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Error("联网搜索失败：" + ex.Message);
        }

        switch (outcome.Kind)
        {
            case WebSearchKind.Exa:
                return Write(new JsonObject
                {
                    ["success"] = true,
                    ["query"] = query,
                    ["content"] = outcome.ExaContent ?? "",
                    ["message"] = "搜索完成（Exa AI 搜索）",
                });

            case WebSearchKind.Hits:
                var results = new JsonArray();
                foreach (WebSearchHit hit in outcome.Results)
                {
                    results.Add(WebSearchRules.FormatResultLine(hit));
                }
                return Write(new JsonObject
                {
                    ["success"] = true,
                    ["query"] = query,
                    ["results"] = results,
                    ["message"] = $"搜索完成，找到 {outcome.Results.Count} 条相关结果",
                });

            case WebSearchKind.None:
                return Write(new JsonObject
                {
                    ["success"] = false,
                    ["query"] = query,
                    ["results"] = new JsonArray(),
                    ["message"] = $"已搜索「{query}」但未找到相关结果，建议换个关键词试试",
                });

            default:
                return Error(outcome.Error ?? "联网搜索不可用");
        }
    }

    /// <summary>取 <c>query</c>（兼容模型偶发写出的 <c>keyword</c>），非字符串/缺失返回空串。</summary>
    private static string ExtractQuery(string? argumentsJson)
    {
        if (string.IsNullOrWhiteSpace(argumentsJson)) return "";
        try
        {
            using JsonDocument document = JsonDocument.Parse(argumentsJson, new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip,
            });
            if (document.RootElement.ValueKind != JsonValueKind.Object) return "";

            foreach (string key in new[] { "query", "keyword" })
            {
                if (!document.RootElement.TryGetProperty(key, out JsonElement value)) continue;
                if (value.ValueKind != JsonValueKind.String) continue;
                string text = (value.GetString() ?? "").Trim();
                if (text.Length > 0) return text;
            }
        }
        catch (JsonException)
        {
            // 参数不是 JSON：交给工具层当「没给关键词」处理
        }
        return "";
    }

    private static string Error(string message) => Write(new JsonObject { ["error"] = message });

    private static string Write(JsonObject payload) => payload.ToJsonString(JsonOptions);
}
