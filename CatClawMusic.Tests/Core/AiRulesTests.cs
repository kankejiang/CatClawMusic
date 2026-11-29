using CatClawMusic.Core.AI;
using Xunit;

namespace CatClawMusic.Tests.Core;

/// <summary>
/// AI 纯规则：记忆提炼/合并/渲染、工具参数校验、对话分段裁剪、翻页判据、曲库快照、人格词库。
/// 全部对照 Android core/ai 的 ChatMemoryRules.kt / ToolValidation.kt / Conversation.kt /
/// ChatPaging.kt / LibrarySnapshotRules.kt / YukiWordLibrary.kt。
/// </summary>
public sealed class AiRulesTests
{
    // ---------- 记忆：时机 ----------

    [Theory]
    [InlineData(19, false)]
    [InlineData(20, true)]
    [InlineData(21, true)]
    public void ShouldAnalyzeEveryTwentyMessages(int buffered, bool expected) =>
        Assert.Equal(expected, ChatMemoryRules.ShouldAnalyze(buffered));

    [Theory]
    [InlineData(3, false)]
    [InlineData(4, true)]
    public void WorthAnalyzingNeedsFourMessages(int buffered, bool expected) =>
        Assert.Equal(expected, ChatMemoryRules.WorthAnalyzing(buffered));

    [Theory]
    [InlineData(-3, 1)]
    [InlineData(0, 1)]
    [InlineData(5, 5)]
    [InlineData(99, 10)]
    public void ClampImportanceBounds(int input, int expected) =>
        Assert.Equal(expected, ChatMemoryRules.ClampImportance(input));

    // ---------- 记忆：合并 ----------

    [Fact]
    public void MergeUpdatesSameIdAndAppendsNewOnes()
    {
        var existing = new[]
        {
            new ChatMemoryItem("1", ChatMemoryRules.CategoryPreference, "喜欢周杰伦", 5, CreatedAt: 100),
        };
        var extracted = new[]
        {
            new ChatMemoryItem("1", "", "超喜欢周杰伦", 8),
            new ChatMemoryItem("2", ChatMemoryRules.CategoryHabit, "常在夜里听歌", 3),
            new ChatMemoryItem("3", "", "   ", 5), // 空内容不收
            new ChatMemoryItem("4", "", "超频", 99), // 重要性夹到 10
        };

        IReadOnlyList<ChatMemoryItem> merged = ChatMemoryRules.Merge(existing, extracted, now: 1000);

        Assert.Equal(3, merged.Count);
        ChatMemoryItem updated = merged[1];
        Assert.Equal("1", updated.Id);
        Assert.Equal("超喜欢周杰伦", updated.Content);
        Assert.Equal(ChatMemoryRules.CategoryPreference, updated.Category); // 空类别回落旧值
        Assert.Equal(8, updated.Importance);
        Assert.Equal(100, updated.CreatedAt); // 创建时间不变
        Assert.Equal(1000, updated.UpdatedAt);

        ChatMemoryItem appended = merged[2];
        Assert.Equal("2", appended.Id);
        Assert.Equal(1000, appended.CreatedAt);
        Assert.Equal(10, merged[0].Importance);
        Assert.Equal("超频", merged[0].Content);
    }

    [Fact]
    public void MergeSortsByImportanceThenRecencyAndCapsAtFifty()
    {
        var existing = Enumerable.Range(0, 60)
            .Select(i => new ChatMemoryItem(
                i.ToString("D2"), ChatMemoryRules.CategoryPreference, "记忆" + i,
                Importance: i % 10 + 1, CreatedAt: i))
            .ToList();

        IReadOnlyList<ChatMemoryItem> merged = ChatMemoryRules.Merge(existing, Array.Empty<ChatMemoryItem>(), 0);

        Assert.Equal(ChatMemoryRules.MaxItems, merged.Count);
        Assert.Equal(10, merged[0].Importance);
        for (int i = 1; i < merged.Count; i++)
        {
            Assert.True(merged[i - 1].Importance >= merged[i].Importance);
        }
    }

    // ---------- 记忆：渲染 / 解析 ----------

    [Fact]
    public void RenderMemoryForPromptFormatsAndCaps()
    {
        Assert.Equal("（暂无记忆）", ChatMemoryRules.RenderMemoryForPrompt(Array.Empty<ChatMemoryItem>()));

        var items = Enumerable.Range(0, 25)
            .Select(i => new ChatMemoryItem(i.ToString("D2"), ChatMemoryRules.CategoryHabit, "习惯" + i, i))
            .ToList();

        string text = ChatMemoryRules.RenderMemoryForPrompt(items);

        Assert.Equal(ChatMemoryRules.PromptItems, text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length);
        Assert.StartsWith("- [习惯] ", text);
        Assert.Contains("(重要性:", text);
        Assert.Equal("习惯24", items[24].Content);
        Assert.Contains("习惯24", text[..80]); // 重要性最高的排最前
    }

    [Fact]
    public void RenderConversationLabelsRolesAndKeepsWindow()
    {
        var messages = Enumerable.Range(0, 25)
            .Select(i => (Role: i % 2 == 0 ? "user" : "assistant", Content: "m" + i))
            .ToList();

        string text = ChatMemoryRules.RenderConversation(messages);

        Assert.DoesNotContain("m0\n", text); // 只保留最后 20 条
        Assert.Contains("m5\n", text);
        Assert.Contains("Yuki: m5\n", text);
        Assert.Contains("用户: m6\n", text);
    }

    [Fact]
    public void ParseExtractedToleratesMessyModelOutput()
    {
        var sequence = new Queue<int>(new[] { 1, 1, 2 });
        string raw = """
            好的，以下是提取结果：
            ```json
            [
              {"category":"preference","content":" 喜欢周杰伦 ","importance":"7"},
              {"id":"abc","category":"","content":"常听夜曲","importance":3},
              {"id":"def","content":"  ","importance":9},
              "不是对象"
            ]
            ```
            """;

        IReadOnlyList<ChatMemoryItem> items = ChatMemoryRules.ParseExtracted(
            raw, now: 500, nextRandom: () => sequence.Dequeue());

        Assert.Equal(2, items.Count);
        Assert.Equal("00000001", items[0].Id);
        Assert.Equal("喜欢周杰伦", items[0].Content);
        Assert.Equal(7, items[0].Importance);
        Assert.Equal(ChatMemoryRules.CategoryPreference, items[0].Category);
        Assert.Equal(500, items[0].CreatedAt);
        Assert.Equal("abc", items[1].Id);
        Assert.Equal("常听夜曲", items[1].Content);
        Assert.Equal(3, items[1].Importance);
    }

    [Fact]
    public void ParseExtractedReturnsEmptyForUsableButEmptyPayloads()
    {
        Assert.Empty(ChatMemoryRules.ParseExtracted(null, 0, () => 1));
        Assert.Empty(ChatMemoryRules.ParseExtracted("没有数组", 0, () => 1));
        Assert.Empty(ChatMemoryRules.ParseExtracted("[]", 0, () => 1));
        Assert.Empty(ChatMemoryRules.ParseExtracted("[坏 JSON", 0, () => 1));
    }

    [Fact]
    public void NewIdIsEightHexCharsAndAvoidsCollisions()
    {
        var existing = new HashSet<string>(new[] { "00000001" }, StringComparer.Ordinal);
        var sequence = new Queue<int>(new[] { 1, 2 });

        string id = ChatMemoryRules.NewId(existing, () => sequence.Dequeue());

        Assert.Equal("00000002", id);
        Assert.Equal("ffffffff", ChatMemoryRules.NewId(new HashSet<string>(), () => -1));
    }

    [Fact]
    public void ExtractionPromptsCarryCategoriesAndSections()
    {
        Assert.Contains("user_profile", ChatMemoryRules.ExtractionSystemPrompt);
        Assert.Contains("importance", ChatMemoryRules.ExtractionSystemPrompt);

        string user = ChatMemoryRules.ExtractionUserPrompt("已有记忆内容", "用户: 你好");
        Assert.Contains("【已有记忆】", user);
        Assert.Contains("【最近对话】", user);
        Assert.Contains("已有记忆内容", user);
    }

    [Theory]
    [InlineData(ChatMemoryRules.CategoryUserProfile, "用户画像")]
    [InlineData(ChatMemoryRules.CategoryPreference, "偏好")]
    [InlineData(ChatMemoryRules.CategoryPersonal, "个人情况")]
    [InlineData(ChatMemoryRules.CategoryHabit, "习惯")]
    [InlineData("unknown", "其他")]
    public void CategoryLabels(string category, string expected) =>
        Assert.Equal(expected, ChatMemoryRules.CategoryLabel(category));

    // ---------- 工具参数校验 ----------

    private static ToolDefinition SongTool() => new(
        "play_song",
        "播放指定歌曲",
        new Dictionary<string, ToolParamSchema>
        {
            ["title"] = new("string", "歌名"),
            ["count"] = new("number"),
            ["flag"] = new("boolean"),
        },
        new[] { "title" });

    [Fact]
    public void ValidateRejectsMissingBlankAndNonObjectArguments()
    {
        ToolDefinition tool = SongTool();

        Assert.Contains("缺少参数", ToolValidation.ValidateArguments(tool, "")!);
        Assert.Contains("缺少参数", ToolValidation.ValidateArguments(tool, null)!);
        Assert.Contains("不是合法 JSON", ToolValidation.ValidateArguments(tool, "not json")!);
        Assert.Contains("不是合法 JSON", ToolValidation.ValidateArguments(tool, "[]")!);
    }

    [Fact]
    public void ValidateReportsMissingRequiredWithExpectedSchema()
    {
        string? error = ToolValidation.ValidateArguments(SongTool(), """{"count":3}""");

        Assert.NotNull(error);
        Assert.Contains("play_song", error!);
        Assert.Contains("缺少必填参数 [title]", error);
        Assert.Contains("play_song 必填参数: title", error); // 给模型抄的 expected
    }

    [Fact]
    public void ValidateChecksTypesIncludingIntegerAndQuotedNumbers()
    {
        ToolDefinition tool = SongTool();

        Assert.Contains("title(应为 string)", ToolValidation.ValidateArguments(tool, """{"title":123}""")!);

        // 只有 required 里的参数才做类型校验（与 Android 一致），所以换个三字段都必填的工具来测
        var strict = new ToolDefinition(
            "play_song",
            "播放指定歌曲",
            new Dictionary<string, ToolParamSchema>
            {
                ["title"] = new("string", "歌名"),
                ["count"] = new("number"),
                ["flag"] = new("boolean"),
            },
            new[] { "title", "count", "flag" });

        Assert.Contains("count(应为 number)", ToolValidation.ValidateArguments(strict, """{"title":"a","count":"12","flag":true}""")!);
        Assert.Contains("flag(应为 boolean)", ToolValidation.ValidateArguments(strict, """{"title":"a","count":12,"flag":1}""")!);
        Assert.Null(ToolValidation.ValidateArguments(strict, """{"title":"夜曲","count":12,"flag":true}"""));
        Assert.Null(ToolValidation.ValidateArguments(strict, """{"title":"夜曲","count":12,"flag":"false"}"""));
    }

    [Fact]
    public void ValidateAcceptsNoArgumentToolOnlyWithEmptyObject()
    {
        var tool = new ToolDefinition("get_current_song", "取当前曲");

        Assert.Null(ToolValidation.ValidateArguments(tool, "{}"));
        string? error = ToolValidation.ValidateArguments(tool, "");
        Assert.NotNull(error);
        Assert.Contains("不需要参数", error!);
    }

    // ---------- 对话分段 / 裁剪 ----------

    private static ChatMessage Sys(string text) => new("system", text);
    private static ChatMessage User(string text) => new("user", text);
    private static ChatMessage Bot(string text) => new("assistant", text);
    private static ToolCall Call(string id, string name = "t") => new(id, "function", name, "{}");
    private static ChatMessage BotCalls(string id, string text = "") =>
        new("assistant", text, new[] { Call(id) });
    private static ChatMessage Tool(string id, string text = "r") => new("tool", text, ToolCallId: id);

    [Fact]
    public void EachSystemMessageIsItsOwnSegment()
    {
        IReadOnlyList<(int Start, int End)> bounds = Conversation.SegmentBounds(
            new[] { Sys("a"), Sys("b"), User("u") });
        Assert.Equal(new[] { (0, 0), (1, 1), (2, 2) }, bounds);
    }

    [Fact]
    public void AssistantWithToolCallsGluesItsToolMessagesIntoOneSegment()
    {
        IReadOnlyList<(int Start, int End)> bounds = Conversation.SegmentBounds(new[]
        {
            Sys("s"), User("u"), BotCalls("c1"), Tool("c1"), Tool("c1"), Bot("done"), User("again"),
        });
        Assert.Equal(new[] { (0, 0), (1, 1), (2, 4), (5, 5), (6, 6) }, bounds);
    }

    [Fact]
    public void ForeignToolMessageEndsTheSegment()
    {
        IReadOnlyList<(int Start, int End)> bounds = Conversation.SegmentBounds(new[]
        {
            BotCalls("c1"), Tool("other"), Bot("x"),
        });
        Assert.Equal(new[] { (0, 0), (1, 1), (2, 2) }, bounds);
    }

    [Fact]
    public void MultipleToolCallsInOneAssistantFormOneSegment()
    {
        IReadOnlyList<(int Start, int End)> bounds = Conversation.SegmentBounds(new[]
        {
            new ChatMessage("assistant", "", new[] { Call("a"), Call("b") }), Tool("a"), Tool("b"),
        });
        Assert.Equal(new[] { (0, 2) }, bounds);
    }

    [Fact]
    public void SanitizeDropsOrphanAndMismatchedToolMessages()
    {
        var orphan = new List<ChatMessage> { Sys("s"), User("u"), Tool("ghost") };
        Conversation.SanitizeToolMessagePairs(orphan);
        Assert.Equal(new[] { "system", "user" }, orphan.Select(m => m.Role));

        var notAnAssistant = new List<ChatMessage> { User("u"), Bot("not a call"), Tool("c1") };
        Conversation.SanitizeToolMessagePairs(notAnAssistant);
        Assert.Equal(2, notAnAssistant.Count);
        Assert.DoesNotContain(notAnAssistant, m => m.Role == "tool");
    }

    [Fact]
    public void SanitizeRemovesWholeGroupWhenToolResponsesIncomplete()
    {
        var messages = new List<ChatMessage>
        {
            Sys("s"),
            User("u"),
            new ChatMessage("assistant", "", new[] { Call("a"), Call("b") }),
            Tool("a"),
        };

        Conversation.SanitizeToolMessagePairs(messages);

        Assert.Equal(new[] { "system", "user" }, messages.Select(m => m.Role));
    }

    [Fact]
    public void SanitizeKeepsCompletePair()
    {
        var messages = new List<ChatMessage> { Sys("s"), User("u"), BotCalls("a"), Tool("a"), Bot("final") };
        Conversation.SanitizeToolMessagePairs(messages);
        Assert.Equal(new[] { "system", "user", "assistant", "tool", "assistant" }, messages.Select(m => m.Role));
    }

    [Fact]
    public void TrimKeepsEverySystemMessageAndWholeSegmentsOnly()
    {
        var messages = new List<ChatMessage> { Sys("persona") };
        for (int i = 0; i < 20; i++)
        {
            messages.Add(User("u" + i));
            messages.Add(BotCalls("c" + i));
            messages.Add(Tool("c" + i, "r" + i));
        }

        Conversation.TrimConversation(messages);

        Assert.Single(messages, m => m.Role == "system");
        Assert.Equal("persona", messages[0].Content);
        // 每个 assistant(tool_calls) 后面必须紧跟它自己的 tool 应答
        for (int index = 0; index < messages.Count; index++)
        {
            foreach (ToolCall call in messages[index].ToolCallsOrEmpty)
            {
                bool answered = messages.Skip(index + 1)
                    .TakeWhile(m => m.Role == "tool")
                    .Any(m => m.ToolCallId == call.Id);
                Assert.True(answered, "段被拆散：" + call.Id);
            }
        }
        Assert.True(messages.Count(m => m.Role != "system") <= Conversation.KeepSegments * 3);
    }

    [Fact]
    public void TrimLeavesShortHistoryUntouched()
    {
        var messages = Enumerable.Range(0, Conversation.TrimThreshold)
            .Select(i => i % 2 == 0 ? User("u" + i) : Bot("b" + i))
            .ToList();
        int before = messages.Count;

        Conversation.TrimConversation(messages);

        Assert.Equal(before, messages.Count);
    }

    [Fact]
    public void TokenEstimationMatchesTheCsharpFormula()
    {
        Assert.Equal(1200, Conversation.EstimateTokens(Array.Empty<ChatMessage>()));
        Assert.Equal(1210, Conversation.EstimateTokens(new[] { User("abcdefgh") }));
        Assert.Equal(1288, Conversation.EstimateTokens(new[]
        {
            new ChatMessage("assistant", "", new[] { new ToolCall("x", Arguments: "{}{}") }),
        }));
    }

    [Fact]
    public void RequestLevelTrimStopsAtMinMessagesAndKeepsSystem()
    {
        var filler = new string('x', 20_000);
        var messages = new List<ChatMessage>
        {
            Sys("s"), User(filler), Bot(filler), User(filler), Bot(filler), User("last"),
        };

        IReadOnlyList<ChatMessage> request = Conversation.BuildRequestMessages(messages);

        Assert.True(
            request.Count <= Conversation.MinMessages + 2 ||
            Conversation.EstimateTokens(request) <= Conversation.TokenBudget);
        Assert.Equal("s", request[0].Content);
        Assert.Equal(6, messages.Count); // 原始历史不被请求级裁剪改动
    }

    [Fact]
    public void RequestLevelTrimLeavesNoDanglingToolPairAndIsIdempotent()
    {
        var messages = new List<ChatMessage>
        {
            Sys("s"), User("u0"), BotCalls("c1"), Tool("c1"), User("u1"), Bot("done"),
        };

        IReadOnlyList<ChatMessage> request = Conversation.BuildRequestMessages(messages);
        IReadOnlyList<ChatMessage> again = Conversation.BuildRequestMessages(request);

        Assert.Equal(request.Select(m => m.Role), again.Select(m => m.Role));
    }

    // ---------- 翻页 ----------

    [Theory]
    [InlineData(-1, 10, false)] // 未布局
    [InlineData(0, 0, false)] // 空列表
    [InlineData(6, 10, false)] // 还差 4 条，未到预取线
    [InlineData(7, 10, true)] // 距离最旧 3 条
    [InlineData(9, 10, true)]
    public void ShouldLoadOlderBoundaries(int lastVisibleIndex, int itemCount, bool expected) =>
        Assert.Equal(expected, ChatPaging.ShouldLoadOlder(lastVisibleIndex, itemCount));

    // ---------- 曲库快照 ----------

    [Fact]
    public void SnapshotFormatsAllSectionsInOrder()
    {
        string text = LibrarySnapshotRules.Build(
            songCount: 120,
            artistCount: 8,
            albumCount: 15,
            artists: new[]
            {
                new SnapshotArtist("周杰伦", 40),
                new SnapshotArtist("", 5), // 空名过滤
                new SnapshotArtist("林俊杰", 30),
                new SnapshotArtist("陈奕迅", 20),
            },
            albums: new[]
            {
                new SnapshotAlbum("叶惠美", 12),
                new SnapshotAlbum("", 3),
                new SnapshotAlbum("第二天堂", 9),
            },
            topSongs: new[]
            {
                new SnapshotSong(1, "夜曲", "周杰伦"),
                new SnapshotSong(2, "江南", "林俊杰"),
            },
            recentSongs: new[]
            {
                new SnapshotSong(1, "夜曲", "周杰伦"), // 与常听重复，剔除
                new SnapshotSong(3, "十年", "陈奕迅"),
                new SnapshotSong(4, "富士山下", "陈奕迅"),
            });

        Assert.Equal(
            "概览:120曲/8艺人/15专辑\n" +
            "艺人:周杰伦(40),林俊杰(30),陈奕迅(20)\n" +
            "专辑:《叶惠美》(12),《第二天堂》(9)\n" +
            "常听:夜曲-周杰伦;江南-林俊杰\n" +
            "新增:十年-陈奕迅;富士山下-陈奕迅\n",
            text);
    }

    [Fact]
    public void SnapshotOmitsEmptySections()
    {
        string text = LibrarySnapshotRules.Build(
            0, 0, 0,
            Array.Empty<SnapshotArtist>(),
            Array.Empty<SnapshotAlbum>(),
            Array.Empty<SnapshotSong>(),
            Array.Empty<SnapshotSong>());

        Assert.Equal("概览:0曲/0艺人/0专辑\n", text);
    }

    // ---------- 人格词库 ----------

    private sealed class FakeWordSource : CatClawMusic.Core.Abstractions.IYukiWordSource
    {
        private readonly IReadOnlyList<WordPair> _matches;
        private readonly IReadOnlyList<WordPair> _random;
        public bool Throw { get; init; }

        public FakeWordSource(IReadOnlyList<WordPair>? matches = null, IReadOnlyList<WordPair>? random = null)
        {
            _matches = matches ?? Array.Empty<WordPair>();
            _random = random ?? Array.Empty<WordPair>();
        }

        public IReadOnlyList<WordPair> Matches(string message, int limit)
        {
            if (Throw) throw new InvalidOperationException("db 坏了");
            return _matches;
        }

        public IReadOnlyList<WordPair> Random(int limit)
        {
            if (Throw) throw new InvalidOperationException("db 坏了");
            return _random.Take(limit).ToList();
        }
    }

    [Fact]
    public void YukiPrefersLongestTrigger()
    {
        var source = new FakeWordSource(
            matches: new[] { new WordPair("你好", "你好喵"), new WordPair("你好呀", "你好呀喵~") },
            random: new[] { new WordPair("随便", "随便喵") });
        var library = new YukiWordLibrary(source, new Random(7));

        Assert.Equal("你好呀喵~", library.Reply("你好呀!"));
    }

    [Fact]
    public void YukiFallsBackToRandomReplyAndAppliesPlaceholders()
    {
        var source = new FakeWordSource(
            matches: Array.Empty<WordPair>(),
            random: new[] { new WordPair("在吗", "在的喵，{me}是{name}的助手{segment}") });
        var library = new YukiWordLibrary(source, new Random(1));

        Assert.Equal("在的喵，yuki是你的助手", library.Reply("今天天气不错"));
    }

    [Fact]
    public void YukiReturnsNullWhenSourceUnavailableOrThrowing()
    {
        Assert.Null(new YukiWordLibrary(null).Reply("你好"));
        Assert.Null(new YukiWordLibrary(new FakeWordSource { Throw = true }).Reply("你好"));
        Assert.Equal("", new YukiWordLibrary(new FakeWordSource { Throw = true }).KnowledgePrompt());
        Assert.Equal("", new YukiWordLibrary(null).KnowledgePrompt());
    }

    [Fact]
    public void YukiKnowledgePromptFormatsSamples()
    {
        var source = new FakeWordSource(random: new[] { new WordPair("在吗", "在的喵") });
        string prompt = new YukiWordLibrary(source).KnowledgePrompt(5);

        Assert.Contains("【Yuki 人格对话风格参考", prompt);
        Assert.Contains("用户：在吗", prompt);
        Assert.Contains("Yuki：在的喵", prompt);
    }

    [Fact]
    public void YukiApplyPlaceholdersRemovesUnknownSlots()
    {
        Assert.Equal("yuki 是 你的", YukiWordLibrary.ApplyPlaceholders("{me} 是 {name}的"));
        Assert.Equal("纯文本", YukiWordLibrary.ApplyPlaceholders("纯文本{不认识的占位}"));
    }
}
