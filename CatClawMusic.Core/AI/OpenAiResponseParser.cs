using System.Text.Json;

namespace CatClawMusic.Core.AI;

/// <summary>
/// OpenAI 兼容响应的纯解析：非流式 <c>choices[0].message</c> 与模型目录 <c>data[].id</c>。
/// 坏 JSON / HTML 错误页 / 缺字段一律给空结果，不抛异常（对齐 Android <c>parseResponse</c>/<c>parseModels</c>）。
/// </summary>
public static class OpenAiResponseParser
{
    /// <summary>解析非流式响应；拿不到 choices 时返回空 <see cref="LlmResponse"/>。</summary>
    public static LlmResponse ParseResponse(string? body)
    {
        if (string.IsNullOrWhiteSpace(body)) return new LlmResponse();

        try
        {
            using JsonDocument document = JsonDocument.Parse(body, new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip,
            });
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return new LlmResponse();
            if (!root.TryGetProperty("choices", out JsonElement choices) || choices.ValueKind != JsonValueKind.Array)
                return new LlmResponse();
            if (choices.GetArrayLength() == 0) return new LlmResponse();

            JsonElement choice = choices[0];
            if (choice.ValueKind != JsonValueKind.Object) return new LlmResponse();
            if (!choice.TryGetProperty("message", out JsonElement message) ||
                message.ValueKind != JsonValueKind.Object)
            {
                return new LlmResponse();
            }

            var calls = new List<ToolCall>();
            if (message.TryGetProperty("tool_calls", out JsonElement toolCalls) &&
                toolCalls.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement element in toolCalls.EnumerateArray())
                {
                    if (element.ValueKind != JsonValueKind.Object) continue;
                    string? name = null;
                    string? arguments = null;
                    if (element.TryGetProperty("function", out JsonElement function) &&
                        function.ValueKind == JsonValueKind.Object)
                    {
                        name = StringValue(function, "name");
                        arguments = StringValue(function, "arguments");
                    }
                    calls.Add(new ToolCall(
                        Id: StringValue(element, "id") ?? "",
                        Type: StringValue(element, "type") ?? "function",
                        Name: name ?? "",
                        Arguments: arguments ?? ""));
                }
            }

            return new LlmResponse(
                Content: StringValue(message, "content") ?? "",
                ReasoningContent: StringValue(message, "reasoning_content") ??
                                  StringValue(message, "reasoning") ?? "",
                ToolCalls: calls,
                FinishReason: StringValue(choice, "finish_reason") ?? "");
        }
        catch (JsonException)
        {
            return new LlmResponse();
        }
    }

    /// <summary>解析模型目录；只认 <c>data[].id</c>，其余给空列表。</summary>
    public static IReadOnlyList<string> ParseModels(string? body)
    {
        if (string.IsNullOrWhiteSpace(body)) return Array.Empty<string>();

        try
        {
            using JsonDocument document = JsonDocument.Parse(body);
            if (document.RootElement.ValueKind != JsonValueKind.Object) return Array.Empty<string>();
            if (!document.RootElement.TryGetProperty("data", out JsonElement data) ||
                data.ValueKind != JsonValueKind.Array)
            {
                return Array.Empty<string>();
            }

            var models = new List<string>();
            foreach (JsonElement item in data.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                string? id = StringValue(item, "id");
                if (!string.IsNullOrEmpty(id)) models.Add(id);
            }
            return models;
        }
        catch (JsonException)
        {
            return Array.Empty<string>();
        }
    }

    /// <summary>从错误响应体里取 <c>error.message</c>；取不到返回 null。</summary>
    public static string? ParseErrorMessage(string? body)
    {
        if (string.IsNullOrWhiteSpace(body)) return null;
        try
        {
            using JsonDocument document = JsonDocument.Parse(body);
            if (document.RootElement.ValueKind != JsonValueKind.Object) return null;
            if (!document.RootElement.TryGetProperty("error", out JsonElement error) ||
                error.ValueKind != JsonValueKind.Object)
            {
                return null;
            }
            return StringValue(error, "message");
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? StringValue(JsonElement element, string property) =>
        element.TryGetProperty(property, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}
