using System.Security.Cryptography;
using CatClawMusic.Core.AI;
using CatClawMusic.Data.AI;
using Microsoft.Data.Sqlite;
using Xunit;

namespace CatClawMusic.Tests.Data;

/// <summary>
/// Yuki 人格词库 <c>wordlib.db</c> 数据源：SQL 与 Android 对齐（LIKE 子串 + Trigger 长度降序 + LIMIT、
/// ORDER BY RANDOM()）、limit 钳位 1..1000、缺失/坏库/缺表返回空不抛、Dispose 语义；
/// 以及 YukiWordLibrary.Reply / KnowledgePrompt 的端到端（真实临时 SQLite 文件）；
/// 资产存在性 + 构建输出复制 + 与 Android 资产字节一致。
/// </summary>
public sealed class YukiWordSourceTests
{
    private sealed class TempDir : IDisposable
    {
        public TempDir() => Root = TestPaths.TempDirectory("yuki-wordlib");

        public string Root { get; }

        public void Dispose()
        {
            try { Directory.Delete(Root, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 临时目录清理失败不影响测试结论。
            }
        }
    }

    private static string CreateWordLib(string directory, params (string Trigger, string Reply)[] rows)
    {
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, SqliteWordSource.DatabaseFileName);
        using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder { DataSource = path }.ToString());
        connection.Open();
        using (SqliteCommand create = connection.CreateCommand())
        {
            create.CommandText = """
                CREATE TABLE WordEntry (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Trigger TEXT,
                    Reply TEXT
                )
                """;
            create.ExecuteNonQuery();
        }
        using var transaction = connection.BeginTransaction();
        foreach ((string trigger, string reply) in rows)
        {
            using SqliteCommand insert = connection.CreateCommand();
            insert.Transaction = transaction;
            insert.CommandText = "INSERT INTO WordEntry(Trigger, Reply) VALUES($trigger, $reply)";
            insert.Parameters.AddWithValue("$trigger", trigger);
            insert.Parameters.AddWithValue("$reply", reply);
            insert.ExecuteNonQuery();
        }
        transaction.Commit();
        return path;
    }

    // ── Matches：LIKE 子串 + 最长触发词优先 + LIMIT ─────────────────────────

    [Fact]
    public void MatchesFindsSubstringHitsOrderedByTriggerLengthDescending()
    {
        using var temp = new TempDir();
        string path = CreateWordLib(temp.Root,
            ("你好", "最短"),
            ("你好呀", "中间"),
            ("你好呀呀", "最长"),
            ("再见", "不命中"));
        using var source = new SqliteWordSource(path);

        IReadOnlyList<WordPair> matches = source.Matches("你好呀呀，今天怎么样", 50);

        Assert.Equal(3, matches.Count);
        Assert.Equal(new[] { "你好呀呀", "你好呀", "你好" }, matches.Select(pair => pair.Trigger));
        Assert.Equal(new[] { "最长", "中间", "最短" }, matches.Select(pair => pair.Reply));
    }

    [Fact]
    public void MatchesHonorsLimitAndClampsIt()
    {
        using var temp = new TempDir();
        string path = CreateWordLib(temp.Root,
            ("a", "1"), ("aa", "2"), ("aaa", "3"), ("aaaa", "4"));
        using var source = new SqliteWordSource(path);

        Assert.Equal(2, source.Matches("aaaa", 2).Count);
        Assert.Equal(new[] { "aaaa", "aaa" }, source.Matches("aaaa", 2).Select(pair => pair.Trigger));
        Assert.Single(source.Matches("aaaa", 0)); // 钳到下限 1
        Assert.Single(source.Matches("aaaa", -100));
        Assert.Equal(4, source.Matches("aaaa", 999_999).Count); // 命中只有 4 条
        Assert.Equal(SqliteWordSource.MinLimit, SqliteWordSource.ClampLimit(int.MinValue));
        Assert.Equal(SqliteWordSource.MaxLimit, SqliteWordSource.ClampLimit(int.MaxValue));
    }

    [Fact]
    public void MatchesEmptyOrWhitespaceMessageReturnsEmpty()
    {
        using var temp = new TempDir();
        string path = CreateWordLib(temp.Root, ("你好", "在呢"));
        using var source = new SqliteWordSource(path);

        Assert.Empty(source.Matches("", 10));
        Assert.Empty(source.Matches("   ", 10));
        Assert.Empty(source.Matches(" \r\n\t ", 10));
        Assert.Empty(source.Matches(null!, 10));
    }

    // ── Random ─────────────────────────────────────────────────────────────

    [Fact]
    public void RandomReturnsRequestedCountWithinClampedRange()
    {
        using var temp = new TempDir();
        string path = CreateWordLib(temp.Root,
            ("a", "1"), ("b", "2"), ("c", "3"), ("d", "4"), ("e", "5"), ("f", "6"));
        using var source = new SqliteWordSource(path);

        Assert.Equal(3, source.Random(3).Count);
        Assert.Single(source.Random(0)); // 钳到 1
        Assert.Single(source.Random(-100));
        Assert.Equal(6, source.Random(10_000).Count); // 超过表行数时返回全部
        IReadOnlyList<WordPair> sample = source.Random(3);
        Assert.All(sample, pair => Assert.False(string.IsNullOrWhiteSpace(pair.Trigger)));
        Assert.All(sample, pair => Assert.False(string.IsNullOrWhiteSpace(pair.Reply)));
    }

    // ── 缺失 / 坏库 / 缺表 / Dispose ───────────────────────────────────────

    [Fact]
    public void MissingDatabaseReturnsEmptyWithoutThrowing()
    {
        using var temp = new TempDir();
        string path = Path.Combine(temp.Root, "not-there", SqliteWordSource.DatabaseFileName);
        using var source = new SqliteWordSource(path);

        Assert.False(source.IsAvailable);
        Assert.Empty(source.Matches("你好", 10));
        Assert.Empty(source.Random(10));
        Assert.NotNull(source.LastError);
        Assert.Contains("不存在", source.LastError!, StringComparison.Ordinal);
    }

    [Fact]
    public void BrokenDatabaseReturnsEmptyWithoutThrowing()
    {
        using var temp = new TempDir();
        string path = Path.Combine(temp.Root, SqliteWordSource.DatabaseFileName);
        File.WriteAllText(path, "this is not a sqlite database");
        using var source = new SqliteWordSource(path);

        Assert.True(source.IsAvailable); // 文件在，但打不开
        Assert.Empty(source.Matches("你好", 10));
        Assert.Empty(source.Random(10));
        Assert.NotNull(source.LastError);
    }

    [Fact]
    public void DatabaseWithoutWordEntryTableReturnsEmpty()
    {
        using var temp = new TempDir();
        string path = Path.Combine(temp.Root, SqliteWordSource.DatabaseFileName);
        using (var connection = new SqliteConnection(
                   new SqliteConnectionStringBuilder { DataSource = path }.ToString()))
        {
            connection.Open();
            using SqliteCommand create = connection.CreateCommand();
            create.CommandText = "CREATE TABLE Other(Id INTEGER PRIMARY KEY, Value TEXT)";
            create.ExecuteNonQuery();
        }
        using var source = new SqliteWordSource(path);

        Assert.Empty(source.Matches("你好", 10));
        Assert.Empty(source.Random(10));
        Assert.NotNull(source.LastError);
    }

    [Fact]
    public void DisposeMarksSourceUnavailable()
    {
        using var temp = new TempDir();
        string path = CreateWordLib(temp.Root, ("你好", "在呢"));
        var source = new SqliteWordSource(path);
        Assert.Single(source.Random(5));

        source.Dispose();

        Assert.False(source.IsAvailable);
        Assert.Empty(source.Matches("你好", 10));
        Assert.Empty(source.Random(10));
    }

    [Fact]
    public void QueriesAreSafeUnderParallelLoad()
    {
        using var temp = new TempDir();
        string path = CreateWordLib(temp.Root, ("你好", "在呢"), ("晚安", "早点睡"), ("谢谢", "不客气"));
        using var source = new SqliteWordSource(path);

        Parallel.For(0, 64, _ =>
        {
            Assert.NotEmpty(source.Matches("你好", 50));
            Assert.NotEmpty(source.Random(2));
        });
    }

    // ── YukiWordLibrary 端到端 ─────────────────────────────────────────────

    [Fact]
    public void ReplyEndToEndUsesLongestTriggerAndReplacesPlaceholders()
    {
        using var temp = new TempDir();
        string path = CreateWordLib(temp.Root,
            ("累", "只是有点累吧"),
            ("我好累", "{me}给你抱抱~{name}"));
        using var source = new SqliteWordSource(path);
        var library = new YukiWordLibrary(source, new Random(0));

        Assert.Equal("yuki给你抱抱~你", library.Reply("今天我好累啊"));
    }

    [Fact]
    public void ReplyFallsBackToRandomEntryWhenNoTriggerMatches()
    {
        using var temp = new TempDir();
        string path = CreateWordLib(temp.Root, ("天气", "今天也要开心哦"));
        using var source = new SqliteWordSource(path);
        var library = new YukiWordLibrary(source, new Random(0));

        Assert.Equal("今天也要开心哦", library.Reply("完全无关的一句话"));
    }

    [Fact]
    public void ReplyAndKnowledgePromptReturnNullOrEmptyWhenLibraryMissing()
    {
        using var temp = new TempDir();
        string path = Path.Combine(temp.Root, SqliteWordSource.DatabaseFileName);
        using var source = new SqliteWordSource(path);
        var library = new YukiWordLibrary(source);

        Assert.Null(library.Reply("你好"));
        Assert.Equal("", library.KnowledgePrompt());
    }

    [Fact]
    public void KnowledgePromptEndToEndUsesSampleSizeAndPlaceholders()
    {
        using var temp = new TempDir();
        string path = CreateWordLib(temp.Root,
            ("你好", "{me}在呢~"),
            ("晚安", "晚安，{name}"),
            ("谢谢", "不客气啦"),
            ("再见", "下次见"),
            ("唱歌", "想听什么呀"));
        using var source = new SqliteWordSource(path);
        var library = new YukiWordLibrary(source, new Random(0));

        string prompt = library.KnowledgePrompt(2);

        Assert.Contains("【Yuki 人格对话风格参考", prompt, StringComparison.Ordinal);
        Assert.Equal(2, CountOccurrences(prompt, "用户："));
        Assert.Equal(2, CountOccurrences(prompt, "Yuki："));
        Assert.DoesNotContain("{me}", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("{name}", prompt, StringComparison.Ordinal);

        string all = library.KnowledgePrompt(1000); // sampleSize > 表行数 → 全部 5 条
        Assert.Equal(5, CountOccurrences(all, "用户："));
    }

    // ── 资产存在性 / 与 Android 字节一致 / 真实词库可读 ─────────────────────

    [Fact]
    public void WordLibraryAssetExistsInRepositoryAndBuildOutput()
    {
        string repoAsset = Path.Combine(
            TestPaths.RepoRoot, "CatClawMusic.Data", "Assets", SqliteWordSource.DatabaseFileName);
        Assert.True(File.Exists(repoAsset), "仓库缺少 CatClawMusic.Data/Assets/wordlib.db");
        Assert.True(new FileInfo(repoAsset).Length > 1024 * 1024, "词库资产过小，可能复制失败");

        string outputAsset = SqliteWordSource.DefaultDatabasePath();
        Assert.True(File.Exists(outputAsset), "构建输出缺少 Assets/wordlib.db（检查 Data csproj Content）");

        string androidAsset = Path.Combine(
            TestPaths.RepoRoot, "CatClawMusic.Android", "app", "src", "main", "assets",
            SqliteWordSource.DatabaseFileName);
        if (File.Exists(androidAsset))
            Assert.Equal(Sha256(androidAsset), Sha256(repoAsset));
    }

    [Fact]
    public void RealAssetWordLibraryIsReadable()
    {
        using var source = new SqliteWordSource();
        Assert.True(source.IsAvailable);
        Assert.Null(source.LastError);

        IReadOnlyList<WordPair> sample = source.Random(10);
        Assert.Equal(10, sample.Count);
        Assert.All(sample, pair => Assert.False(string.IsNullOrWhiteSpace(pair.Trigger)));
        Assert.All(sample, pair => Assert.False(string.IsNullOrWhiteSpace(pair.Reply)));

        IReadOnlyList<WordPair> matches = source.Matches("你好", 20);
        Assert.NotEmpty(matches);
        Assert.Equal(
            matches.OrderByDescending(pair => pair.Trigger.Length).Select(pair => pair.Trigger),
            matches.Select(pair => pair.Trigger));

        var library = new YukiWordLibrary(source);
        Assert.NotEmpty(library.KnowledgePrompt(5));
        Assert.NotNull(library.Reply("你好"));
    }

    private static int CountOccurrences(string text, string value)
    {
        int count = 0;
        int index = 0;
        while ((index = text.IndexOf(value, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += value.Length;
        }
        return count;
    }

    private static string Sha256(string path)
    {
        using FileStream stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }
}
