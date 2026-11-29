using CatClawMusic.Core.Models;

namespace CatClawMusic.Core.AI;

/// <summary>
/// LLM 配置。字段名、默认值与 Android <c>core/ai/LlmModels.kt: LlmConfig</c> 逐项一致；
/// 这些默认值会直接进请求体，一个都不许凭感觉改。
/// </summary>
public sealed record LlmConfig
{
    public string Name { get; init; } = "默认配置";
    public string Provider { get; init; } = "deepseek";
    public string ApiUrl { get; init; } = "https://api.deepseek.com/v1";
    public string ApiKey { get; init; } = "";
    public string Model { get; init; } = "deepseek-v4-flash";

    /// <summary>仅对非推理模型发送。</summary>
    public double Temperature { get; init; } = 0.7;

    /// <summary>旧字段，保留兼容；新配置用 <see cref="MaxCompletionTokens"/>。</summary>
    public int MaxTokens { get; init; } = 2048;

    public bool Enabled { get; init; }

    /// <summary>当前模型失败时按顺序尝试下一个启用了退回的模型。</summary>
    public bool FallbackEnabled { get; init; }

    /// <summary>auto/disabled/low/high/max，默认 disabled。</summary>
    public string ReasoningEffort { get; init; } = "disabled";

    /// <summary>1.0 表示用模型默认，此时不发送该参数。</summary>
    public double TopP { get; init; } = 1.0;

    public double FrequencyPenalty { get; init; }
    public double PresencePenalty { get; init; }

    /// <summary>text / json_object。</summary>
    public string ResponseFormat { get; init; } = "text";

    /// <summary>含推理 token 的最大输出；0 表示用模型默认上限。</summary>
    public int MaxCompletionTokens { get; init; }

    /// <summary>C# 侧已不再发送显式 prompt_cache_key，此字段仅作配置展示。</summary>
    public bool ContextCaching { get; init; } = true;

    /// <summary>配置齐备（启用 + 有地址 + 有密钥）才走云端，对齐 Android <c>LlmConfigStore.isConfigured</c>。</summary>
    public bool IsConfigured =>
        Enabled && !string.IsNullOrWhiteSpace(ApiUrl) && !string.IsNullOrWhiteSpace(ApiKey);

    public string DisplayName() =>
        !string.IsNullOrWhiteSpace(Name) ? Name : LlmProviderInfo.ById(Provider)?.Name ?? Provider;
}

/// <summary>
/// 一条对话消息。role 取 system/user/assistant/tool。
/// <paramref name="Songs"/> 是给 UI 用的可点歌卡片，出站请求不读它，不会污染对话协议体。
/// </summary>
public sealed record ChatMessage(
    string Role,
    string Content = "",
    IReadOnlyList<ToolCall>? ToolCalls = null,
    string? ToolCallId = null,
    string? ReasoningContent = null,
    IReadOnlyList<Song>? Songs = null)
{
    public bool HasToolCalls => ToolCalls is { Count: > 0 };

    public IReadOnlyList<ToolCall> ToolCallsOrEmpty => ToolCalls ?? Array.Empty<ToolCall>();

    public IReadOnlyList<Song> SongCards => Songs ?? Array.Empty<Song>();

    public static ChatMessage System(string content) => new("system", content);

    public static ChatMessage User(string content) => new("user", content);

    public static ChatMessage Assistant(string content = "", IReadOnlyList<ToolCall>? toolCalls = null) =>
        new("assistant", content, toolCalls);

    public static ChatMessage Tool(string toolCallId, string content) => new("tool", content, ToolCallId: toolCallId);
}

/// <summary>一次工具调用；<see cref="Arguments"/> 是原始 JSON 文本，流式下由多个分片拼出。</summary>
public sealed record ToolCall(
    string Id = "",
    string Type = "function",
    string Name = "",
    string Arguments = "");

/// <summary>工具定义；<see cref="Properties"/> 走 JSON Schema 的子集。</summary>
public sealed record ToolDefinition(
    string Name,
    string Description = "",
    IReadOnlyDictionary<string, ToolParamSchema>? Properties = null,
    IReadOnlyList<string>? Required = null,
    string Type = "function")
{
    public IReadOnlyDictionary<string, ToolParamSchema> PropertiesOrEmpty =>
        Properties ?? EmptyProperties;

    public IReadOnlyList<string> RequiredOrEmpty => Required ?? Array.Empty<string>();

    private static readonly IReadOnlyDictionary<string, ToolParamSchema> EmptyProperties =
        new Dictionary<string, ToolParamSchema>(StringComparer.Ordinal);
}

public sealed record ToolParamSchema(
    string Type,
    string Description = "",
    IReadOnlyList<string>? EnumValues = null)
{
    public IReadOnlyList<string> EnumValuesOrEmpty => EnumValues ?? Array.Empty<string>();
}

/// <summary>一次模型调用的完整结果。</summary>
public sealed record LlmResponse(
    string Content = "",
    string ReasoningContent = "",
    IReadOnlyList<ToolCall>? ToolCalls = null,
    string FinishReason = "")
{
    public IReadOnlyList<ToolCall> ToolCallsOrEmpty => ToolCalls ?? Array.Empty<ToolCall>();

    public bool HasToolCalls => ToolCalls is { Count: > 0 };
}

/// <summary>流式增量：正文与思考过程分开走，UI 才能分区渲染。</summary>
public sealed record LlmStreamDelta(
    string Content = "",
    string ReasoningContent = "",
    string FinishReason = "");

/// <summary>简易聊天页（WinUI AssistantViewModel）用的流式增量。</summary>
public sealed record AiStreamDelta(
    string Content = "",
    string ReasoningContent = "",
    string FinishReason = "");

/// <summary>模型调用失败（配置缺失 / HTTP 非 2xx / 全部备用模型失败）。</summary>
public sealed class AiApiException(string message) : Exception(message);

/// <summary>Agent 全局运行设置，对齐 Android <c>AgentRunSettings</c>。</summary>
public static class AgentRunSettings
{
    public const string KeyMaxToolRounds = "agent_max_tool_rounds";
    public const string KeyMaxPlanRounds = "agent_max_plan_rounds";
    public const string KeyReasoningEffort = "agent_reasoning_effort";

    /// <summary>联网类任务实测要 6-10 轮；死循环由「同工具+同参数连续 3 次」兜底，所以放宽到 12。</summary>
    public const int DefaultMaxToolRounds = 12;

    public const int DefaultMaxPlanRounds = 0;
    public const string DefaultReasoningEffort = "disabled";

    public static readonly IReadOnlyList<string> ReasoningEffortOptions =
        new[] { "auto", "disabled", "low", "high", "max" };
}

/// <summary>服务商预设。地址与模型清单照抄 Android <c>LlmProviderInfo.ALL</c>。</summary>
public sealed record LlmProviderInfo(
    string Id,
    string Name,
    string DefaultApiUrl,
    string DefaultModel = "",
    IReadOnlyList<string>? PresetModels = null)
{
    public IReadOnlyList<string> PresetModelsOrEmpty => PresetModels ?? Array.Empty<string>();

    public static readonly IReadOnlyList<LlmProviderInfo> All = new[]
    {
        new LlmProviderInfo("deepseek", "DeepSeek", "https://api.deepseek.com/v1", "deepseek-v4-flash",
            new[] { "deepseek-v4-flash", "deepseek-v4-pro" }),
        new LlmProviderInfo("modelscope", "魔搭社区", "https://api-inference.modelscope.cn/v1", "",
            new[]
            {
                "Qwen/Qwen3.5-32B-A3B-Instruct", "Qwen/Qwen3.5-235B-A22B-Instruct",
                "Qwen/Qwen3-235B-A22B", "Qwen/Qwen2.5-Coder-32B-Instruct",
                "deepseek-ai/DeepSeek-V4-Flash", "deepseek-ai/DeepSeek-V4-Pro",
            }),
        new LlmProviderInfo("llamacpp", "llama.cpp (本地)", "http://127.0.0.1:8080/v1"),
        new LlmProviderInfo("zhipu", "智谱 AI", "https://open.bigmodel.cn/api/paas/v4", "glm-4.7-flash",
            new[]
            {
                "glm-5.2", "glm-5.1", "glm-5", "glm-5-turbo", "glm-4.7", "glm-4.7-flashx",
                "glm-4.6", "glm-4.5-air", "glm-4.7-flash", "glm-4-long",
            }),
        new LlmProviderInfo("moonshot", "Moonshot (Kimi)", "https://api.moonshot.cn/v1", "kimi-k3",
            new[] { "kimi-k3", "kimi-k2.7-code", "kimi-k2.6" }),
        new LlmProviderInfo("qwen", "通义千问", "https://dashscope.aliyuncs.com/compatible-mode/v1", "",
            new[] { "qwen3.8-max", "qwen3.7-plus", "qwen3.7-flash" }),
        new LlmProviderInfo("spark", "讯飞星火", "https://spark-api-open.xf-yun.com/v1", "",
            new[] { "spark-4.0-ultra", "spark-max", "spark-pro", "spark-lite" }),
        new LlmProviderInfo("nvidia", "NVIDIA NIM", "https://integrate.api.nvidia.com/v1",
            "nvidia/llama-3.1-nemotron-nano-8b-v1",
            new[]
            {
                "nvidia/llama-3.1-nemotron-nano-8b-v1", "nvidia/llama-3.3-nemotron-super-49b-v1",
                "meta/llama-3.3-70b-instruct", "meta/llama-3.1-8b-instruct",
                "microsoft/phi-4-mini-instruct", "mistralai/mistral-nemotron",
            }),
        new LlmProviderInfo("opencodego", "OpenCode Go", "https://opencode.ai/zen/go/v1", "deepseek-v4-flash",
            new[]
            {
                "glm-5.3", "glm-5.2", "glm-5.1", "kimi-k3", "kimi-k2.7-code", "kimi-k2.6",
                "deepseek-v4-flash", "deepseek-v4-pro", "mimo-v2.5", "mimo-v2.5-pro", "hy3",
            }),
        new LlmProviderInfo("custom", "自定义 (OpenAI 兼容)", ""),
    };

    public static LlmProviderInfo? ById(string id) =>
        All.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.Ordinal));
}
