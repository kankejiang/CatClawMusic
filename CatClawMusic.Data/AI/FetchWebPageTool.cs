using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.AI;

namespace CatClawMusic.Data.AI;

/// <summary>
/// <c>fetch_web_page</c> 工具：抓取网页正文供 Agent 深入阅读（只读，可与同轮其它只读工具并行）。
///
/// 结果 JSON 与现有 <c>web_search</c> 工具同一风格：
/// 成功 <c>{"success":true,"url":…,"title":…,"text":…,"truncated":false}</c>；
/// 失败 <c>{"error":"抓取失败: HTTP 404"}</c>。参数 <c>url</c> 必填，兼容模型偶发写成 <c>link</c>。
/// </summary>
public sealed class FetchWebPageTool : IAgentTool
{
    public const string ToolName = "fetch_web_page";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly IWebPageFetcher _fetcher;

    public FetchWebPageTool(IWebPageFetcher fetcher)
    {
        _fetcher = fetcher ?? throw new ArgumentNullException(nameof(fetcher));
    }

    public string Name => ToolName;

    public string Description =>
        "抓取指定网页的正文内容（输入 URL），返回页面标题与可读文本。" +
        "当搜索结果只给了链接和摘要、需要了解具体内容时使用此工具深入阅读页面。";

    public IReadOnlyDictionary<string, ToolParamSchema> Properties { get; } =
        new Dictionary<string, ToolParamSchema>(StringComparer.Ordinal)
        {
            ["url"] = new("string", "要抓取的网页完整 URL（http/https）"),
        };

    public IReadOnlyList<string> Required { get; } = new[] { "url" };

    public bool IsReadOnly => true;

    public async Task<string> ExecuteAsync(string argumentsJson, CancellationToken ct = default)
    {
        string url = ExtractUrl(argumentsJson);
        if (url.Length == 0) return Error("请提供要抓取的 URL");

        WebPageContent page;
        try
        {
            page = await _fetcher.FetchAsync(url, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Error("抓取失败: " + ex.Message);
        }

        if (!page.IsSuccess) return Error(page.Error ?? "抓取失败");

        return Write(new JsonObject
        {
            ["success"] = true,
            ["url"] = page.Url.Length > 0 ? page.Url : url,
            ["title"] = page.Title,
            ["text"] = page.Text,
            ["truncated"] = page.Truncated,
        });
    }

    /// <summary>取 <c>url</c>（兼容模型写成 <c>link</c>），非字符串/缺失返回空串。</summary>
    private static string ExtractUrl(string? argumentsJson)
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

            foreach (string key in new[] { "url", "link" })
            {
                if (!document.RootElement.TryGetProperty(key, out JsonElement value)) continue;
                if (value.ValueKind != JsonValueKind.String) continue;
                string text = (value.GetString() ?? "").Trim();
                if (text.Length > 0) return text;
            }
        }
        catch (JsonException)
        {
            // 参数不是 JSON：当「没给 URL」处理
        }
        return "";
    }

    private static string Error(string message) => Write(new JsonObject { ["error"] = message });

    private static string Write(JsonObject payload) => payload.ToJsonString(JsonOptions);
}
