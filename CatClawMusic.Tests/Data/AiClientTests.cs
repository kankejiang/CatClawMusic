using System.Net;
using System.Net.Http;
using System.Text;
using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.AI;
using CatClawMusic.Data.AI;
using Xunit;

namespace CatClawMusic.Tests.Data;

/// <summary>
/// OpenAI-compatible 客户端：请求 URL/请求体/鉴权头、SSE 流式聚合、错误收敛、备用模型链、模型目录。
/// 全部走本地 HttpMessageHandler，不联网。
/// </summary>
public sealed class AiClientTests
{
    private static LlmConfig Config(string apiUrl = "https://api.deepseek.com/v1", string apiKey = "k",
        string model = "deepseek-v4-flash") => new()
    {
        Name = "主",
        Provider = "deepseek",
        ApiUrl = apiUrl,
        ApiKey = apiKey,
        Model = model,
    };

    private static readonly ChatMessage[] OneUser = { new("user", "你好") };

    private sealed record Captured(string Url, string Body, string? Authorization, bool HasOpenCodeSession);

    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, string, HttpResponseMessage> _respond;

        public StubHandler(Func<HttpRequestMessage, string, HttpResponseMessage> respond) => _respond = respond;

        public List<Captured> Requests { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            string body = request.Content is null
                ? ""
                : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add(new Captured(
                request.RequestUri!.AbsoluteUri,
                body,
                request.Headers.Authorization?.Parameter,
                request.Headers.TryGetValues("x-opencode-session", out _)));
            return _respond(request, body);
        }
    }

    private static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static HttpResponseMessage Sse(string payload, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(payload, Encoding.UTF8, "text/event-stream") };

    private const string SseBody = """
        data: {"choices":[{"delta":{"content":"你"}}]}

        data: {"choices":[{"delta":{"content":"好"},"finish_reason":"stop"}]}

        data: [DONE]

        """;

    // ---------- 非流式 ----------

    [Fact]
    public async Task ChatAsyncSendsAlignedRequestAndParsesResponse()
    {
        var handler = new StubHandler((_, _) => Json(
            """{"choices":[{"message":{"content":"你好呀"},"finish_reason":"stop"}]}"""));
        using var client = new OpenAiCompatibleClient(new HttpClient(handler));

        LlmResponse response = await client.ChatAsync(Config(), OneUser);

        Assert.Equal("你好呀", response.Content);
        Captured request = Assert.Single(handler.Requests);
        Assert.Equal("https://api.deepseek.com/v1/chat/completions", request.Url);
        Assert.Equal("k", request.Authorization);
        Assert.Contains("\"model\":\"deepseek-v4-flash\"", request.Body);
        Assert.Contains("你好", request.Body);
        Assert.DoesNotContain("\"stream\":true", request.Body);
    }

    [Fact]
    public async Task ChatAsyncSendsOpenCodeSessionHeaderOnlyForThatProvider()
    {
        var handler = new StubHandler((_, _) => Json("""{"choices":[{"message":{"content":"ok"}}]}"""));
        using var client = new OpenAiCompatibleClient(new HttpClient(handler));

        await client.ChatAsync(Config() with { Provider = "opencodego" }, OneUser);
        await client.ChatAsync(Config(), OneUser);

        Assert.True(handler.Requests[0].HasOpenCodeSession);
        Assert.False(handler.Requests[1].HasOpenCodeSession);
    }

    // ---------- 流式 ----------

    [Fact]
    public async Task ChatAsyncStreamsDeltasAndAggregates()
    {
        var handler = new StubHandler((_, _) => Sse(SseBody));
        using var client = new OpenAiCompatibleClient(new HttpClient(handler));
        var deltas = new List<LlmStreamDelta>();

        LlmResponse response = await client.ChatAsync(Config(), OneUser, onDelta: deltas.Add);

        Assert.Equal("你好", response.Content);
        Assert.Equal("stop", response.FinishReason);
        Assert.Equal("你", deltas[0].Content);
        Assert.Equal("好", deltas[1].Content);
        Assert.Contains("\"stream\":true", Assert.Single(handler.Requests).Body);
    }

    [Fact]
    public async Task ChatAsyncStreamsAccumulateToolCallFragments()
    {
        const string payload = """
            data: {"choices":[{"delta":{"tool_calls":[{"index":0,"id":"c1","type":"function","function":{"name":"play","arguments":"{\"id\":"}}]}}]}

            data: {"choices":[{"delta":{"tool_calls":[{"index":0,"function":{"arguments":"7}"}}]}}]}

            data: [DONE]

            """;
        var handler = new StubHandler((_, _) => Sse(payload));
        using var client = new OpenAiCompatibleClient(new HttpClient(handler));

        LlmResponse response = await client.ChatAsync(Config(), OneUser, onDelta: _ => { });

        ToolCall call = Assert.Single(response.ToolCallsOrEmpty);
        Assert.Equal("c1", call.Id);
        Assert.Equal("play", call.Name);
        Assert.Equal("""{"id":7}""", call.Arguments);
    }

    [Fact]
    public async Task ChatAsyncFallsBackToJsonBodyWhenServerIgnoresStream()
    {
        var handler = new StubHandler((_, _) => Json(
            """{"choices":[{"message":{"content":"整段 JSON"},"finish_reason":"stop"}]}"""));
        using var client = new OpenAiCompatibleClient(new HttpClient(handler));

        LlmResponse response = await client.ChatAsync(Config(), OneUser, onDelta: _ => { });

        Assert.Equal("整段 JSON", response.Content);
    }

    // ---------- 错误与备用链 ----------

    [Fact]
    public async Task MissingCredentialsFailFastWithoutTouchingNetwork()
    {
        var handler = new StubHandler((_, _) => Json("{}"));
        using var client = new OpenAiCompatibleClient(new HttpClient(handler));

        AiApiException error = await Assert.ThrowsAsync<AiApiException>(
            () => client.ChatAsync(Config(apiKey: ""), OneUser));

        Assert.Contains("未配置", error.Message);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task HttpErrorCarriesTruncatedBody()
    {
        var handler = new StubHandler((_, _) => Json(new string('x', 900), HttpStatusCode.BadRequest));
        using var client = new OpenAiCompatibleClient(new HttpClient(handler));

        AiApiException error = await Assert.ThrowsAsync<AiApiException>(() => client.ChatAsync(Config(), OneUser));

        Assert.Contains("(400)", error.Message);
        Assert.True(error.Message.Length < 700, "错误体应被截断");
    }

    [Fact]
    public async Task FallbackModelIsTriedAndUsed()
    {
        var handler = new StubHandler((request, _) => request.RequestUri!.Host == "a.example"
            ? Json("primary boom", HttpStatusCode.InternalServerError)
            : Json("""{"choices":[{"message":{"content":"来自备用"}}]}"""));
        using var client = new OpenAiCompatibleClient(new HttpClient(handler));
        var fallbacks = new[]
        {
            Config(apiUrl: "https://b.example/v1", model: "backup") with { Name = "备", FallbackEnabled = true },
        };

        LlmResponse response = await client.ChatAsync(Config(apiUrl: "https://a.example/v1"), OneUser, fallbacks: fallbacks);

        Assert.Equal("来自备用", response.Content);
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task AllFallbacksFailingNamesBothTiers()
    {
        var handler = new StubHandler((_, _) => Json("down", HttpStatusCode.ServiceUnavailable));
        using var client = new OpenAiCompatibleClient(new HttpClient(handler));
        var fallbacks = new[]
        {
            Config(apiUrl: "https://b.example/v1") with { Name = "备", FallbackEnabled = true },
        };

        AiApiException error = await Assert.ThrowsAsync<AiApiException>(
            () => client.ChatAsync(Config(apiUrl: "https://a.example/v1"), OneUser, fallbacks: fallbacks));

        Assert.Contains("主模型", error.Message);
        Assert.Contains("1 个备用模型", error.Message);
    }

    // ---------- 辅助接口 ----------

    [Fact]
    public async Task TestConnectionReportsStatusAndSkipsBlankUrl()
    {
        var handler = new StubHandler((_, _) => Json("""{"choices":[{"message":{"content":"pong"}}]}"""));
        using var client = new OpenAiCompatibleClient(new HttpClient(handler));

        Assert.True(await client.TestConnectionAsync(Config()));
        Assert.Contains("\"max_tokens\":1", Assert.Single(handler.Requests).Body);

        var failing = new StubHandler((_, _) => Json("nope", HttpStatusCode.Unauthorized));
        using var failingClient = new OpenAiCompatibleClient(new HttpClient(failing));
        Assert.False(await failingClient.TestConnectionAsync(Config()));

        Assert.False(await client.TestConnectionAsync(Config() with { ApiUrl = "" }));
        Assert.Single(handler.Requests); // 空地址不再发请求
    }

    [Fact]
    public async Task ListModelsReadsIdsAndDegradesToEmpty()
    {
        var handler = new StubHandler((_, _) => Json("""{"data":[{"id":"mock-a"},{"id":"mock-b"},{"id":null}]}"""));
        using var client = new OpenAiCompatibleClient(new HttpClient(handler));

        IReadOnlyList<string> models = await client.ListModelsAsync(Config());
        Assert.Equal(new[] { "mock-a", "mock-b" }, models);
        Assert.Equal("https://api.deepseek.com/v1/models", Assert.Single(handler.Requests).Url);
        Assert.Equal("k", handler.Requests[0].Authorization);

        var failing = new StubHandler((_, _) => Json("nope", HttpStatusCode.NotFound));
        using var failingClient = new OpenAiCompatibleClient(new HttpClient(failing));
        Assert.Empty(await failingClient.ListModelsAsync(Config()));

        var html = new StubHandler((_, _) => Json("<html>502</html>"));
        using var htmlClient = new OpenAiCompatibleClient(new HttpClient(html));
        Assert.Empty(await htmlClient.ListModelsAsync(Config()));
    }

    // ---------- IAiChatService（简易聊天页，不抛异常） ----------

    [Fact]
    public async Task SimpleSendReturnsResultObject()
    {
        var handler = new StubHandler((_, _) => Json(
            """{"choices":[{"message":{"content":"  你好呀  "}}]}"""));
        using var client = new OpenAiCompatibleClient(new HttpClient(handler));

        AiChatResult result = await client.SendAsync(
            "https://api.openai.com/v1", "sk-test", "gpt-4o-mini",
            new[] { new AiMessage(AiMessageRole.System, "人设"), new AiMessage(AiMessageRole.User, "在吗") });

        Assert.True(result.Ok);
        Assert.Equal("你好呀", result.Text);
        Captured request = Assert.Single(handler.Requests);
        Assert.Equal("https://api.openai.com/v1/chat/completions", request.Url);
        Assert.Equal("sk-test", request.Authorization);
        Assert.Contains("\"role\":\"system\"", request.Body);
    }

    [Fact]
    public async Task SimpleSendConvergesErrorsIntoResult()
    {
        var handler = new StubHandler((_, _) => Json("boom", HttpStatusCode.InternalServerError));
        using var client = new OpenAiCompatibleClient(new HttpClient(handler));

        AiChatResult failed = await client.SendAsync(
            "https://x/v1", "k", "m", new[] { new AiMessage(AiMessageRole.User, "hi") });
        Assert.False(failed.Ok);
        Assert.Contains("(500)", failed.Error!);

        AiChatResult blank = await client.SendAsync("", "k", "m",
            new[] { new AiMessage(AiMessageRole.User, "hi") });
        Assert.Equal("请先在设置里填写 AI 接口地址", blank.Error);

        AiChatResult noMessages = await client.SendAsync("https://x/v1", "k", "m", Array.Empty<AiMessage>());
        Assert.Equal("没有可发送的消息", noMessages.Error);
    }

    [Fact]
    public async Task SimpleSendAllowsEmptyApiKeyForLocalModels()
    {
        var handler = new StubHandler((_, _) => Json("""{"choices":[{"message":{"content":"本地"}}]}"""));
        using var client = new OpenAiCompatibleClient(new HttpClient(handler));

        AiChatResult result = await client.SendAsync(
            "http://127.0.0.1:8080/v1", "", "local-model",
            new[] { new AiMessage(AiMessageRole.User, "hi") });

        Assert.True(result.Ok);
        Assert.Null(Assert.Single(handler.Requests).Authorization);
    }

    [Fact]
    public async Task SimpleStreamForwardsDeltas()
    {
        var handler = new StubHandler((_, _) => Sse(SseBody));
        using var client = new OpenAiCompatibleClient(new HttpClient(handler));
        var deltas = new List<AiStreamDelta>();

        AiChatResult result = await client.StreamAsync(
            "https://x/v1", "k", "m",
            new[] { new AiMessage(AiMessageRole.User, "你") }, deltas.Add);

        Assert.True(result.Ok);
        Assert.Equal("你好", result.Text);
        Assert.Equal(new[] { "你", "好" }, deltas.Select(d => d.Content));
        Assert.Contains("\"stream\":true", Assert.Single(handler.Requests).Body);
    }

    [Fact]
    public async Task SimpleStreamConvergesEmptyResponse()
    {
        var handler = new StubHandler((_, _) => Sse("data: [DONE]\n\n"));
        using var client = new OpenAiCompatibleClient(new HttpClient(handler));

        AiChatResult result = await client.StreamAsync(
            "https://x/v1", "k", "m",
            new[] { new AiMessage(AiMessageRole.User, "hi") }, _ => { });

        Assert.False(result.Ok);
        Assert.Equal("AI 返回为空", result.Error);
    }
}
