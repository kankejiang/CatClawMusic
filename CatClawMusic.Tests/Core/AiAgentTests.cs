using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.AI;
using CatClawMusic.Core.Models;
using Xunit;

namespace CatClawMusic.Tests.Core;

/// <summary>
/// Agent 主循环与聊天会话状态机：工具分派/校验/并行序/死循环/轮数上限、固定前缀、本地指令、流式气泡。
/// 全部用脚本化 chat 与假工具，不联网、不碰 UI 框架。
/// </summary>
public sealed class AiAgentTests
{
    // ---------- 假工具与脚本 ----------

    private sealed class FakeTool : IAgentTool
    {
        private readonly Func<string, string>? _execute;

        public FakeTool(string name, bool readOnly = false, Func<string, string>? execute = null)
        {
            Name = name;
            IsReadOnly = readOnly;
            _execute = execute;
        }

        public string Name { get; }
        public string Description => Name;
        public IReadOnlyDictionary<string, ToolParamSchema> Properties { get; init; } =
            new Dictionary<string, ToolParamSchema>(StringComparer.Ordinal);
        public IReadOnlyList<string> Required { get; init; } = Array.Empty<string>();
        public bool IsReadOnly { get; }
        public List<string> Calls { get; } = new();

        public Task<string> ExecuteAsync(string argumentsJson, CancellationToken ct = default)
        {
            Calls.Add(argumentsJson);
            return Task.FromResult(_execute?.Invoke(argumentsJson) ?? """{"message":"ok"}""");
        }
    }

    private static AgentService NewAgent(
        AgentService.ChatDelegate chat,
        IReadOnlyList<IAgentTool>? tools = null,
        Func<string>? systemPrompt = null,
        Func<int>? maxToolRounds = null,
        Func<CancellationToken, Task<string>>? personality = null,
        Func<string>? memory = null,
        Func<CancellationToken, Task<string>>? snapshot = null,
        Func<string, CancellationToken, Task<IReadOnlyList<Song>>>? searchSongs = null,
        Func<int>? volumePercent = null) =>
        new(
            chat,
            tools ?? Array.Empty<IAgentTool>(),
            systemPrompt ?? (() => "SYS"),
            maxToolRounds,
            personality,
            memory,
            snapshot,
            searchSongs,
            volumePercent);

    private static ToolCall Call(string id, string name, string arguments = "{}") =>
        new(id, "function", name, arguments);

    // ---------- 主循环 ----------

    [Fact]
    public async Task AgentRunsToolThenReturnsFinalAnswer()
    {
        var echo = new FakeTool("echo", readOnly: true, execute: args => $"echo:{args}");
        int calls = 0;
        AgentService.ChatDelegate chat = (_, _, _, _) =>
        {
            calls++;
            return Task.FromResult(calls == 1
                ? new LlmResponse("", "", new[] { Call("c1", "echo", """{"x":1}""") })
                : new LlmResponse("完成了"));
        };

        AgentService agent = NewAgent(chat, new IAgentTool[] { echo });
        ChatMessage reply = await agent.SendMessageAsync("你好");

        Assert.Equal("完成了", reply.Content);
        Assert.Equal(new[] { "system", "user", "assistant", "tool", "assistant" },
            agent.History.Select(message => message.Role));
        Assert.Contains("""{"x":1}""", echo.Calls);
        ChatMessage toolMessage = agent.History[3];
        Assert.Equal("c1", toolMessage.ToolCallId);
        Assert.Equal("""echo:{"x":1}""", toolMessage.Content);
    }

    [Fact]
    public async Task AgentForwardsPartialContentDeltas()
    {
        var partials = new List<ChatMessage>();
        AgentService.ChatDelegate chat = (_, _, onDelta, _) =>
        {
            onDelta?.Invoke(new LlmStreamDelta("你"));
            onDelta?.Invoke(new LlmStreamDelta("", "", "stop"));
            onDelta?.Invoke(new LlmStreamDelta("好"));
            return Task.FromResult(new LlmResponse("你好"));
        };

        AgentService agent = NewAgent(chat);
        await agent.SendMessageAsync("在吗", partials.Add);

        Assert.Equal(new[] { "你", "好" }, partials.Select(p => p.Content));
    }

    [Fact]
    public async Task AgentReportsUnknownToolWithHints()
    {
        var echo = new FakeTool("echo");
        int calls = 0;
        AgentService.ChatDelegate chat = (_, _, _, _) =>
        {
            calls++;
            return Task.FromResult(calls == 1
                ? new LlmResponse("", "", new[] { Call("c1", "no_such_tool") })
                : new LlmResponse("抱歉"));
        };

        AgentService agent = NewAgent(chat, new IAgentTool[] { echo });
        await agent.SendMessageAsync("试试");

        string toolContent = agent.History[3].Content;
        Assert.Contains("未知工具", toolContent);
        Assert.Contains("echo", toolContent); // 可用工具提示
        Assert.Empty(echo.Calls);
    }

    [Fact]
    public async Task AgentValidatesArgumentsBeforeDispatch()
    {
        var play = new FakeTool("play_song")
        {
            Properties = new Dictionary<string, ToolParamSchema> { ["title"] = new("string") },
            Required = new[] { "title" },
        };
        int calls = 0;
        AgentService.ChatDelegate chat = (_, _, _, _) =>
        {
            calls++;
            return Task.FromResult(calls == 1
                ? new LlmResponse("", "", new[] { Call("c1", "play_song", "{}") })
                : new LlmResponse("好的"));
        };

        AgentService agent = NewAgent(chat, new IAgentTool[] { play });
        await agent.SendMessageAsync("放歌");

        Assert.Contains("缺少必填参数 [title]", agent.History[3].Content);
        Assert.Empty(play.Calls);
    }

    [Fact]
    public async Task AgentStopsOnRepeatedIdenticalToolCall()
    {
        int calls = 0;
        AgentService.ChatDelegate chat = (_, _, _, _) =>
        {
            calls++;
            return Task.FromResult(new LlmResponse("", "", new[] { Call("c" + calls, "loop", """{"q":"同"}""") }));
        };

        AgentService agent = NewAgent(chat, new IAgentTool[] { new FakeTool("loop") });
        ChatMessage reply = await agent.SendMessageAsync("循环");

        Assert.Equal(3, calls);
        Assert.Contains("连续多次没有返回有效结果", reply.Content);
    }

    [Fact]
    public async Task AgentStopsAtMaxToolRounds()
    {
        int calls = 0;
        AgentService.ChatDelegate chat = (_, _, _, _) =>
        {
            calls++;
            return Task.FromResult(new LlmResponse("", "", new[] { Call("c" + calls, "loop", $"{{\"n\":{calls}}}") }));
        };

        AgentService agent = NewAgent(chat, new IAgentTool[] { new FakeTool("loop") }, maxToolRounds: () => 2);
        ChatMessage reply = await agent.SendMessageAsync("循环");

        Assert.Equal(2, calls);
        Assert.Contains("操作步骤过多", reply.Content);
    }

    [Fact]
    public async Task AgentRunsReadOnlyToolsInParallelAndSerialOnesAfter()
    {
        var completed = new List<string>();
        var slow = new FakeTool("slow_read", readOnly: true, execute: _ =>
        {
            Thread.Sleep(40);
            completed.Add("slow");
            return """{"ok":1}""";
        });
        var fast = new FakeTool("fast_read", readOnly: true, execute: _ =>
        {
            Thread.Sleep(5);
            completed.Add("fast");
            return """{"ok":2}""";
        });
        var write = new FakeTool("write", readOnly: false, execute: _ =>
        {
            completed.Add("write");
            return """{"ok":3}""";
        });

        int calls = 0;
        AgentService.ChatDelegate chat = (_, _, _, _) =>
        {
            calls++;
            return Task.FromResult(calls == 1
                ? new LlmResponse("", "", new[]
                {
                    Call("a", "slow_read"), Call("b", "write"), Call("c", "fast_read"),
                })
                : new LlmResponse("完成"));
        };

        AgentService agent = NewAgent(chat, new IAgentTool[] { slow, fast, write });
        await agent.SendMessageAsync("并行");

        // 写操作必须等两个只读工具结束之后（保序），且 tool 消息按调用顺序回填
        Assert.Equal("write", completed[^1]);
        Assert.Equal(new[] { "a", "b", "c" },
            agent.History.Where(m => m.Role == "tool").Select(m => m.ToolCallId));
        Assert.Equal(new[] { """{"ok":1}""", """{"ok":3}""", """{"ok":2}""" },
            agent.History.Where(m => m.Role == "tool").Select(m => m.Content));
    }

    [Fact]
    public async Task AgentTurnsToolExceptionIntoModelReadableError()
    {
        var broken = new FakeTool("broken", execute: _ => throw new InvalidOperationException("磁盘满了"));
        int calls = 0;
        AgentService.ChatDelegate chat = (_, _, _, _) =>
        {
            calls++;
            return Task.FromResult(calls == 1
                ? new LlmResponse("", "", new[] { Call("c1", "broken") })
                : new LlmResponse("收到"));
        };

        AgentService agent = NewAgent(chat, new IAgentTool[] { broken });
        await agent.SendMessageAsync("试试");

        Assert.Contains("工具执行失败", agent.History[3].Content);
        Assert.Contains("磁盘满了", agent.History[3].Content);
    }

    [Fact]
    public async Task AgentConvergesChatFailureIntoAssistantMessage()
    {
        AgentService.ChatDelegate chat = (_, _, _, _) =>
            throw new AiApiException("boom");
        AgentService agent = NewAgent(chat);

        ChatMessage reply = await agent.SendMessageAsync("在吗");

        Assert.Contains("请求失败", reply.Content);
        Assert.Contains("boom", reply.Content);
    }

    [Fact]
    public async Task AgentPropagatesUserCancellation()
    {
        AgentService.ChatDelegate chat = (_, _, _, _) => throw new OperationCanceledException();
        AgentService agent = NewAgent(chat);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => agent.SendMessageAsync("在吗", null, cts.Token));
    }

    [Fact]
    public async Task AgentInjectsFixedPrefixInStableOrder()
    {
        AgentService.ChatDelegate chat = (_, _, _, _) => Task.FromResult(new LlmResponse("好"));
        string memory = string.Join("\n", Enumerable.Range(1, 20).Select(i => "记忆" + i));
        string snapshot = new string('库', 700);

        AgentService agent = NewAgent(
            chat,
            systemPrompt: () => "SYS",
            personality: _ => Task.FromResult(new string('人', 2500)),
            memory: () => memory,
            snapshot: _ => Task.FromResult(snapshot));

        await agent.SendMessageAsync("在吗");

        var systems = agent.History.Where(m => m.Role == "system").ToList();
        Assert.Equal(4, systems.Count);
        Assert.Equal("SYS", systems[0].Content);
        Assert.StartsWith("人人人", systems[1].Content);
        Assert.EndsWith("..", systems[1].Content);
        Assert.StartsWith("[记忆]\n", systems[2].Content);
        Assert.Contains("记忆20", systems[2].Content); // 取最后 15 行
        Assert.DoesNotContain("记忆1\n", systems[2].Content);
        Assert.StartsWith("[音乐库]\n", systems[3].Content);
        Assert.EndsWith("..", systems[3].Content);
    }

    // ---------- 本地指令（无模型） ----------

    private static (AgentService Agent, FakeTool Control, FakeTool CurrentSong) LocalAgent(
        Func<int>? volume = null,
        Func<string, CancellationToken, Task<IReadOnlyList<Song>>>? search = null)
    {
        var control = new FakeTool("control_playback", execute: args =>
            args.Contains("action", StringComparison.Ordinal) ? """{"message":"已执行"}""" : """{"message":"音量已改"}""");
        var current = new FakeTool("get_current_song", execute: _ => """{"message":"正在播放《夜曲》"}""");
        AgentService agent = NewAgent(
            (_, _, _, _) => Task.FromResult(new LlmResponse("不该走模型")),
            new IAgentTool[] { control, current },
            volumePercent: volume,
            searchSongs: search);
        return (agent, control, current);
    }

    [Fact]
    public async Task LocalCommandMapsPlaybackVerbs()
    {
        (AgentService agent, FakeTool control, _) = LocalAgent();

        ChatMessage? pause = await agent.TryLocalCommandAsync("暂停一下");
        ChatMessage? next = await agent.TryLocalCommandAsync("下一首");
        ChatMessage? resume = await agent.TryLocalCommandAsync("播放");

        Assert.Equal("已执行", pause!.Content);
        Assert.Contains("""{"action":"pause"}""", control.Calls[0]);
        Assert.Contains("""{"action":"next"}""", control.Calls[1]);
        Assert.Contains("""{"action":"resume"}""", control.Calls[2]);
    }

    [Fact]
    public async Task LocalCommandAdjustsVolumeByTenPercentWithClamp()
    {
        (AgentService agent, FakeTool control, _) = LocalAgent(volume: () => 50);

        ChatMessage up = (await agent.TryLocalCommandAsync("大点声"))!;
        Assert.Contains("""{"volume":60}""", control.Calls[0]);
        Assert.Contains("60", up.Content);

        (AgentService loudAgent, FakeTool loudControl, _) = LocalAgent(volume: () => 95);
        await loudAgent.TryLocalCommandAsync("音量调大");
        Assert.Contains("""{"volume":100}""", loudControl.Calls[0]);

        (AgentService quietAgent, FakeTool quietControl, _) = LocalAgent(volume: () => 5);
        await quietAgent.TryLocalCommandAsync("小点声");
        Assert.Contains("""{"volume":0}""", quietControl.Calls[0]);
    }

    [Fact]
    public async Task LocalCommandMutesAndReportsCurrentSong()
    {
        (AgentService agent, FakeTool control, _) = LocalAgent(volume: () => 80);

        ChatMessage mute = (await agent.TryLocalCommandAsync("静音"))!;
        Assert.Equal("已静音", mute.Content);
        Assert.Contains("""{"volume":0}""", control.Calls[0]);

        ChatMessage current = (await agent.TryLocalCommandAsync("在放什么"))!;
        Assert.Equal("正在播放《夜曲》", current.Content);
    }

    [Fact]
    public async Task LocalCommandSearchesWithoutModel()
    {
        var songs = new List<Song>
        {
            new() { Id = 1, Title = "夜曲", Artist = "周杰伦" },
            new() { Id = 2, Title = "晴天", Artist = "周杰伦" },
        };
        string? capturedKeyword = null;
        (AgentService agent, _, _) = LocalAgent(search: (keyword, _) =>
        {
            capturedKeyword = keyword;
            return Task.FromResult<IReadOnlyList<Song>>(songs);
        });

        ChatMessage reply = (await agent.TryLocalCommandAsync("我想听 周杰伦 歌曲"))!;

        Assert.Equal("周杰伦", capturedKeyword);
        Assert.Equal(2, reply.SongCards.Count);
        Assert.Contains("找到 2 首", reply.Content);
    }

    [Fact]
    public async Task LocalCommandReturnsNullWhenNothingMatches()
    {
        (AgentService agent, _, _) = LocalAgent();
        Assert.Null(await agent.TryLocalCommandAsync("今天天气不错"));
        Assert.Null(await agent.TryLocalCommandAsync("   "));
    }

    [Theory]
    [InlineData("帮我搜 周杰伦 歌", "周杰伦")]
    [InlineData("我想听夜曲", "夜曲")]
    [InlineData("随便说说", null)]
    public void ExtractSearchKeywordTakesTextAfterEarliestVerb(string input, string? expected) =>
        Assert.Equal(expected, AgentService.ExtractSearchKeyword(input));

    [Fact]
    public void TruncateResultAppliesLineAndSizeCaps()
    {
        string manyLines = string.Join("\n", Enumerable.Range(0, 500).Select(i => "line" + i));
        string truncated = AgentService.TruncateResult(manyLines);
        Assert.EndsWith("…[结果已截断]", truncated);
        Assert.Equal(401, truncated.Split('\n').Length);

        string hugeLine = new('x', 30_000);
        Assert.EndsWith("…[结果已截断]", AgentService.TruncateResult(hugeLine));
        Assert.Equal(24_009, AgentService.TruncateResult(hugeLine).Length);
    }

    // ---------- 聊天会话状态机 ----------

    private static ChatSession NewSession(
        Func<string, Action<ChatMessage>?, CancellationToken, Task<ChatMessage>>? send = null,
        Func<string, CancellationToken, Task<ChatMessage?>>? local = null,
        Func<bool>? configured = null,
        Func<string, string, CancellationToken, Task>? persist = null,
        Func<int, CancellationToken, Task<IReadOnlyList<ConversationMessage>>>? recent = null,
        Func<long, int, CancellationToken, Task<IReadOnlyList<ConversationMessage>>>? older = null) =>
        new(
            send ?? ((_, _, _) => Task.FromResult(new ChatMessage("assistant", "好"))),
            local,
            configured,
            persist,
            recent,
            older);

    [Fact]
    public async Task ChatSessionShowsGreetingWhenHistoryEmpty()
    {
        ChatSession session = NewSession();
        await session.OpenAsync();

        ChatBubble bubble = Assert.Single(session.Messages);
        Assert.Equal("assistant", bubble.Role);
        Assert.Equal(ChatSession.Greeting, bubble.Content);
        Assert.True(bubble.Id < 0);
        Assert.False(session.HasMoreHistory);
    }

    [Fact]
    public async Task ChatSessionUsesUnconfiguredGreeting()
    {
        ChatSession session = NewSession(configured: () => false);
        await session.OpenAsync();
        Assert.Equal(ChatSession.GreetingUnconfigured, session.Messages[0].Content);
    }

    [Fact]
    public async Task ChatSessionLoadsRecentNewestFirstAndPagedOlder()
    {
        var recent = Enumerable.Range(1, ChatSession.RecentPage)
            .Select(i => new ConversationMessage(i, i % 2 == 0 ? "assistant" : "user", "m" + i, 0))
            .ToList();
        var older = new[]
        {
            new ConversationMessage(1, "user", "old1", 0),
            new ConversationMessage(2, "user", "old2", 0),
        };
        ChatSession session = NewSession(
            recent: (_, _) => Task.FromResult<IReadOnlyList<ConversationMessage>>(recent),
            older: (_, _, _) => Task.FromResult<IReadOnlyList<ConversationMessage>>(older));

        await session.OpenAsync();

        Assert.Equal(ChatSession.RecentPage, session.Messages.Count);
        Assert.Equal("m30", session.Messages[0].Content); // 最新在前
        Assert.Equal("m1", session.Messages[^1].Content);
        Assert.True(session.HasMoreHistory);
        Assert.Equal(1, session.OldestLoadedId);

        await session.LoadMoreAsync();

        Assert.Equal(ChatSession.RecentPage + 2, session.Messages.Count);
        Assert.Equal("old1", session.Messages[^1].Content);
        Assert.Equal(1, session.OldestLoadedId);
        Assert.False(session.HasMoreHistory);
    }

    [Fact]
    public async Task ChatSessionStreamsContentReasoningAndToolSteps()
    {
        var persisted = new List<(string Role, string Content)>();
        ChatSession session = NewSession(
            send: (text, partial, _) =>
            {
                partial?.Invoke(new ChatMessage("assistant", "", new[] { Call("c1", "search") }));
                partial?.Invoke(new ChatMessage("tool", "r", ToolCallId: "c1"));
                partial?.Invoke(new ChatMessage("assistant", "", ReasoningContent: "想一想"));
                partial?.Invoke(new ChatMessage("assistant", "你"));
                partial?.Invoke(new ChatMessage("assistant", "好"));
                return Task.FromResult(new ChatMessage("assistant", "你好"));
            },
            persist: (role, content, _) =>
            {
                persisted.Add((role, content));
                return Task.CompletedTask;
            });

        await session.SendAsync("在吗");

        Assert.Equal(2, session.Messages.Count);
        ChatBubble reply = session.Messages[0];
        Assert.Equal("assistant", reply.Role);
        Assert.Equal("你好", reply.Content);
        Assert.Equal("想一想", reply.Reasoning);
        Assert.False(reply.Thinking);
        Assert.Contains("🔧 调用工具: search", reply.StepList);
        Assert.Contains("✅ search 完成", reply.StepList);
        Assert.Equal("user", session.Messages[1].Role);
        Assert.Equal(new[] { "user", "assistant" }, persisted.Select(p => p.Role));
        Assert.Equal("你好", persisted[1].Content);
    }

    [Fact]
    public async Task ChatSessionKeepsPartialTextOnCancel()
    {
        ChatSession session = NewSession(send: (_, partial, _) =>
        {
            partial?.Invoke(new ChatMessage("assistant", "说到一半"));
            throw new OperationCanceledException();
        });

        await session.SendAsync("在吗");

        ChatBubble reply = session.Messages[0];
        Assert.Contains("说到一半", reply.Content);
        Assert.Contains("（已停止回复）", reply.Content);
        Assert.False(reply.Thinking);
    }

    [Fact]
    public async Task ChatSessionReportsAgentErrors()
    {
        ChatSession session = NewSession(send: (_, _, _) => throw new InvalidOperationException("网络断了"));

        await session.SendAsync("在吗");

        Assert.Contains("出错了喵：网络断了", session.Messages[0].Content);
    }

    [Fact]
    public async Task ChatSessionUsesLocalCommandWhenNotConfigured()
    {
        bool agentCalled = false;
        ChatSession session = NewSession(
            send: (_, _, _) =>
            {
                agentCalled = true;
                return Task.FromResult(new ChatMessage("assistant", "模型回复"));
            },
            local: (_, _) => Task.FromResult<ChatMessage?>(new ChatMessage("assistant", "本地回复")),
            configured: () => false);

        await session.SendAsync("暂停");

        Assert.False(agentCalled);
        Assert.Equal("本地回复", session.Messages[0].Content);
    }

    [Fact]
    public async Task ChatSessionFallsBackToHintWhenLocalCommandMisses()
    {
        ChatSession session = NewSession(
            local: (_, _) => Task.FromResult<ChatMessage?>(null),
            configured: () => false);

        await session.SendAsync("随便");

        Assert.Equal(ChatSession.NotConfiguredHint, session.Messages[0].Content);
    }
}
