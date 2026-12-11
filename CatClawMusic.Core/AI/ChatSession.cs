using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Models;

namespace CatClawMusic.Core.AI;

/// <summary>
/// 聊天页的一条气泡。<see cref="Id"/> 为负数表示尚未落库的本会话消息（数据库自增 Id 从 1 开始，不会撞）。
/// 集合是**新→旧倒序**（index 0 = 最新），与 Android 全屏聊天页一致：向上翻更旧的历史就是尾部追加，
/// 已有项下标不动，不需要插入后修滚动位置。
/// </summary>
public sealed record ChatBubble(
    int Id,
    string Role,
    string Content = "",
    string Reasoning = "",
    IReadOnlyList<string>? Steps = null,
    bool Thinking = false,
    IReadOnlyList<Song>? Songs = null)
{
    public IReadOnlyList<string> StepList => Steps ?? Array.Empty<string>();

    public IReadOnlyList<Song> SongCards => Songs ?? Array.Empty<Song>();
}

/// <summary>
/// 聊天会话状态机，逐条对齐 Android <c>core/ai/ChatSession.kt</c>：
/// 分页、占位气泡、流式增量（正文/推理分区）、工具步骤折叠区、中断保留半句。
///
/// 逻辑与 UI 框架无关，所以放在 Core 并用委托注入（发送/本地命令/持久化/加载），
/// 真机不点也能在单测里跑完全部路径。
/// </summary>
public sealed class ChatSession
{
    public const int RecentPage = 30;
    public const int OlderPage = 20;
    public const string ThinkingStep = "💭 正在思考你的问题...";
    public const string Greeting = "Yuki 在这里喵，可以帮你找歌、放歌、建歌单。";
    public const string GreetingUnconfigured = "Yuki 在这里喵，不过 AI 还没配置，先去设置页完成配置吧。";

    public const string NotConfiguredHint =
        "AI 还没有配置好喵，先到“设置 > AI 设置”里填一下模型信息吧。\n\n" +
        "不过基础的播放控制我可以直接帮你：暂停 / 播放 / 下一首 / 上一首 / 停止 / 当前歌曲 / 调音量。";

    private readonly Func<string, Action<ChatMessage>?, CancellationToken, Task<ChatMessage>> _agentSend;
    private readonly Func<string, CancellationToken, Task<ChatMessage?>> _localCommand;
    private readonly Func<bool> _isConfigured;
    private readonly Func<string, string, CancellationToken, Task> _persist;
    private readonly Func<int, CancellationToken, Task> _deleteNewest;
    private readonly Func<int, CancellationToken, Task<IReadOnlyList<ConversationMessage>>> _loadRecent;
    private readonly Func<long, int, CancellationToken, Task<IReadOnlyList<ConversationMessage>>> _loadOlder;

    private readonly List<ChatBubble> _messages = new();
    private readonly HashSet<int> _persistedIds = new();
    private int _localId;
    private bool _loaded;
    private bool _loadingMore;

    public ChatSession(
        Func<string, Action<ChatMessage>?, CancellationToken, Task<ChatMessage>> agentSend,
        Func<string, CancellationToken, Task<ChatMessage?>>? localCommand = null,
        Func<bool>? isConfigured = null,
        Func<string, string, CancellationToken, Task>? persist = null,
        Func<int, CancellationToken, Task<IReadOnlyList<ConversationMessage>>>? loadRecent = null,
        Func<long, int, CancellationToken, Task<IReadOnlyList<ConversationMessage>>>? loadOlder = null,
        Func<int, CancellationToken, Task>? deleteNewest = null)
    {
        _agentSend = agentSend ?? throw new ArgumentNullException(nameof(agentSend));
        _localCommand = localCommand ?? ((_, _) => Task.FromResult<ChatMessage?>(null));
        _isConfigured = isConfigured ?? (() => true);
        _persist = persist ?? ((_, _, _) => Task.CompletedTask);
        _deleteNewest = deleteNewest ?? ((_, _) => Task.CompletedTask);
        _loadRecent = loadRecent ?? ((_, _) => Task.FromResult<IReadOnlyList<ConversationMessage>>(Array.Empty<ConversationMessage>()));
        _loadOlder = loadOlder ?? ((_, _, _) => Task.FromResult<IReadOnlyList<ConversationMessage>>(Array.Empty<ConversationMessage>()));
    }

    /// <summary>新→旧的可见列表（index 0 = 最新）。</summary>
    public IReadOnlyList<ChatBubble> Messages => _messages;

    public bool Thinking { get; private set; }

    public long OldestLoadedId { get; private set; }

    public bool HasMoreHistory { get; private set; }

    /// <summary>列表变化通知；接 WinUI 时由 VM 转成 ObservableCollection 刷新或直接通知绑定。</summary>
    public event Action? Changed;

    /// <summary>进入聊天模式：首次加载最近一页历史。重复调用只在真空列表时补一次。</summary>
    public async Task OpenAsync(CancellationToken ct = default)
    {
        if (_loaded) return;
        _loaded = true;

        IReadOnlyList<ConversationMessage> records;
        try
        {
            records = await _loadRecent(RecentPage, ct).ConfigureAwait(false);
        }
        catch (Exception)
        {
            records = Array.Empty<ConversationMessage>();
        }

        if (records.Count == 0)
        {
            _messages.Clear();
            _messages.Add(new ChatBubble(
                NextLocalId(),
                "assistant",
                Content: _isConfigured() ? Greeting : GreetingUnconfigured));
            OldestLoadedId = 0;
            HasMoreHistory = false;
            Notify();
            return;
        }

        // 存储层返回旧→新；反转成 index 0 = 最新。
        _messages.Clear();
        for (int i = records.Count - 1; i >= 0; i--)
        {
            ConversationMessage record = records[i];
            _messages.Add(new ChatBubble((int)record.Id, record.Role, record.Content));
        }
        OldestLoadedId = records[0].Id;
        // 取满一页即认为还有更多，省掉一次全表 COUNT。
        HasMoreHistory = records.Count == RecentPage;
        Notify();
    }

    /// <summary>翻到列表末端时加载更旧的一页，追加到尾部（视觉上出现在上方）。</summary>
    public async Task LoadMoreAsync(CancellationToken ct = default)
    {
        if (_loadingMore || !HasMoreHistory || OldestLoadedId <= 0) return;
        _loadingMore = true;
        try
        {
            IReadOnlyList<ConversationMessage> older;
            try
            {
                older = await _loadOlder(OldestLoadedId, OlderPage, ct).ConfigureAwait(false);
            }
            catch (Exception)
            {
                older = Array.Empty<ConversationMessage>();
            }

            if (older.Count == 0)
            {
                HasMoreHistory = false;
                return;
            }

            for (int i = older.Count - 1; i >= 0; i--)
            {
                ConversationMessage record = older[i];
                _messages.Add(new ChatBubble((int)record.Id, record.Role, record.Content));
            }
            OldestLoadedId = older[0].Id;
            HasMoreHistory = older.Count == OlderPage;
        }
        finally
        {
            _loadingMore = false;
            Notify();
        }
    }

    /// <summary>发送一条用户消息并走 Agent；输入框文本由 UI 侧持有，会话层不复制一份。</summary>
    public async Task SendAsync(string text, CancellationToken ct = default)
    {
        string userMessage = (text ?? "").Trim();
        if (userMessage.Length == 0) return;
        _loaded = true;

        int userId = NextLocalId();
        Add(new ChatBubble(userId, "user", Content: userMessage));
        await PersistSafeAsync("user", userMessage, ct).ConfigureAwait(false);
        _persistedIds.Add(userId);

        if (!_isConfigured())
        {
            ChatMessage? reply = null;
            try
            {
                reply = await _localCommand(userMessage, ct).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // 本地命令失败按「未配置」提示处理
            }
            string content = reply is { Content.Length: > 0 } ? reply.Content : NotConfiguredHint;
            int assistantId = NextLocalId();
            Add(new ChatBubble(assistantId, "assistant", Content: content, Songs: reply?.Songs));
            await PersistSafeAsync("assistant", content, ct).ConfigureAwait(false);
            _persistedIds.Add(assistantId);
            return;
        }

        int id = NextLocalId();
        Add(new ChatBubble(id, "assistant", Thinking: true, Steps: new[] { ThinkingStep }));
        Thinking = true;
        Notify();

        var toolNames = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            ChatMessage response = await _agentSend(
                userMessage,
                partial => OnPartial(id, partial, toolNames),
                ct).ConfigureAwait(false);

            string content = BuildAssistantMessage(response);
            Replace(id, bubble => bubble with
            {
                Content = content,
                Reasoning = string.IsNullOrEmpty(response.ReasoningContent) ? bubble.Reasoning : response.ReasoningContent!,
                Songs = response.Songs,
                Thinking = false,
                Steps = DropThinkingPlaceholder(bubble.StepList),
            });
            if (await PersistSafeAsync("assistant", content, ct).ConfigureAwait(false)) _persistedIds.Add(id);
        }
        catch (OperationCanceledException)
        {
            // 用户点「停止」：半句也是有效回复，保留并标注。
            Replace(id, bubble => bubble with
            {
                Content = bubble.Content.Length > 0
                    ? bubble.Content + "\n\n（已停止回复）"
                    : "已停止回复喵。",
                Thinking = false,
                Steps = DropThinkingPlaceholder(bubble.StepList),
            });
            if (await PersistSafeAsync("assistant", CurrentContent(id, "已停止回复喵。"), CancellationToken.None)
                .ConfigureAwait(false)) _persistedIds.Add(id);
        }
        catch (Exception error)
        {
            Replace(id, bubble => bubble with
            {
                Content = "出错了喵：" + (error.Message ?? error.GetType().Name),
                Thinking = false,
                Steps = DropThinkingPlaceholder(bubble.StepList),
            });
            if (await PersistSafeAsync("assistant", CurrentContent(id, "出错了喵。"), ct).ConfigureAwait(false)) _persistedIds.Add(id);
        }
        finally
        {
            Thinking = false;
            Notify();
        }
    }

    /// <summary>
    /// 重新生成最后一条回复：删掉最新一轮「user + assistant」气泡与落库行，再用同一条用户消息重发。
    /// 没有用户消息（只有问候语）时什么也不做。
    /// </summary>
    public async Task RetryLastAsync(CancellationToken ct = default)
    {
        int userIndex = -1;
        for (int i = 0; i < _messages.Count; i++)
        {
            if (_messages[i].Role == "user")
            {
                userIndex = i;
                break;
            }
        }
        if (userIndex < 0) return;

        string userMessage = _messages[userIndex].Content;
        int persisted = 0;
        for (int i = 0; i <= userIndex; i++)
        {
            int bubbleId = _messages[i].Id;
            if (bubbleId > 0 || _persistedIds.Contains(bubbleId)) persisted++;
            _persistedIds.Remove(bubbleId);
        }

        _messages.RemoveRange(0, userIndex + 1);
        Notify();

        if (persisted > 0)
        {
            try
            {
                await _deleteNewest(persisted, ct).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // 历史清理失败不影响重新生成本身。
            }
        }

        await SendAsync(userMessage, ct).ConfigureAwait(false);
    }

    /// <summary>Agent 中段回调：工具步骤进折叠区，正文/推理增量进气泡本身。</summary>
    private void OnPartial(int id, ChatMessage partial, Dictionary<string, string> toolNames)
    {
        if (partial.Role == "assistant" && partial.HasToolCalls)
        {
            foreach (ToolCall call in partial.ToolCallsOrEmpty) toolNames[call.Id] = call.Name;
            string names = string.Join(", ", partial.ToolCallsOrEmpty.Select(call => call.Name.Length == 0 ? "?" : call.Name));
            Replace(id, bubble => bubble with
            {
                Steps = DropThinkingPlaceholder(bubble.StepList).Append("🔧 调用工具: " + names).ToList(),
            });
            return;
        }

        if (partial.Role == "tool")
        {
            if (!toolNames.TryGetValue(partial.ToolCallId ?? "", out string? name)) return;
            Replace(id, bubble => bubble with
            {
                Steps = bubble.StepList.Append("✅ " + name + " 完成").ToList(),
            });
            return;
        }

        string reasoningDelta = partial.ReasoningContent ?? "";
        if (partial.Role == "assistant" && reasoningDelta.Length > 0)
        {
            Replace(id, bubble => bubble with
            {
                Reasoning = bubble.Reasoning + reasoningDelta,
                Steps = DropThinkingPlaceholder(bubble.StepList),
            });
            return;
        }

        if (partial.Role == "assistant" && partial.Content.Length > 0)
        {
            Replace(id, bubble => bubble with { Content = bubble.Content + partial.Content });
        }
    }

    private async Task<bool> PersistSafeAsync(string role, string content, CancellationToken ct)
    {
        try
        {
            await _persist(role, content, ct).ConfigureAwait(false);
            return true;
        }
        catch (Exception)
        {
            // 落库失败不打断聊天
            return false;
        }
    }

    private int NextLocalId() => --_localId;

    private void Add(ChatBubble bubble)
    {
        // 新消息插到 index 0（列表新→旧）。
        _messages.Insert(0, bubble);
        Notify();
    }

    private void Replace(int id, Func<ChatBubble, ChatBubble> transform)
    {
        for (int i = 0; i < _messages.Count; i++)
        {
            if (_messages[i].Id != id) continue;
            _messages[i] = transform(_messages[i]);
            Notify();
            return;
        }
    }

    private string CurrentContent(int id, string fallback) =>
        _messages.FirstOrDefault(bubble => bubble.Id == id)?.Content ?? fallback;

    private void Notify() => Changed?.Invoke();

    private static string BuildAssistantMessage(ChatMessage response) =>
        response.Content.Length > 0
            ? response.Content
            : response.SongCards.Count > 0
                ? $"帮你找到 {response.SongCards.Count} 首相关歌曲喵。"
                : "处理完成喵。";

    private static IReadOnlyList<string> DropThinkingPlaceholder(IReadOnlyList<string> steps) =>
        steps.Count > 0 && steps[0].StartsWith("💭", StringComparison.Ordinal)
            ? steps.Skip(1).ToList()
            : steps;
}
