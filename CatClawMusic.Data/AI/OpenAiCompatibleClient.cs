using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.AI;

namespace CatClawMusic.Data.AI;

/// <summary>
/// OpenAI-compatible Chat Completions 客户端，同时服务两条链路：
/// ① <see cref="IAiChatService"/>（WinUI 简易聊天页）：给定端点/Key/模型，非流式 + 流式，失败返回结果对象；
/// ② <see cref="IAiChatClient"/>（Agent 子系统）：带工具定义、推理力度、备用模型链，失败抛 <see cref="AiApiException"/>。
///
/// 兼容 OpenAI、DeepSeek、Moonshot、智谱、OneAPI 等 <c>/chat/completions</c> 端点；
/// 端点拼接与请求体构造在 Core <see cref="ChatRequestBuilder"/>，响应/SSE 解析在 Core
/// <see cref="OpenAiResponseParser"/> 与 <see cref="SseStreamParser"/>，这里只做 HTTP 与收敛。
/// </summary>
public sealed class OpenAiCompatibleClient : IAiChatService, IAiChatClient, IDisposable
{
    /// <summary>非流式请求的超时（沿用旧 Windows 客户端的 60s）。</summary>
    public static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(60);

    /// <summary>流式请求的总预算：Agent 工具循环 + 长回答需要更久。</summary>
    public static readonly TimeSpan StreamTimeout = TimeSpan.FromMinutes(10);

    /// <summary>错误体截断长度（对齐 Android 的 500）。</summary>
    private const int ErrorPreviewLength = 500;

    /// <summary>OpenCode Go 强制要的会话头：进程内稳定、随机（同 Android）。</summary>
    private static readonly string OpenCodeSessionId = Guid.NewGuid().ToString();

    private readonly HttpClient _http;
    private readonly bool _ownsHttp;

    public OpenAiCompatibleClient(HttpClient? http = null)
    {
        _ownsHttp = http is null;
        // 超时由每次请求的 linked CTS 负责，HttpClient 自身不设上限（否则会截断流式长回答）。
        _http = http ?? new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
    }

    // ────────────────────────── IAiChatService（简易聊天页） ──────────────────────────

    public async Task<AiChatResult> SendAsync(
        string endpoint,
        string apiKey,
        string model,
        IReadOnlyList<AiMessage> messages,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(endpoint)) return AiChatResult.Fail("请先在设置里填写 AI 接口地址");
        if (messages.Count == 0) return AiChatResult.Fail("没有可发送的消息");

        LlmConfig config = SimpleConfig(endpoint, apiKey, model);
        var chatMessages = messages
            .Select(message => new ChatMessage(message.RoleText, message.Content))
            .ToList();

        try
        {
            LlmResponse response = await CallAsync(config, chatMessages, null, null, ct).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(response.Content)) return AiChatResult.Fail("AI 返回为空");
            return new AiChatResult(true, response.Content.Trim(), null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return AiChatResult.Fail(ex is AiApiException ? ex.Message : "AI 请求失败：" + ex.Message);
        }
    }

    public async Task<AiChatResult> StreamAsync(
        string endpoint,
        string apiKey,
        string model,
        IReadOnlyList<AiMessage> messages,
        Action<AiStreamDelta>? onDelta,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(endpoint)) return AiChatResult.Fail("请先在设置里填写 AI 接口地址");
        if (messages.Count == 0) return AiChatResult.Fail("没有可发送的消息");

        LlmConfig config = SimpleConfig(endpoint, apiKey, model);
        var chatMessages = messages
            .Select(message => new ChatMessage(message.RoleText, message.Content))
            .ToList();
        Action<LlmStreamDelta>? deltaHandler = onDelta is null
            ? null
            : delta => onDelta(new AiStreamDelta(delta.Content, delta.ReasoningContent, delta.FinishReason));

        try
        {
            LlmResponse response = await CallAsync(config, chatMessages, null, deltaHandler, ct)
                .ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(response.Content) && !response.HasToolCalls)
                return AiChatResult.Fail("AI 返回为空");
            return new AiChatResult(true, response.Content.Trim(), null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return AiChatResult.Fail(ex is AiApiException ? ex.Message : "AI 请求失败：" + ex.Message);
        }
    }

    // ────────────────────────── IAiChatClient（Agent） ──────────────────────────

    public async Task<LlmResponse> ChatAsync(
        LlmConfig config,
        IReadOnlyList<ChatMessage> messages,
        IReadOnlyList<ToolDefinition>? tools = null,
        Action<LlmStreamDelta>? onDelta = null,
        IReadOnlyList<LlmConfig>? fallbacks = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(messages);

        // 对齐 Android：地址或密钥缺失时**不发请求**直接失败。
        if (string.IsNullOrWhiteSpace(config.ApiUrl))
            throw new AiApiException("AI 服务未配置，请先在设置中配置 API 信息");
        if (string.IsNullOrWhiteSpace(config.ApiKey))
            throw new AiApiException("AI 服务未配置，请先在设置中配置 API 信息");

        try
        {
            return await CallAsync(config, messages, tools, onDelta, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception primary)
        {
            List<LlmConfig> fallbackList = (fallbacks ?? Array.Empty<LlmConfig>())
                .Where(candidate => candidate.FallbackEnabled)
                .ToList();
            if (fallbackList.Count == 0) throw;

            Exception last = primary;
            foreach (LlmConfig fallback in fallbackList)
            {
                try
                {
                    return await CallAsync(fallback, messages, tools, onDelta, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception fallbackError)
                {
                    last = fallbackError;
                }
            }

            // 聚合抛出：只报主模型异常的话，上层无法确认备用是否真被试过。
            throw new AiApiException(
                $"主模型 {config.DisplayName()} 及 {fallbackList.Count} 个备用模型均调用失败，" +
                $"最后错误: {last.Message}");
        }
    }

    public async Task<bool> TestConnectionAsync(LlmConfig config, CancellationToken ct = default)
    {
        if (config is null || string.IsNullOrWhiteSpace(config.ApiUrl)) return false;
        try
        {
            LlmConfig probe = config with { MaxTokens = 1, MaxCompletionTokens = 0, Temperature = 0.0 };
            string url = ChatRequestBuilder.BuildChatUrl(probe.ApiUrl);
            string body = ChatRequestBuilder.BuildRequestBody(
                new[] { new ChatMessage("user", "ping") }, null, probe, stream: false);
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(RequestTimeout);
            using HttpResponseMessage response = await PostAsync(url, probe, body, stream: false, timeoutCts.Token)
                .ConfigureAwait(false);
            return response.IsSuccessStatusCode;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public async Task<IReadOnlyList<string>> ListModelsAsync(LlmConfig config, CancellationToken ct = default)
    {
        if (config is null || string.IsNullOrWhiteSpace(config.ApiUrl)) return Array.Empty<string>();
        try
        {
            string url = ChatRequestBuilder.BuildModelsUrl(config.ApiUrl);
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            AddHeaders(request, config, json: false);
            using HttpResponseMessage response = await _http.SendAsync(request, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return Array.Empty<string>();
            string body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            return OpenAiResponseParser.ParseModels(body);
        }
        catch (Exception)
        {
            return Array.Empty<string>();
        }
    }

    // ────────────────────────── HTTP 内核 ──────────────────────────

    /// <summary>一次请求（流式或非流式），失败抛 <see cref="AiApiException"/>。</summary>
    private async Task<LlmResponse> CallAsync(
        LlmConfig config,
        IReadOnlyList<ChatMessage> messages,
        IReadOnlyList<ToolDefinition>? tools,
        Action<LlmStreamDelta>? onDelta,
        CancellationToken ct)
    {
        bool streaming = onDelta is not null;
        string url = ChatRequestBuilder.BuildChatUrl(config.ApiUrl);
        string body = ChatRequestBuilder.BuildRequestBody(messages, tools, config, streaming);

        // 整条请求（含流式读体）共用一份超时预算：网关卡在响应体上时也要能超时退出。
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(streaming ? StreamTimeout : RequestTimeout);
        CancellationToken requestToken = timeoutCts.Token;

        try
        {
            using HttpResponseMessage response = await PostAsync(url, config, body, streaming, requestToken)
                .ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                string errorBody = await response.Content.ReadAsStringAsync(requestToken).ConfigureAwait(false);
                throw new AiApiException(
                    $"API 请求失败 ({(int)response.StatusCode}): {Preview(errorBody)}");
            }

            if (!streaming)
            {
                string responseBody = await response.Content.ReadAsStringAsync(requestToken).ConfigureAwait(false);
                return OpenAiResponseParser.ParseResponse(responseBody);
            }

            return await ReadStreamAsync(response, onDelta!, requestToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            throw new AiApiException("AI 请求超时");
        }
        catch (AiApiException)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            throw new AiApiException("AI 请求失败：" + ex.Message);
        }
    }

    /// <summary>逐行读 SSE；服务端没带 SSE 头时退回按普通 JSON 解析整段响应。</summary>
    private static async Task<LlmResponse> ReadStreamAsync(
        HttpResponseMessage response,
        Action<LlmStreamDelta> onDelta,
        CancellationToken ct)
    {
        var parser = new SseStreamParser();
        var raw = new StringBuilder();
        bool sawDataLine = false;

        await using Stream stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false);
        while (true)
        {
            string? line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
            if (line is null) break;

            raw.AppendLine(line);
            if (line.StartsWith("data:", StringComparison.Ordinal)) sawDataLine = true;

            LlmStreamDelta? delta = parser.FeedLine(line);
            if (delta is not null) onDelta(delta);
        }

        // 有些网关忽略 stream=true 直接回普通 JSON：没有任何 data: 行时按对象解一次。
        if (!sawDataLine)
        {
            LlmResponse fallback = OpenAiResponseParser.ParseResponse(raw.ToString());
            if (fallback.Content.Length > 0 || fallback.HasToolCalls) return fallback;
        }
        return parser.Result();
    }

    private async Task<HttpResponseMessage> PostAsync(
        string url,
        LlmConfig config,
        string body,
        bool stream,
        CancellationToken ct)
    {
        // 请求体在拿到响应头后已全部发出，request 可以立即释放；响应体流由 response 持有。
        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };
        AddHeaders(request, config, json: true);
        return await _http
            .SendAsync(
                request,
                stream ? HttpCompletionOption.ResponseHeadersRead : HttpCompletionOption.ResponseContentRead,
                ct)
            .ConfigureAwait(false);
    }

    private static void AddHeaders(HttpRequestMessage request, LlmConfig config, bool json)
    {
        if (!string.IsNullOrWhiteSpace(config.ApiKey))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", config.ApiKey.Trim());
        }
        if (json) request.Headers.TryAddWithoutValidation("Accept", "application/json");
        if (string.Equals(config.Provider, "opencodego", StringComparison.Ordinal))
        {
            request.Headers.TryAddWithoutValidation("x-opencode-session", OpenCodeSessionId);
        }
    }

    private static LlmConfig SimpleConfig(string endpoint, string apiKey, string model) => new()
    {
        ApiUrl = endpoint.Trim(),
        ApiKey = (apiKey ?? "").Trim(),
        Model = string.IsNullOrWhiteSpace(model) ? "gpt-4o-mini" : model.Trim(),
    };

    private static string Preview(string value) =>
        value.Length <= ErrorPreviewLength ? value.Trim() : value[..ErrorPreviewLength];

    /// <summary>兼容旧调用点的端点归一化（如设置页拼 URL）。</summary>
    public static string NormalizeEndpoint(string endpoint) => ChatRequestBuilder.BuildChatUrl(endpoint);

    public void Dispose()
    {
        if (_ownsHttp) _http.Dispose();
    }
}
