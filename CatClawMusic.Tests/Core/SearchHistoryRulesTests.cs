using CatClawMusic.Core.Settings;
using Xunit;

namespace CatClawMusic.Tests.Core;

public class SearchHistoryRulesTests
{
    [Fact]
    public void Add_PutsNewestFirst()
    {
        IReadOnlyList<string> result = SearchHistoryRules.Add(new[] { "周杰伦", "晴天" }, "夜曲");
        Assert.Equal(new[] { "夜曲", "周杰伦", "晴天" }, result);
    }

    [Fact]
    public void Add_DeduplicatesIgnoringCase_AndMovesToFront()
    {
        IReadOnlyList<string> result = SearchHistoryRules.Add(new[] { "Jay", "晴天" }, "jay");
        Assert.Equal(new[] { "jay", "晴天" }, result);
    }

    [Fact]
    public void Add_TrimsAndIgnoresBlank()
    {
        IReadOnlyList<string> result = SearchHistoryRules.Add(new[] { "晴天" }, "   ");
        Assert.Equal(new[] { "晴天" }, result);
    }

    [Fact]
    public void Add_CapsAtMaxEntries()
    {
        var history = new List<string>();
        for (int i = 0; i < 20; i++) history.Add($"q{i}");

        IReadOnlyList<string> result = SearchHistoryRules.Add(history, "new");
        Assert.Equal(SearchHistoryRules.MaxEntries, result.Count);
        Assert.Equal("new", result[0]);
    }

    [Fact]
    public void Add_TruncatesTooLongQuery()
    {
        string longQuery = new string('a', 120);
        IReadOnlyList<string> result = SearchHistoryRules.Add(Array.Empty<string>(), longQuery);
        Assert.Equal(SearchHistoryRules.MaxQueryLength, Assert.Single(result).Length);
    }

    [Fact]
    public void Sanitize_CleansPersistedList()
    {
        IReadOnlyList<string> result = SearchHistoryRules.Sanitize(new[] { " 晴天 ", "", "晴天", "夜曲" });
        Assert.Equal(new[] { "晴天", "夜曲" }, result);
    }

    [Fact]
    public void Add_WithNullHistory_ReturnsOnlyQuery()
    {
        IReadOnlyList<string> result = SearchHistoryRules.Add(history: null, "晴天");
        Assert.Equal(new[] { "晴天" }, result);
    }
}
