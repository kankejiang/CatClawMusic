namespace CatClawMusic.Core.AI;

/// <summary>
/// 对话历史的分段裁剪与配对修复，逐条对齐 Android <c>core/ai/Conversation.kt</c>
/// （其自身移植自 C# <c>AgentService</c> 的 BuildSegmentBounds / SanitizeToolMessagePairs / TrimConversationHistory）。
///
/// 为什么必须按「段」而不是按「条」裁：带 <c>tool_calls</c> 的 assistant 与它对应的 tool 消息是一对，
/// 拆开后 OpenAI 兼容端点会直接 400（<c>tool must be a response to a preceding message with tool_calls</c>
/// / <c>insufficient tool messages following tool_calls message</c>）。
/// 按条裁在短对话上看不出问题，跑到工具轮次多了才炸。
/// </summary>
public static class Conversation
{
    /// <summary>历史条数超过这个值才裁。</summary>
    public const int TrimThreshold = 24;

    /// <summary>裁完保留的非 system 段数上限（约 6~12 轮工具循环）。</summary>
    public const int KeepSegments = 12;

    /// <summary>发给 API 前的 token 预算；Agent 工具循环会累积大量 tool 消息，所以给到 32000。</summary>
    public const int TokenBudget = 32_000;

    /// <summary>请求级裁剪时至少保留的消息数，低于它就不再裁。</summary>
    public const int MinMessages = 3;

    /// <summary>
    /// 段边界（闭区间）。规则：
    /// ① 每条 system 单独成段，绝不与非 system 一起被裁；
    /// ② 带 tool_calls 的 assistant + 紧随其后且 id 属于它的那批 tool 消息合成一段；
    /// ③ user / 普通 assistant / 其他独立消息各自一段。
    /// </summary>
    public static IReadOnlyList<(int Start, int End)> SegmentBounds(IReadOnlyList<ChatMessage> messages)
    {
        ArgumentNullException.ThrowIfNull(messages);

        var bounds = new List<(int Start, int End)>(messages.Count);
        int i = 0;
        while (i < messages.Count)
        {
            ChatMessage message = messages[i];
            if (message.Role == "system")
            {
                bounds.Add((i, i));
                i++;
                continue;
            }

            if (message.Role == "assistant" && message.HasToolCalls)
            {
                var ids = new HashSet<string>(
                    message.ToolCallsOrEmpty.Select(call => call.Id),
                    StringComparer.Ordinal);
                int end = i;
                int j = i + 1;
                while (j < messages.Count &&
                       messages[j].Role == "tool" &&
                       !string.IsNullOrEmpty(messages[j].ToolCallId) &&
                       ids.Contains(messages[j].ToolCallId!))
                {
                    end = j;
                    j++;
                }
                bounds.Add((i, end));
                i = end + 1;
                continue;
            }

            bounds.Add((i, i));
            i++;
        }
        return bounds;
    }

    /// <summary>
    /// 修复配对一致性，原地改。两遍都**从后往前**删，避免删完索引错位。
    /// ① tool 消息：往前的最近一条非 tool 消息必须是带对应 id 的 assistant，否则删掉这条 tool；
    /// ② assistant(tool_calls)：后面紧挨的 tool 必须把每个 id 都应答齐，缺任何一个就把
    ///    这条 assistant 连同已挂在它后面的孤立 tool 一起删掉。
    /// </summary>
    public static void SanitizeToolMessagePairs(List<ChatMessage> messages)
    {
        ArgumentNullException.ThrowIfNull(messages);

        for (int i = messages.Count - 1; i >= 0; i--)
        {
            ChatMessage message = messages[i];
            if (message.Role != "tool" || string.IsNullOrEmpty(message.ToolCallId)) continue;

            bool matched = false;
            for (int j = i - 1; j >= 0; j--)
            {
                ChatMessage previous = messages[j];
                if (previous.Role == "tool") continue;
                if (previous.Role == "assistant" &&
                    previous.ToolCallsOrEmpty.Any(call => call.Id == message.ToolCallId))
                {
                    matched = true;
                }
                break; // 只看最近一条非 tool 的相邻消息
            }
            if (!matched) messages.RemoveAt(i);
        }

        for (int i = messages.Count - 1; i >= 0; i--)
        {
            ChatMessage message = messages[i];
            if (message.Role != "assistant" || !message.HasToolCalls) continue;

            var expected = new HashSet<string>(
                message.ToolCallsOrEmpty.Select(call => call.Id),
                StringComparer.Ordinal);
            var got = new HashSet<string>(StringComparer.Ordinal);
            int j = i + 1;
            while (j < messages.Count && messages[j].Role == "tool")
            {
                string? id = messages[j].ToolCallId;
                if (id is not null && expected.Contains(id)) got.Add(id);
                j++;
            }
            if (expected.Any(id => !got.Contains(id)))
            {
                for (int k = j - 1; k >= i; k--) messages.RemoveAt(k);
            }
        }
    }

    /// <summary>
    /// 历史裁剪：保留全部 system + 最近 <see cref="KeepSegments"/> 段，整段删所以不会拆散配对。
    /// 裁完再兜一次 <see cref="SanitizeToolMessagePairs"/>。
    /// </summary>
    public static void TrimConversation(List<ChatMessage> history)
    {
        ArgumentNullException.ThrowIfNull(history);
        if (history.Count <= TrimThreshold) return;

        var systemMessages = history.Where(m => m.Role == "system").ToList();
        var nonSystem = history.Where(m => m.Role != "system").ToList();
        IReadOnlyList<(int Start, int End)> bounds = SegmentBounds(nonSystem);
        int targetSegments = Math.Min(KeepSegments, bounds.Count);
        int keepFrom = Math.Max(0, bounds.Count - targetSegments);
        int startIndex = keepFrom < bounds.Count ? bounds[keepFrom].Start : 0;
        var recent = nonSystem.Count <= startIndex
            ? new List<ChatMessage>()
            : nonSystem.GetRange(startIndex, nonSystem.Count - startIndex);

        history.Clear();
        history.AddRange(systemMessages);
        history.AddRange(recent);
        SanitizeToolMessagePairs(history);
    }

    /// <summary>
    /// C# 的估算式，一个系数都不能改：每条 6、正文 len/2、每个调用 80 + 参数 len/2，末尾再 +1200。
    /// </summary>
    public static int EstimateTokens(IReadOnlyList<ChatMessage> messages)
    {
        ArgumentNullException.ThrowIfNull(messages);

        int total = 0;
        foreach (ChatMessage message in messages)
        {
            total += 6;
            if (message.Content.Length > 0) total += message.Content.Length / 2;
            foreach (ToolCall call in message.ToolCallsOrEmpty)
            {
                total += 80;
                if (call.Arguments.Length > 0) total += call.Arguments.Length / 2;
            }
        }
        return total + 1200;
    }

    /// <summary>
    /// 发给 API 前的请求级裁剪：在 <see cref="EstimateTokens"/> 超预算时，从头删第一个非 system 段，
    /// 直到不超或不足 <see cref="MinMessages"/> 条。返回的是**副本**，不动真实历史。
    /// </summary>
    public static IReadOnlyList<ChatMessage> BuildRequestMessages(IReadOnlyList<ChatMessage> history)
    {
        ArgumentNullException.ThrowIfNull(history);

        var messages = new List<ChatMessage>(history);
        IReadOnlyList<(int Start, int End)> bounds = SegmentBounds(messages);
        while (messages.Count > MinMessages && EstimateTokens(messages) > TokenBudget)
        {
            (int Start, int End) victim = default;
            bool found = false;
            foreach ((int start, int end) in bounds)
            {
                if (messages[start].Role == "system") continue;
                victim = (start, end);
                found = true;
                break;
            }
            if (!found) break;

            for (int i = victim.End; i >= victim.Start; i--) messages.RemoveAt(i);
            bounds = SegmentBounds(messages);
        }
        SanitizeToolMessagePairs(messages);
        return messages;
    }
}
