namespace CatClawMusic.Core.AI;

public enum AiMessageRole
{
    System,
    User,
    Assistant,
}

public sealed record AiMessage(AiMessageRole Role, string Content)
{
    public string RoleText => Role switch
    {
        AiMessageRole.System => "system",
        AiMessageRole.Assistant => "assistant",
        _ => "user",
    };
}

public sealed record AiChatResult(bool Ok, string? Text, string? Error)
{
    public static AiChatResult Fail(string error) => new(false, null, error);
}

/// <summary>OpenAI-compatible 对话客户端；端点、Key、模型由设置页传入，Data 层不持久化密钥。</summary>
public interface IAiChatService
{
    Task<AiChatResult> SendAsync(
        string endpoint,
        string apiKey,
        string model,
        IReadOnlyList<AiMessage> messages,
        CancellationToken ct = default);

    /// <summary>
    /// 流式对话（SSE）：<paramref name="onDelta"/> 逐段收到正文/推理增量，返回聚合后的完整结果。
    /// 默认实现退回 <see cref="SendAsync"/> 并把整段正文作为一次增量回调，
    /// 这样只实现非流式的测试替身也不会编译不过；Data 层的真实客户端会覆盖为真正的 SSE。
    /// </summary>
    async Task<AiChatResult> StreamAsync(
        string endpoint,
        string apiKey,
        string model,
        IReadOnlyList<AiMessage> messages,
        Action<AiStreamDelta>? onDelta,
        CancellationToken ct = default)
    {
        AiChatResult result = await SendAsync(endpoint, apiKey, model, messages, ct).ConfigureAwait(false);
        if (result.Ok && !string.IsNullOrEmpty(result.Text))
        {
            onDelta?.Invoke(new AiStreamDelta(result.Text));
        }
        return result;
    }
}
