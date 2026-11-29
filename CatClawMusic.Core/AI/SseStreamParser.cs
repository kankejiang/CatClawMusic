using System.Text;
using System.Text.Json;

namespace CatClawMusic.Core.AI;

/// <summary>
/// OpenAI 兼容 SSE 流的累加解析器，逐条对齐 Android <c>core/ai/SseStreamParser.kt</c>
/// （其本身又是 C# <c>OpenAiCompatibleLlmClient.ReadStreamAsync</c> 的移植）。
///
/// 每次请求新建一个实例（不能共享，否则并发请求的 tool_calls 分片会互相串）。
///
/// 三处必须记住的容错：
/// ① 推理模型的思考字段各家不同：<c>reasoning_content</c>（DeepSeek/智谱/Kimi）优先，回落 <c>reasoning</c>；
/// ② 有些服务商会在 delta 里显式给 <c>"tool_calls": null</c>，必须先确认是数组再遍历；
/// ③ 解析不了的块直接忽略（服务端会夹杂注释行与空块），不能让一坏块把整个回答打掉。
/// </summary>
public sealed class SseStreamParser
{
    private static readonly JsonDocumentOptions DocumentOptions = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
    };

    private readonly StringBuilder _content = new();
    private readonly StringBuilder _reasoning = new();

    /// <summary>index → (id, name, arguments 累加器)。工具调用按 index 分片，最后按 index 升序合并。</summary>
    private readonly SortedDictionary<int, ToolSlot> _slots = new();

    private string _finishReason = "";
    private bool _done;

    public bool Done => _done;

    public string Content => _content.ToString();

    public string ReasoningContent => _reasoning.ToString();

    private sealed class ToolSlot
    {
        public string Id = "";
        public string Name = "";
        public readonly StringBuilder Arguments = new();
    }

    /// <summary>
    /// 喂进一行 SSE 文本。
    /// </summary>
    /// <returns>本行产生的增量（正文/思考/结束原因）；无增量时返回 null。</returns>
    public LlmStreamDelta? FeedLine(string? line)
    {
        if (_done || line is null) return null;
        if (string.IsNullOrWhiteSpace(line) || !line.StartsWith("data:", StringComparison.Ordinal)) return null;

        string data = line["data:".Length..].Trim();
        if (string.Equals(data, "[DONE]", StringComparison.Ordinal))
        {
            _done = true;
            return null;
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(data, DocumentOptions);
        }
        catch (JsonException)
        {
            return null;
        }

        using (document)
        {
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            if (!root.TryGetProperty("choices", out JsonElement choices) || choices.ValueKind != JsonValueKind.Array)
                return null;
            if (choices.GetArrayLength() == 0) return null;

            JsonElement choice = choices[0];
            if (choice.ValueKind != JsonValueKind.Object) return null;

            if (choice.TryGetProperty("finish_reason", out JsonElement finish) &&
                finish.ValueKind == JsonValueKind.String)
            {
                _finishReason = finish.GetString() ?? "";
            }

            if (!choice.TryGetProperty("delta", out JsonElement delta) || delta.ValueKind != JsonValueKind.Object)
                return null;

            string? text = StringValue(delta, "content");
            string? think = StringValue(delta, "reasoning_content") ?? StringValue(delta, "reasoning");
            if (!string.IsNullOrEmpty(text)) _content.Append(text);
            if (!string.IsNullOrEmpty(think)) _reasoning.Append(think);

            // ② 显式 null 的 tool_calls 不是数组，直接跳过（先判 ValueKind 再遍历）。
            if (delta.TryGetProperty("tool_calls", out JsonElement toolCalls) &&
                toolCalls.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement element in toolCalls.EnumerateArray())
                {
                    if (element.ValueKind != JsonValueKind.Object) continue;
                    int index = IntValue(element, "index") ?? 0;
                    if (!_slots.TryGetValue(index, out ToolSlot? slot))
                    {
                        slot = new ToolSlot();
                        _slots[index] = slot;
                    }

                    string? id = StringValue(element, "id");
                    if (!string.IsNullOrEmpty(id)) slot.Id = id;

                    if (element.TryGetProperty("function", out JsonElement function) &&
                        function.ValueKind == JsonValueKind.Object)
                    {
                        string? name = StringValue(function, "name");
                        // 只有第一片带 name，后续片是空串或缺省 —— 别用空串把已知的名字盖掉。
                        if (!string.IsNullOrEmpty(name) && slot.Name.Length == 0) slot.Name = name;
                        string? arguments = StringValue(function, "arguments");
                        if (!string.IsNullOrEmpty(arguments)) slot.Arguments.Append(arguments);
                    }
                }
            }

            return new LlmStreamDelta(text ?? "", think ?? "", _finishReason);
        }
    }

    /// <summary>整条流的最终结果；tool_calls 按 index 升序合并。</summary>
    public LlmResponse Result()
    {
        var calls = new List<ToolCall>(_slots.Count);
        foreach ((int _, ToolSlot slot) in _slots)
        {
            calls.Add(new ToolCall(slot.Id, "function", slot.Name, slot.Arguments.ToString()));
        }

        return new LlmResponse(
            Content: _content.ToString(),
            ReasoningContent: _reasoning.ToString(),
            ToolCalls: calls,
            FinishReason: _finishReason);
    }

    private static string? StringValue(JsonElement element, string property) =>
        element.TryGetProperty(property, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static int? IntValue(JsonElement element, string property)
    {
        if (!element.TryGetProperty(property, out JsonElement value)) return null;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int number)) return number;
        if (value.ValueKind == JsonValueKind.String && int.TryParse(value.GetString(), out int parsed)) return parsed;
        return null;
    }
}
