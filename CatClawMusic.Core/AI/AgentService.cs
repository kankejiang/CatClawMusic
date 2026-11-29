using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Models;

namespace CatClawMusic.Core.AI;

/// <summary>
/// Agent 主循环，逐条对齐 Android <c>core/ai/AgentService.kt</c>（其自身移植自 C# <c>AgentService.SendMessageAsync</c>）。
///
/// 三处行为是踩过坑才定下来的，别在「顺手优化」时改掉：
/// ① **死循环检测**：同一工具 + 完全相同参数连续 3 次就中断（抓反爬页面反复失败这类无效重试会白烧轮次）；
/// ② **只读工具并行、写/控制类串行**：网络等待重叠提速，但状态变更必须保序；
/// ③ **tool 消息按调用顺序回填**，不是按完成顺序，否则模型看到的配对会错乱。
///
/// 依赖全部以委托注入，因此用脚本化的假 chat 就能把循环（死循环、轮数上限、并行序）跑在单测里。
/// </summary>
public sealed class AgentService
{
    /// <summary>一轮 chat/completions 调用（可带流式增量）。</summary>
    public delegate Task<LlmResponse> ChatDelegate(
        IReadOnlyList<ChatMessage> messages,
        IReadOnlyList<ToolDefinition>? tools,
        Action<LlmStreamDelta>? onDelta,
        CancellationToken ct);

    private const int DeadLoopRepeats = 3;
    private const int PersonalityMax = 2000;
    private const int MemoryLines = 15;
    private const int MemoryMax = 300;
    private const int LibraryMax = 600;
    private const int ResultMaxLines = 400;
    private const int ResultMaxBytes = 24_000;

    /// <summary>搜索动词按长度降序，先匹长的（「搜一下」不该被「搜」截断成剩余「一下」）。</summary>
    private static readonly string[] SearchVerbs =
    {
        "搜一下", "查找", "找一下", "我想听", "来一首", "帮我搜", "帮我找", "搜索", "播放", "搜", "找", "放", "听",
    };

    private static readonly string[] SearchQualifiers = { "歌曲", "音乐", "专辑", "歌手", "一下", "歌" };

    private static readonly string[] ResumeTexts = { "继续", "恢复" };
    private static readonly string[] NextTexts = { "下一首", "下一曲", "切歌", "切到下一" };
    private static readonly string[] PreviousTexts = { "上一首", "上一曲", "切到上一" };
    private static readonly string[] CurrentSongTexts =
        { "当前歌曲", "当前播放", "在放什么", "正在播放什么", "放的什么", "在听什么", "什么歌" };
    private static readonly string[] VolumeUpTexts = { "大点声", "大声", "音量调大", "音量加大", "调大音量", "声音大" };
    private static readonly string[] VolumeDownTexts = { "小点声", "小声", "音量调小", "音量减小", "调小音量", "声音小" };

    private readonly ChatDelegate _chat;
    private readonly Dictionary<string, IAgentTool> _toolMap;
    private readonly Dictionary<string, ToolDefinition> _definitions;
    private readonly IReadOnlyList<ToolDefinition> _toolDefinitions;
    private readonly Func<string> _systemPrompt;
    private readonly Func<int> _maxToolRounds;
    private readonly Func<CancellationToken, Task<string>> _personalityKnowledge;
    private readonly Func<string> _memoryProvider;
    private readonly Func<CancellationToken, Task<string>> _librarySnapshotProvider;
    private readonly Func<string, CancellationToken, Task<IReadOnlyList<Song>>> _searchSongs;
    private readonly Func<int> _volumePercent;
    private readonly Action<string> _log;
    private readonly List<ChatMessage> _history = new();

    public AgentService(
        ChatDelegate chat,
        IReadOnlyList<IAgentTool> tools,
        Func<string> systemPrompt,
        Func<int>? maxToolRounds = null,
        Func<CancellationToken, Task<string>>? personalityKnowledge = null,
        Func<string>? memoryProvider = null,
        Func<CancellationToken, Task<string>>? librarySnapshotProvider = null,
        Func<string, CancellationToken, Task<IReadOnlyList<Song>>>? searchSongs = null,
        Func<int>? volumePercent = null,
        Action<string>? log = null)
    {
        _chat = chat ?? throw new ArgumentNullException(nameof(chat));
        ArgumentNullException.ThrowIfNull(tools);
        _systemPrompt = systemPrompt ?? throw new ArgumentNullException(nameof(systemPrompt));
        _maxToolRounds = maxToolRounds ?? (() => AgentRunSettings.DefaultMaxToolRounds);
        _personalityKnowledge = personalityKnowledge ?? (_ => Task.FromResult(""));
        _memoryProvider = memoryProvider ?? (() => "");
        _librarySnapshotProvider = librarySnapshotProvider ?? (_ => Task.FromResult(""));
        _searchSongs = searchSongs ?? ((_, _) => Task.FromResult<IReadOnlyList<Song>>(Array.Empty<Song>()));
        _volumePercent = volumePercent ?? (() => 100);
        _log = log ?? (_ => { });

        // 工具名查找表**忽略大小写**：模型偶发写出 Web_Search / websearch 这类变体，
        // 严格匹配会直接落到「未知工具」并白烧一轮。
        _toolMap = new Dictionary<string, IAgentTool>(StringComparer.OrdinalIgnoreCase);
        _definitions = new Dictionary<string, ToolDefinition>(StringComparer.OrdinalIgnoreCase);
        foreach (IAgentTool tool in tools)
        {
            _toolMap[tool.Name] = tool;
            _definitions[tool.Name] = tool.Definition();
        }
        _toolDefinitions = _definitions.Values.ToList();
    }

    /// <summary>完整对话历史（含注入的 system 前缀）；UI 可只读展示或清空。</summary>
    public IReadOnlyList<ChatMessage> History => _history;

    public void ClearConversation() => _history.Clear();

    /// <summary>走模型的主对话入口；返回本轮最终 assistant 消息（也已写入 <see cref="History"/>）。</summary>
    public async Task<ChatMessage> SendMessageAsync(
        string userMessage,
        Action<ChatMessage>? onPartial = null,
        CancellationToken ct = default)
    {
        if (_history.Count == 0) await AppendFixedPrefixAsync(ct).ConfigureAwait(false);
        _history.Add(new ChatMessage("user", userMessage));

        Conversation.TrimConversation(_history);

        int configured = _maxToolRounds();
        int rounds = configured <= 0 ? int.MaxValue : configured;
        var reasoning = new StringBuilder();

        string? lastToolKey = null;
        int lastToolRepeat = 0;

        for (int round = 0; round < rounds; round++)
        {
            LlmResponse response;
            try
            {
                response = await _chat(
                    Conversation.BuildRequestMessages(_history),
                    _toolDefinitions,
                    delta =>
                    {
                        // 空增量不外抛：否则 UI 会收到一堆无内容的「部分消息」。
                        if (delta.Content.Length == 0 && delta.ReasoningContent.Length == 0) return;
                        onPartial?.Invoke(new ChatMessage(
                            "assistant",
                            delta.Content,
                            ReasoningContent: delta.ReasoningContent));
                    },
                    ct).ConfigureAwait(false);

                _log($"LLM 响应 content='{Truncate(response.Content, 200)}' " +
                     $"toolCalls={response.ToolCallsOrEmpty.Count} finish={response.FinishReason}");
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw; // 用户主动中断不算失败，原样上抛交给 UI
            }
            catch (Exception error)
            {
                _log("LLM 请求失败: " + error.Message);
                return AddAssistant("抱歉，AI 服务请求失败：" + error.Message);
            }

            if (response.ReasoningContent.Length > 0)
            {
                if (reasoning.Length > 0) reasoning.Append('\n');
                reasoning.Append(response.ReasoningContent);
            }

            if (!response.HasToolCalls)
            {
                var final = new ChatMessage(
                    "assistant",
                    response.Content,
                    ReasoningContent: reasoning.Length == 0 ? null : reasoning.ToString());
                _history.Add(final);
                return final;
            }

            var assistantMessage = new ChatMessage("assistant", response.Content, response.ToolCallsOrEmpty);
            _history.Add(assistantMessage);
            onPartial?.Invoke(assistantMessage);

            // 只看本轮首个工具：与上一轮「名字 + 参数」完全一致就算一次重复。
            ToolCall firstCall = response.ToolCallsOrEmpty[0];
            string firstToolKey = firstCall.Name.ToLowerInvariant() + "|" + firstCall.Arguments;
            if (string.Equals(firstToolKey, lastToolKey, StringComparison.Ordinal))
            {
                lastToolRepeat++;
            }
            else
            {
                lastToolKey = firstToolKey;
                lastToolRepeat = 1;
            }

            if (lastToolRepeat >= DeadLoopRepeats)
            {
                _log($"工具 {firstCall.Name} 连续重复调用 {DeadLoopRepeats} 次，判定死循环，中断");
                string tail = response.Content.Length == 0 ? "请稍后再试" : response.Content;
                return AddAssistant($"抱歉喵，{firstCall.Name} 连续多次没有返回有效结果，我换个方式处理一下：{tail}");
            }

            IReadOnlyDictionary<string, string> results = await ExecuteToolsAsync(response.ToolCallsOrEmpty, ct)
                .ConfigureAwait(false);
            foreach (ToolCall call in response.ToolCallsOrEmpty)
            {
                var toolMessage = new ChatMessage(
                    "tool",
                    results.TryGetValue(call.Id, out string? text) ? text : "",
                    ToolCallId: call.Id);
                _history.Add(toolMessage);
                onPartial?.Invoke(toolMessage);
            }
        }

        return AddAssistant("操作步骤过多，已停止执行。请尝试简化你的请求。");
    }

    /// <summary>一次性快速问答：独立临时对话，不污染主历史，也不注入音乐库/记忆。</summary>
    public async Task<string> QuickAskAsync(string systemPromptText, string userPrompt, CancellationToken ct = default)
    {
        try
        {
            LlmResponse response = await _chat(
                new[] { new ChatMessage("system", systemPromptText), new ChatMessage("user", userPrompt) },
                null,
                null,
                ct).ConfigureAwait(false);
            return response.Content;
        }
        catch (Exception)
        {
            return "";
        }
    }

    /// <summary>
    /// 不走模型的基础指令，对齐 Android <c>tryLocalCommand</c>：没配 API Key 时也得能暂停/切歌/报当前曲/调音量/搜歌。
    /// 命中返回回复，未命中返回 null 交给上层（词库/未配置提示）。
    ///
    /// 判定顺序照抄 Android：<c>播放</c> 先被当作 resume 消费掉，所以「播放」两个字不会走到下面的搜索分支。
    /// </summary>
    public async Task<ChatMessage?> TryLocalCommandAsync(string userMessage, CancellationToken ct = default)
    {
        string text = (userMessage ?? "").Trim();
        if (text.Length == 0) return null;

        string? action = null;
        if (ContainsAny(text, "暂停")) action = "pause";
        else if (ContainsAny(text, NextTexts)) action = "next";
        else if (ContainsAny(text, PreviousTexts)) action = "previous";
        else if (ContainsAny(text, "停止")) action = "stop";
        else if (ContainsAny(text, ResumeTexts) ||
                 string.Equals(text, "播放", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(text, "resume", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(text, "play", StringComparison.OrdinalIgnoreCase)) action = "resume";

        if (_toolMap.TryGetValue("control_playback", out IAgentTool? control))
        {
            if (action is not null)
            {
                string result = await control.ExecuteAsync($"{{\"action\":\"{action}\"}}", ct).ConfigureAwait(false);
                return new ChatMessage("assistant", MessageOf(result));
            }

            // 音量：静音 / 大点声 / 小点声（±10 个百分点）。
            // current 必须在 execute 之前取：设完音量再读就是新值，「调小」会被判成「调大」。
            int current = _volumePercent();
            bool muted = ContainsAny(text, "静音");
            int? target = muted
                ? 0
                : ContainsAny(text, VolumeUpTexts)
                    ? Math.Clamp(current + 10, 0, 100)
                    : ContainsAny(text, VolumeDownTexts)
                        ? Math.Clamp(current - 10, 0, 100)
                        : null;

            if (target is not null)
            {
                await control.ExecuteAsync($"{{\"volume\":{target.Value}}}", ct).ConfigureAwait(false);
                string reply = muted
                    ? "已静音"
                    : target.Value >= current
                        ? $"音量已调大到 {target.Value}"
                        : $"音量已调小到 {target.Value}";
                return new ChatMessage("assistant", reply);
            }
        }

        if (ContainsAny(text, CurrentSongTexts) &&
            _toolMap.TryGetValue("get_current_song", out IAgentTool? currentSongTool))
        {
            string result = await currentSongTool.ExecuteAsync("{}", ct).ConfigureAwait(false);
            return new ChatMessage("assistant", MessageOf(result));
        }

        // 搜索：无模型也能搜，结果作为可点歌卡片。
        string? keyword = ExtractSearchKeyword(text);
        if (keyword is not null)
        {
            IReadOnlyList<Song> songs;
            try
            {
                songs = await _searchSongs(keyword, ct).ConfigureAwait(false);
            }
            catch (Exception)
            {
                songs = Array.Empty<Song>();
            }

            if (songs.Count > 0)
            {
                var top = songs.Take(10).ToList();
                string more = songs.Count > top.Count ? $"，还有 {songs.Count - top.Count} 首未显示" : "";
                return new ChatMessage(
                    "assistant",
                    $"找到 {songs.Count} 首和「{keyword}」相关的歌曲喵{more}，点一下就能播放~",
                    Songs: top);
            }
        }

        return null;
    }

    /// <summary>
    /// 固定前缀按「最稳定 → 最易变」排序：系统提示 → 人格词库 → 记忆 → 音乐库，
    /// 各自独立成 system 消息以提高服务端前缀缓存命中。
    /// </summary>
    private async Task AppendFixedPrefixAsync(CancellationToken ct)
    {
        _history.Add(new ChatMessage("system", _systemPrompt()));

        try
        {
            string personality = await _personalityKnowledge(ct).ConfigureAwait(false);
            if (personality.Length > 0)
            {
                string content = personality.Length > PersonalityMax
                    ? personality[..PersonalityMax] + "\n.."
                    : personality;
                _history.Add(new ChatMessage("system", content));
            }
        }
        catch (Exception)
        {
            // 人格词库读失败不影响对话
        }

        try
        {
            string memory = _memoryProvider();
            if (memory.Length > 0)
            {
                var lines = memory.Split('\n')
                    .Where(line => !string.IsNullOrWhiteSpace(line))
                    .ToList();
                string recent = string.Join("\n", lines.TakeLast(MemoryLines));
                string content = recent.Length > MemoryMax ? recent[^MemoryMax..] : recent;
                _history.Add(new ChatMessage("system", "[记忆]\n" + content));
            }

            string library = await _librarySnapshotProvider(ct).ConfigureAwait(false);
            if (library.Length > 0)
            {
                string content = library.Length > LibraryMax ? library[..LibraryMax] + ".." : library;
                _history.Add(new ChatMessage("system", "[音乐库]\n" + content));
            }
        }
        catch (Exception)
        {
            // 记忆/曲库快照失败不影响对话
        }
    }

    private async Task<IReadOnlyDictionary<string, string>> ExecuteToolsAsync(
        IReadOnlyList<ToolCall> calls,
        CancellationToken ct)
    {
        var output = new ConcurrentDictionary<string, string>(StringComparer.Ordinal);

        async Task RunAsync(ToolCall call)
        {
            if (!_toolMap.TryGetValue(call.Name, out IAgentTool? tool))
            {
                _log("调用了未知工具 " + call.Name);
                output[call.Id] = AiJson.Write(new JsonObject
                {
                    ["error"] = "未知工具: " + call.Name,
                    ["hint"] = "可用工具: " + string.Join(", ", _toolMap.Keys) + "。请使用正确的工具名重新调用",
                });
                return;
            }

            // 分派前先校验必填项：缺参数的调用让工具自己跑只会抛一句模型看不懂的异常，白烧一轮。
            string? invalid = ToolValidation.ValidateArguments(_definitions[tool.Name], call.Arguments);
            if (invalid is not null)
            {
                _log($"工具 {tool.Name} 参数校验失败");
                output[call.Id] = invalid;
                return;
            }

            string result;
            try
            {
                result = await tool.ExecuteAsync(call.Arguments, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception error)
            {
                result = AiJson.Write(new JsonObject
                {
                    ["error"] = "工具执行失败: " + (error.Message ?? error.GetType().Name),
                });
            }
            output[call.Id] = TruncateResult(result);
        }

        var readOnlyCalls = calls.Where(call => _toolMap.TryGetValue(call.Name, out IAgentTool? tool) && tool.IsReadOnly)
            .ToList();
        var serialCalls = calls.Except(readOnlyCalls).ToList();

        await Task.WhenAll(readOnlyCalls.Select(RunAsync)).ConfigureAwait(false);
        foreach (ToolCall call in serialCalls) await RunAsync(call).ConfigureAwait(false);

        return output;
    }

    private ChatMessage AddAssistant(string content)
    {
        var message = new ChatMessage("assistant", content);
        _history.Add(message);
        return message;
    }

    /// <summary>取最靠前的搜索动词之后的内容，剔掉限定词；无搜索意图返回 null。</summary>
    public static string? ExtractSearchKeyword(string text)
    {
        int bestIndex = int.MaxValue;
        int bestEnd = -1;
        foreach (string verb in SearchVerbs)
        {
            int index = text.IndexOf(verb, StringComparison.OrdinalIgnoreCase);
            if (index >= 0 && index < bestIndex)
            {
                bestIndex = index;
                bestEnd = index + verb.Length;
            }
        }
        if (bestEnd < 0) return null;

        string keyword = text[bestEnd..].Trim();
        foreach (string qualifier in SearchQualifiers) keyword = keyword.Replace(qualifier, "", StringComparison.Ordinal);
        keyword = keyword.Trim();
        return keyword.Length > 0 ? keyword : null;
    }

    /// <summary>工具返回的是 JSON，取其中的 message 字段作为人话；解析失败原样返回。</summary>
    public static string MessageOf(string result)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(result, AiJson.DocumentOptions);
            if (document.RootElement.ValueKind == JsonValueKind.Object)
            {
                string? message = AiJson.StringOrNull(document.RootElement, "message");
                if (message is not null) return message;
            }
        }
        catch (JsonException)
        {
            // 不是 JSON 就原样返回
        }
        return result;
    }

    /// <summary>行数 + 字符数双限，保留头部并打截断标记（对齐 Android <c>truncateResult</c>）。</summary>
    public static string TruncateResult(string value)
    {
        string[] lines = value.Split('\n');
        if (lines.Length <= ResultMaxLines && value.Length <= ResultMaxBytes) return value;

        string kept = string.Join("\n", lines.Take(ResultMaxLines));
        if (kept.Length > ResultMaxBytes) kept = kept[..ResultMaxBytes];
        return kept + "\n…[结果已截断]";
    }

    private static bool ContainsAny(string text, params string[] keywords) =>
        keywords.Any(keyword => text.Contains(keyword, StringComparison.OrdinalIgnoreCase));

    private static string Truncate(string value, int max) =>
        value.Length <= max ? value : value[..max];
}
