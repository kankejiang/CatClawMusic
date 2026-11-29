using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace CatClawMusic.Core.AI;

/// <summary>
/// OpenAI 兼容请求的纯构造函数：端点拼接 + 请求体（含工具 schema，流式开关）。
/// 逐条对齐 Android <c>core/ai/OpenAiCompatibleClient.kt</c> 的 companion 函数；
/// 关键纪律是「**不确定的参数一律不发**」——top_p=1.0、两个 penalty=0、response_format=text、
/// reasoning_effort 的 disabled/auto 都省略，因为各家网关对未知参数会直接 400。
/// </summary>
public static class ChatRequestBuilder
{
    /// <summary>带路径前缀的版本段（智谱 /v4 等）：这类端点后面直接接 /chat/completions。</summary>
    private static readonly Regex VersionTail = new(@"/v\d+$", RegexOptions.Compiled);

    /// <summary>发请求体时中文/符号原样输出（与 Kotlin/JavaScript 序列化一致，也省 token）。</summary>
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>
    /// 端点拼接规则照抄 C# <c>BuildChatUrl</c>：已带 /chat/completions 原样；
    /// /v1 或 /v1/ 直接接；**其他版本段（智谱 /v4 等）接 /chat/completions 而不是 /v1/chat/completions**，
    /// 否则会拼成 /v4/v1/chat/completions；其余情况才补 /v1。
    /// </summary>
    public static string BuildChatUrl(string apiUrl)
    {
        string url = (apiUrl ?? "").Trim().TrimEnd('/');
        if (url.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase)) return url;
        if (url.EndsWith("/v1", StringComparison.OrdinalIgnoreCase)) return url + "/chat/completions";
        if (VersionTail.IsMatch(url)) return url + "/chat/completions";
        return url + "/v1/chat/completions";
    }

    /// <summary>
    /// 模型目录端点：与 <see cref="BuildChatUrl"/> 同一套形状判断。
    /// /v4 这类版本段后面直接接 /models，补成 /v4/v1/models 会 404。
    /// </summary>
    public static string BuildModelsUrl(string apiUrl)
    {
        string baseUrl = (apiUrl ?? "").Trim().TrimEnd('/');
        if (baseUrl.EndsWith("/models", StringComparison.OrdinalIgnoreCase)) return baseUrl;
        if (baseUrl.EndsWith("/v1", StringComparison.OrdinalIgnoreCase) || VersionTail.IsMatch(baseUrl))
            return baseUrl + "/models";
        return baseUrl + "/v1/models";
    }

    /// <summary>与 C# <c>GetDefaultMaxTokens</c> 同：deepseek 8192，其余 65536。</summary>
    public static int DefaultMaxTokens(string model) =>
        (model ?? "").ToLowerInvariant().Contains("deepseek") ? 8192 : 65536;

    /// <summary>请求体构造，逐条对齐 Android <c>buildRequestBody</c>。</summary>
    public static string BuildRequestBody(
        IReadOnlyList<ChatMessage> messages,
        IReadOnlyList<ToolDefinition>? tools,
        LlmConfig config,
        bool stream,
        string globalReasoningEffort = "")
    {
        ArgumentNullException.ThrowIfNull(messages);
        ArgumentNullException.ThrowIfNull(config);

        var messageArray = new JsonArray();
        foreach (ChatMessage message in messages)
        {
            var item = new JsonObject { ["role"] = message.Role };
            if (message.Role == "assistant" && message.HasToolCalls)
            {
                item["content"] = message.Content;
                var calls = new JsonArray();
                foreach (ToolCall call in message.ToolCallsOrEmpty)
                {
                    calls.Add(new JsonObject
                    {
                        ["id"] = call.Id,
                        ["type"] = call.Type,
                        ["function"] = new JsonObject
                        {
                            ["name"] = call.Name,
                            ["arguments"] = call.Arguments,
                        },
                    });
                }
                item["tool_calls"] = calls;
            }
            else if (message.Role == "tool")
            {
                item["tool_call_id"] = message.ToolCallId ?? "";
                item["content"] = message.Content;
            }
            else
            {
                item["content"] = message.Content;
            }
            messageArray.Add(item);
        }

        var body = new JsonObject
        {
            ["model"] = config.Model,
            ["messages"] = messageArray,
        };

        if (stream) body["stream"] = true;

        // 推理模型不支持 temperature，发了会被拒。
        bool isReasoningModel =
            !string.IsNullOrEmpty(config.ReasoningEffort) &&
            !string.Equals(config.ReasoningEffort, "disabled", StringComparison.Ordinal);
        if (!isReasoningModel) body["temperature"] = config.Temperature;

        if (config.MaxCompletionTokens > 0)
        {
            body["max_completion_tokens"] = config.MaxCompletionTokens;
        }
        else if (config.MaxTokens > 0)
        {
            body["max_tokens"] = config.MaxTokens;
        }
        else
        {
            body["max_tokens"] = DefaultMaxTokens(config.Model);
        }

        if (config.TopP > 0.0 && config.TopP < 1.0) body["top_p"] = config.TopP;
        if (config.FrequencyPenalty != 0.0) body["frequency_penalty"] = config.FrequencyPenalty;
        if (config.PresencePenalty != 0.0) body["presence_penalty"] = config.PresencePenalty;
        if (!string.IsNullOrEmpty(config.ResponseFormat) &&
            !string.Equals(config.ResponseFormat, "text", StringComparison.Ordinal))
        {
            body["response_format"] = new JsonObject { ["type"] = config.ResponseFormat };
        }

        // 单份配置自己填过力度就以配置为准；空串才回落到全局档位。
        string effort = config.ReasoningEffort ?? "";
        if (effort.Length == 0)
        {
            string global = globalReasoningEffort ?? "";
            effort = global.Length > 0 &&
                     !string.Equals(global, "disabled", StringComparison.Ordinal) &&
                     !string.Equals(global, "auto", StringComparison.Ordinal)
                ? global
                : "";
        }
        if (effort.Length > 0 &&
            !string.Equals(effort, "disabled", StringComparison.Ordinal) &&
            !string.Equals(effort, "auto", StringComparison.Ordinal))
        {
            // 只有已知支持该参数的供应商才发；枚举值原样透传，由供应商自己校验。
            switch ((config.Provider ?? "").ToLowerInvariant())
            {
                case "deepseek":
                case "moonshot":
                    body["reasoning_effort"] = effort;
                    break;
                case "nvidia":
                    if (config.Model.Contains("deepseek-ai/", StringComparison.OrdinalIgnoreCase))
                        body["reasoning_effort"] = effort;
                    break;
            }
        }

        if (tools is { Count: > 0 })
        {
            var toolArray = new JsonArray();
            foreach (ToolDefinition tool in tools)
            {
                var properties = new JsonObject();
                foreach ((string key, ToolParamSchema schema) in tool.PropertiesOrEmpty)
                {
                    var property = new JsonObject { ["type"] = schema.Type };
                    if (!string.IsNullOrEmpty(schema.Description)) property["description"] = schema.Description;
                    if (schema.EnumValuesOrEmpty.Count > 0)
                    {
                        var enumValues = new JsonArray();
                        foreach (string value in schema.EnumValuesOrEmpty) enumValues.Add(value);
                        property["enum"] = enumValues;
                    }
                    properties[key] = property;
                }

                var required = new JsonArray();
                foreach (string name in tool.RequiredOrEmpty) required.Add(name);

                toolArray.Add(new JsonObject
                {
                    ["type"] = tool.Type,
                    ["function"] = new JsonObject
                    {
                        ["name"] = tool.Name,
                        ["description"] = tool.Description,
                        ["parameters"] = new JsonObject
                        {
                            ["type"] = "object",
                            ["properties"] = properties,
                            ["required"] = required,
                        },
                    },
                });
            }
            body["tools"] = toolArray;
        }

        return body.ToJsonString(SerializerOptions);
    }
}
