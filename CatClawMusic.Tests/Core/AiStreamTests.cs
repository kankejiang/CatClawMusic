using System.Text.Json;
using CatClawMusic.Core.AI;
using Xunit;

namespace CatClawMusic.Tests.Core;

/// <summary>
/// LLM 传输层纯逻辑：SSE 分片聚合、端点拼接、请求体「不确定就不发」纪律、响应/模型目录解析。
/// 全部对照 Android core/ai 的 SseStreamParser.kt + OpenAiCompatibleClient.kt 及其单测。
/// </summary>
public sealed class AiStreamTests
{
    // ---------- SSE ----------

    private static SseStreamParser Feed(params string[] lines)
    {
        var parser = new SseStreamParser();
        foreach (string line in lines) parser.FeedLine(line);
        return parser;
    }

    private static string Data(string json) => "data: " + json;

    [Fact]
    public void SseAccumulatesContentReasoningAndFinishReason()
    {
        var parser = new SseStreamParser();

        LlmStreamDelta? first = parser.FeedLine(Data("""{"choices":[{"delta":{"content":"你"}}]}"""));
        LlmStreamDelta? second = parser.FeedLine(
            Data("""{"choices":[{"delta":{"content":"好","reasoning_content":"思"}}]}"""));
        LlmStreamDelta? finish = parser.FeedLine(
            Data("""{"choices":[{"delta":{},"finish_reason":"stop"}]}"""));
        LlmStreamDelta? done = parser.FeedLine(Data("[DONE]"));

        Assert.Equal("你", first!.Content);
        Assert.Equal("好", second!.Content);
        Assert.Equal("思", second.ReasoningContent);
        Assert.Equal("stop", finish!.FinishReason);
        Assert.Null(done);
        Assert.True(parser.Done);

        LlmResponse result = parser.Result();
        Assert.Equal("你好", result.Content);
        Assert.Equal("思", result.ReasoningContent);
        Assert.Equal("stop", result.FinishReason);
        Assert.False(result.HasToolCalls);
    }

    [Fact]
    public void SseReasoningFallsBackToReasoningField()
    {
        SseStreamParser parser = Feed(Data("""{"choices":[{"delta":{"reasoning":"想一下"}}]}"""));
        Assert.Equal("想一下", parser.Result().ReasoningContent);
    }

    [Fact]
    public void SseMergesToolCallFragmentsByIndex()
    {
        var parser = new SseStreamParser();
        parser.FeedLine(Data(
            """{"choices":[{"delta":{"tool_calls":[{"index":0,"id":"call_1","type":"function","function":{"name":"search","arguments":"{\"q\":"}}]}}]}"""));
        parser.FeedLine(Data(
            """{"choices":[{"delta":{"tool_calls":[{"index":0,"function":{"arguments":"\"x\"}"}}]}}]}"""));

        // 后续分片只有 arguments，没有 name：不能把第一片的名字盖成空串
        LlmResponse result = parser.Result();
        ToolCall call = Assert.Single(result.ToolCallsOrEmpty);
        Assert.Equal("call_1", call.Id);
        Assert.Equal("function", call.Type);
        Assert.Equal("search", call.Name);
        Assert.Equal("{\"q\":\"x\"}", call.Arguments);
    }

    [Fact]
    public void SseOrdersToolCallsByIndexAndToleratesNullToolCalls()
    {
        var parser = new SseStreamParser();
        parser.FeedLine(Data(
            """{"choices":[{"delta":{"tool_calls":[{"index":1,"id":"b","function":{"name":"second","arguments":"{}"}}]}}]}"""));
        parser.FeedLine(Data(
            """{"choices":[{"delta":{"tool_calls":[{"index":0,"id":"a","function":{"name":"first","arguments":"{}"}}]}}]}"""));
        // 有些服务商会显式给 "tool_calls": null
        parser.FeedLine(Data("""{"choices":[{"delta":{"tool_calls":null}}]}"""));

        IReadOnlyList<ToolCall> calls = parser.Result().ToolCallsOrEmpty;
        Assert.Equal(2, calls.Count);
        Assert.Equal("first", calls[0].Name);
        Assert.Equal("second", calls[1].Name);
    }

    [Fact]
    public void SseIgnoresNonDataAndBrokenBlocks()
    {
        var parser = new SseStreamParser();
        Assert.Null(parser.FeedLine(""));
        Assert.Null(parser.FeedLine("event: message"));
        Assert.Null(parser.FeedLine("data: 这不是 JSON"));
        Assert.Null(parser.FeedLine("data:"));

        parser.FeedLine(Data("""{"choices":[{"delta":{"content":"好"}}]}"""));
        Assert.Equal("好", parser.Result().Content);
    }

    [Fact]
    public void SseIgnoresEverythingAfterDone()
    {
        var parser = new SseStreamParser();
        parser.FeedLine(Data("[DONE]"));
        Assert.Null(parser.FeedLine(Data("""{"choices":[{"delta":{"content":"迟到"}}]}""" )));
        Assert.Equal("", parser.Result().Content);
    }

    // ---------- 端点拼接 ----------

    [Theory]
    [InlineData("https://x/v1", "https://x/v1/chat/completions")]
    [InlineData("https://x/v1/", "https://x/v1/chat/completions")]
    [InlineData("https://x/v1///", "https://x/v1/chat/completions")]
    [InlineData("https://x/v1/chat/completions", "https://x/v1/chat/completions")]
    [InlineData("https://open.bigmodel.cn/api/paas/v4", "https://open.bigmodel.cn/api/paas/v4/chat/completions")]
    [InlineData("https://x", "https://x/v1/chat/completions")]
    public void ChatUrlAppendsPerApiVersionShape(string input, string expected) =>
        Assert.Equal(expected, ChatRequestBuilder.BuildChatUrl(input));

    [Theory]
    [InlineData("https://x/v1", "https://x/v1/models")]
    [InlineData("https://x/v1///", "https://x/v1/models")]
    [InlineData("https://open.bigmodel.cn/api/paas/v4", "https://open.bigmodel.cn/api/paas/v4/models")]
    [InlineData("https://x", "https://x/v1/models")]
    [InlineData("https://x/v1/models", "https://x/v1/models")]
    public void ModelsUrlFollowsSameVersionShape(string input, string expected) =>
        Assert.Equal(expected, ChatRequestBuilder.BuildModelsUrl(input));

    [Theory]
    [InlineData("deepseek-v4-flash", 8192)]
    [InlineData("DeepSeek-V4-Pro", 8192)]
    [InlineData("kimi-k3", 65536)]
    public void DefaultMaxTokensFollowsModelFamily(string model, int expected) =>
        Assert.Equal(expected, ChatRequestBuilder.DefaultMaxTokens(model));

    // ---------- 请求体 ----------

    private static JsonElement Body(LlmConfig config, IReadOnlyList<ChatMessage>? messages = null,
        IReadOnlyList<ToolDefinition>? tools = null, bool stream = false, string globalEffort = "")
    {
        string json = ChatRequestBuilder.BuildRequestBody(
            messages ?? new[] { new ChatMessage("user", "hi") },
            tools,
            config,
            stream,
            globalEffort);
        using JsonDocument document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private static bool Has(JsonElement element, string property) =>
        element.TryGetProperty(property, out _);

    private static double Number(JsonElement element, string property) =>
        element.GetProperty(property).GetDouble();

    private static int Integer(JsonElement element, string property) =>
        element.GetProperty(property).GetInt32();

    private static string Text(JsonElement element, string property) =>
        element.GetProperty(property).GetString() ?? "";

    [Fact]
    public void NeutralSamplingParamsAreOmitted()
    {
        JsonElement body = Body(new LlmConfig());

        Assert.True(Has(body, "temperature"));
        Assert.Equal(0.7, Number(body, "temperature"), 9);
        Assert.False(Has(body, "top_p"));
        Assert.False(Has(body, "frequency_penalty"));
        Assert.False(Has(body, "presence_penalty"));
        Assert.False(Has(body, "response_format"));
        Assert.False(Has(body, "reasoning_effort"));
        // 默认 maxTokens=2048 走 max_tokens，而不是 max_completion_tokens
        Assert.Equal(2048, Integer(body, "max_tokens"));
        Assert.False(Has(body, "max_completion_tokens"));
    }

    [Fact]
    public void NonNeutralSamplingParamsAreSent()
    {
        JsonElement body = Body(new LlmConfig
        {
            TopP = 0.8,
            FrequencyPenalty = -0.5,
            PresencePenalty = 1.25,
            ResponseFormat = "json_object",
        });

        Assert.Equal(0.8, Number(body, "top_p"), 9);
        Assert.Equal(-0.5, Number(body, "frequency_penalty"), 9);
        Assert.Equal(1.25, Number(body, "presence_penalty"), 9);
        Assert.Equal("json_object", Text(body.GetProperty("response_format"), "type"));
    }

    [Fact]
    public void MaxCompletionTokensWinsOverLegacyMaxTokens()
    {
        JsonElement body = Body(new LlmConfig { MaxTokens = 2048, MaxCompletionTokens = 9000 });
        Assert.Equal(9000, Integer(body, "max_completion_tokens"));
        Assert.False(Has(body, "max_tokens"));
    }

    [Fact]
    public void BothTokenFieldsZeroFallsBackToPerModelDefault()
    {
        JsonElement body = Body(new LlmConfig { MaxTokens = 0, MaxCompletionTokens = 0, Model = "kimi-k3" });
        Assert.Equal(65536, Integer(body, "max_tokens"));
    }

    [Fact]
    public void ReasoningEffortOnlyGoesToProvidersThatKnowIt()
    {
        Assert.Equal("high", Text(Body(new LlmConfig { Provider = "deepseek", ReasoningEffort = "high" }), "reasoning_effort"));
        Assert.True(Has(Body(new LlmConfig { Provider = "moonshot", ReasoningEffort = "max" }), "reasoning_effort"));
        // 智谱/通义用的是自己的 thinking 参数，发 reasoning_effort 会 400
        Assert.False(Has(Body(new LlmConfig { Provider = "zhipu", ReasoningEffort = "high" }), "reasoning_effort"));
        // NVIDIA 只对 deepseek-ai/ 系列透传
        Assert.False(Has(Body(new LlmConfig
        {
            Provider = "nvidia",
            Model = "meta/llama-3.3-70b-instruct",
            ReasoningEffort = "high",
        }), "reasoning_effort"));
        Assert.True(Has(Body(new LlmConfig
        {
            Provider = "nvidia",
            Model = "deepseek-ai/deepseek-v3",
            ReasoningEffort = "high",
        }), "reasoning_effort"));
    }

    [Fact]
    public void AutoAndDisabledEffortAreNeverSent()
    {
        Assert.False(Has(Body(new LlmConfig { Provider = "deepseek", ReasoningEffort = "auto" }), "reasoning_effort"));
        Assert.False(Has(Body(new LlmConfig { Provider = "deepseek", ReasoningEffort = "disabled" }), "reasoning_effort"));
    }

    [Fact]
    public void GlobalEffortFillsInOnlyWhenConfigLeavesItEmpty()
    {
        JsonElement filled = Body(new LlmConfig { Provider = "deepseek", ReasoningEffort = "" }, globalEffort: "medium");
        Assert.Equal("medium", Text(filled, "reasoning_effort"));

        JsonElement neutral = Body(new LlmConfig { Provider = "deepseek", ReasoningEffort = "" }, globalEffort: "disabled");
        Assert.False(Has(neutral, "reasoning_effort"));
    }

    [Fact]
    public void TemperatureIsSkippedForReasoningModels()
    {
        JsonElement body = Body(new LlmConfig { Provider = "deepseek", ReasoningEffort = "high" });
        Assert.False(Has(body, "temperature"));
    }

    [Fact]
    public void ToolRoleAndAssistantToolCallsRoundTrip()
    {
        JsonElement body = Body(
            new LlmConfig(),
            new[]
            {
                new ChatMessage("user", "播放周杰伦"),
                new ChatMessage("assistant", "", new[]
                {
                    new ToolCall("call_1", "function", "search_song", """{"q":"周杰伦"}"""),
                }),
                new ChatMessage("tool", """{"hits":3}""", ToolCallId: "call_1"),
            });

        JsonElement messages = body.GetProperty("messages");
        Assert.Equal(3, messages.GetArrayLength());
        JsonElement assistant = messages[1];
        JsonElement call = assistant.GetProperty("tool_calls")[0];
        Assert.Equal("call_1", Text(call, "id"));
        Assert.Equal("function", Text(call, "type"));
        Assert.Equal("search_song", Text(call.GetProperty("function"), "name"));
        JsonElement toolMessage = messages[2];
        Assert.Equal("call_1", Text(toolMessage, "tool_call_id"));
        Assert.Equal("tool", Text(toolMessage, "role"));
    }

    [Fact]
    public void ToolDefinitionsSerializeAsJsonSchema()
    {
        var tools = new[]
        {
            new ToolDefinition(
                "play_song",
                "播放指定歌曲",
                new Dictionary<string, ToolParamSchema>
                {
                    ["title"] = new("string", "歌名"),
                    ["mode"] = new("string", EnumValues: new[] { "random", "order" }),
                },
                new[] { "title" }),
        };

        JsonElement body = Body(new LlmConfig(), tools: tools);
        JsonElement function = body.GetProperty("tools")[0].GetProperty("function");
        Assert.Equal("play_song", Text(function, "name"));
        JsonElement parameters = function.GetProperty("parameters");
        Assert.Equal("object", Text(parameters, "type"));
        JsonElement properties = parameters.GetProperty("properties");
        Assert.Equal("歌名", Text(properties.GetProperty("title"), "description"));
        Assert.Equal("random", properties.GetProperty("mode").GetProperty("enum")[0].GetString());
        Assert.Equal("title", parameters.GetProperty("required")[0].GetString());
    }

    [Fact]
    public void StreamFlagAndNonAsciiAreSentVerbatim()
    {
        string json = ChatRequestBuilder.BuildRequestBody(
            new[] { new ChatMessage("user", "夜曲") }, null, new LlmConfig(), stream: true);

        Assert.Contains("\"stream\":true", json);
        Assert.Contains("夜曲", json); // 中文不转义（与 Kotlin/JS 序列化一致）
    }

    // ---------- 响应解析 ----------

    [Fact]
    public void ParseResponseReadsMessageAndToolCalls()
    {
        const string body = """
            {"choices":[{"message":{"content":"好的","reasoning_content":"想了想",
              "tool_calls":[{"id":"c1","type":"function","function":{"name":"play","arguments":"{}"}}]},
              "finish_reason":"tool_calls"}]}
            """;

        LlmResponse response = OpenAiResponseParser.ParseResponse(body);

        Assert.Equal("好的", response.Content);
        Assert.Equal("想了想", response.ReasoningContent);
        Assert.Equal("tool_calls", response.FinishReason);
        ToolCall call = Assert.Single(response.ToolCallsOrEmpty);
        Assert.Equal("c1", call.Id);
        Assert.Equal("play", call.Name);
    }

    [Fact]
    public void ParseResponseDegradesToEmpty()
    {
        Assert.Equal("", OpenAiResponseParser.ParseResponse(null).Content);
        Assert.Equal("", OpenAiResponseParser.ParseResponse("<html>502</html>").Content);
        Assert.Equal("", OpenAiResponseParser.ParseResponse("""{"choices":[]}""").Content);
    }

    [Fact]
    public void ParseModelsOnlyReadsDataIds()
    {
        IReadOnlyList<string> models = OpenAiResponseParser.ParseModels(
            """{"data":[{"id":"a"},{"id":"b"},{"id":null},{"nope":1}]}""");

        Assert.Equal(new[] { "a", "b" }, models);
        Assert.Empty(OpenAiResponseParser.ParseModels("<html>502</html>"));
        Assert.Empty(OpenAiResponseParser.ParseModels("""{"error":"nope"}"""));
    }

    [Fact]
    public void ParseErrorMessageReadsErrorField()
    {
        Assert.Equal("没权限", OpenAiResponseParser.ParseErrorMessage("""{"error":{"message":"没权限"}}"""));
        Assert.Null(OpenAiResponseParser.ParseErrorMessage("<html>502</html>"));
    }
}
