using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.AI;
using CatClawMusic.Data;
using CatClawMusic.Data.AI;
using Xunit;

namespace CatClawMusic.Tests.Data;

/// <summary>
/// AI 持久化：会话历史（SQLite <c>ChatMessageRecord</c>）与长期记忆（<c>ai_memory.json</c>）。
/// 会话表沿用既有 schema（与 Android ChatDao 同列），记忆文件键名与桌面端/Android 互通。
/// </summary>
public sealed class AiStoreTests
{
    // ---------- 会话历史 ----------

    [Fact]
    public async Task ConversationAppendAndPaginateOldToNew()
    {
        using var test = new TestDatabase();
        var store = new SqliteConversationStore(test.Db);

        long first = await store.AppendAsync("user", "m1");
        for (int i = 2; i <= 5; i++)
        {
            await store.AppendAsync(i % 2 == 0 ? "assistant" : "user", "m" + i);
        }

        Assert.True(first > 0);
        Assert.Equal(5, await store.CountAsync());

        IReadOnlyList<ConversationMessage> recent = await store.GetRecentAsync(3);
        Assert.Equal(new[] { "m3", "m4", "m5" }, recent.Select(message => message.Content));
        Assert.Equal("assistant", recent[1].Role); // m4
        Assert.True(recent[0].Timestamp > 0);

        IReadOnlyList<ConversationMessage> older = await store.GetOlderThanAsync(beforeId: 4, limit: 3);
        Assert.Equal(new[] { "m1", "m2", "m3" }, older.Select(message => message.Content));
    }

    [Fact]
    public async Task ConversationTrimKeepsNewestAndClearEmpties()
    {
        using var test = new TestDatabase();
        var store = new SqliteConversationStore(test.Db);

        for (int i = 1; i <= 6; i++) await store.AppendAsync("user", "m" + i);

        await store.TrimKeepingNewestAsync(2);

        Assert.Equal(2, await store.CountAsync());
        Assert.Equal(new[] { "m5", "m6" }, (await store.GetRecentAsync(10)).Select(m => m.Content));

        await store.ClearAsync();
        Assert.Equal(0, await store.CountAsync());
        Assert.Empty(await store.GetRecentAsync(10));
    }

    // ---------- 长期记忆 ----------

    private sealed class MemoryHarness : IDisposable
    {
        public MemoryHarness()
        {
            Root = TestPaths.TempDirectory("aimem");
            Paths = new AppPaths(Root);
            Store = new JsonAiMemoryStore(Paths);
        }

        public string Root { get; }
        public AppPaths Paths { get; }
        public JsonAiMemoryStore Store { get; }

        public JsonAiMemoryStore NewStore() => new(Paths);

        public void Dispose()
        {
            try { Directory.Delete(Root, recursive: true); } catch { /* 清理失败不影响结果 */ }
        }
    }

    [Fact]
    public async Task MemoryStartsEmptyWithExplicitPromptPlaceholder()
    {
        using var harness = new MemoryHarness();
        await harness.Store.LoadAsync();

        Assert.Empty(harness.Store.Items);
        Assert.Equal("（暂无记忆）", harness.Store.PromptText);
        Assert.False(File.Exists(harness.Store.FilePath));
    }

    [Fact]
    public async Task MemoryAddWritesCrossEndJsonAndClampsImportance()
    {
        using var harness = new MemoryHarness();
        await harness.Store.LoadAsync();

        Assert.False(await harness.Store.AddAsync("   "));
        Assert.True(await harness.Store.AddAsync("喜欢周杰伦", importance: 99));

        ChatMemoryItem item = Assert.Single(harness.Store.Items);
        Assert.Equal("喜欢周杰伦", item.Content);
        Assert.Equal(ChatMemoryRules.CategoryPreference, item.Category);
        Assert.Equal(ChatMemoryRules.MaxImportance, item.Importance);
        Assert.Contains("- [偏好] 喜欢周杰伦", harness.Store.PromptText);

        // 跨端交换格式：PascalCase 键（与 Android/MAUI 的 ai_memory.json 一致）
        string file = await File.ReadAllTextAsync(harness.Store.FilePath);
        Assert.Contains("\"Id\"", file);
        Assert.Contains("\"Category\"", file);
        Assert.Contains("\"Content\"", file);
        Assert.Contains("\"Importance\"", file);
        Assert.Contains("\"CreatedAt\"", file);
    }

    [Fact]
    public async Task MemoryPersistsAcrossStoreInstances()
    {
        using var harness = new MemoryHarness();
        await harness.Store.LoadAsync();
        await harness.Store.AddAsync("常听夜曲", ChatMemoryRules.CategoryHabit, 7);

        JsonAiMemoryStore reloaded = harness.NewStore();
        await reloaded.LoadAsync();

        ChatMemoryItem item = Assert.Single(reloaded.Items);
        Assert.Equal("常听夜曲", item.Content);
        Assert.Equal(ChatMemoryRules.CategoryHabit, item.Category);
        Assert.Equal(7, item.Importance);
    }

    [Fact]
    public async Task MemoryRemoveAndClear()
    {
        using var harness = new MemoryHarness();
        await harness.Store.LoadAsync();
        await harness.Store.AddAsync("a");
        await harness.Store.AddAsync("b");
        Assert.Equal(2, harness.Store.Items.Count);

        await harness.Store.RemoveAsync(harness.Store.Items[0].Id);
        Assert.Single(harness.Store.Items);

        await harness.Store.ClearAsync();
        Assert.Empty(harness.Store.Items);
        Assert.Equal("（暂无记忆）", harness.Store.PromptText);
    }

    [Fact]
    public async Task MemoryImportsJsonAndMarkdownBackups()
    {
        using var harness = new MemoryHarness();
        await harness.Store.LoadAsync();

        int fromJson = await harness.Store.ImportTextAsync(
            """[{"Id":"a1","Category":"habit","Content":"夜里听歌","Importance":6,"CreatedAt":1}]""");
        Assert.Equal(1, fromJson);
        Assert.Equal("夜里听歌", harness.Store.Items[0].Content);

        int fromMarkdown = await harness.Store.ImportTextAsync("- 喜欢周杰伦\n- 常听夜曲");
        Assert.Equal(2, fromMarkdown);
        Assert.Equal(new[] { "00000000", "00000001" }, harness.Store.Items.Select(item => item.Id));
    }

    [Fact]
    public async Task MemoryExportRoundTripsThroughImport()
    {
        using var harness = new MemoryHarness();
        await harness.Store.LoadAsync();
        await harness.Store.AddAsync("喜欢周杰伦", importance: 9);
        string exported = harness.Store.ExportText();

        await harness.Store.ClearAsync();
        Assert.Empty(harness.Store.Items);

        Assert.Equal(1, await harness.Store.ImportTextAsync(exported));
        Assert.Equal("喜欢周杰伦", Assert.Single(harness.Store.Items).Content);
    }

    [Fact]
    public async Task MemoryAbsorbsExtractionAndIgnoresGarbage()
    {
        using var harness = new MemoryHarness();
        await harness.Store.LoadAsync();

        Assert.Equal(0, await harness.Store.AbsorbExtractionAsync("不是 JSON"));
        int absorbed = await harness.Store.AbsorbExtractionAsync(
            """
            ```json
            [{"category":"preference","content":"喜欢周杰伦","importance":8},
             {"category":"habit","content":"常用夜间模式","importance":6},
             {"content":""}]
            ```
            """);

        Assert.Equal(2, absorbed);
        Assert.Equal(2, harness.Store.Items.Count);
        Assert.Equal("喜欢周杰伦", harness.Store.Items[0].Content);
    }

    [Fact]
    public async Task MemoryRecordBuffersConversationAndSkipsToolMessages()
    {
        using var harness = new MemoryHarness();
        await harness.Store.LoadAsync();

        Assert.False(harness.Store.Record("tool", "工具输出"));
        Assert.False(harness.Store.Record("user", "   "));

        bool triggered = false;
        for (int i = 0; i < 20; i++)
        {
            triggered = harness.Store.Record(i % 2 == 0 ? "user" : "assistant", "消息" + i);
        }
        Assert.True(triggered); // 攒够 20 条（CHUNK_SIZE * 2）

        harness.Store.DropPending();
        for (int i = 0; i < 19; i++) Assert.False(harness.Store.Record("user", "m" + i));
    }

    [Fact]
    public async Task MemoryExtractAsksModelThenAbsorbsAndClearsBuffer()
    {
        using var harness = new MemoryHarness();
        await harness.Store.LoadAsync();
        for (int i = 0; i < 5; i++) harness.Store.Record(i % 2 == 0 ? "user" : "assistant", "对话" + i);

        string? seenSystem = null;
        string? seenUser = null;
        int absorbed = await harness.Store.ExtractWithAsync((system, user, _) =>
        {
            seenSystem = system;
            seenUser = user;
            return Task.FromResult("""[{"content":"喜欢周杰伦","importance":8}]""");
        });

        Assert.Equal(1, absorbed);
        Assert.Contains("user_profile", seenSystem);
        Assert.Contains("【已有记忆】", seenUser);
        Assert.Contains("对话4", seenUser);
        Assert.Equal("喜欢周杰伦", Assert.Single(harness.Store.Items).Content);

        // 缓冲已清空：立刻再提炼一次不会吸收任何东西，也不会再问模型
        bool askedAgain = false;
        Assert.Equal(0, await harness.Store.ExtractWithAsync((_, _, _) =>
        {
            askedAgain = true;
            return Task.FromResult("[]");
        }));
        Assert.False(askedAgain);
    }

    [Fact]
    public async Task MemoryExtractConvergesModelFailure()
    {
        using var harness = new MemoryHarness();
        await harness.Store.LoadAsync();
        for (int i = 0; i < 5; i++) harness.Store.Record("user", "对话" + i);

        int absorbed = await harness.Store.ExtractWithAsync(
            (_, _, _) => throw new InvalidOperationException("模型挂了"));

        Assert.Equal(0, absorbed);
        Assert.Empty(harness.Store.Items);
    }
}
