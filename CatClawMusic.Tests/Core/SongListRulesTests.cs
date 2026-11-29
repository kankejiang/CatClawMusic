using CatClawMusic.Core.Library;
using CatClawMusic.Core.Models;
using Xunit;

namespace CatClawMusic.Tests.Core;

public class SongListRulesTests
{
    private sealed record Row(string Title, string Artist, string Album, int Duration, long DateAdded, int Id);

    private static readonly List<Row> Rows = new()
    {
        new("夜航", "陈婧霏", "夜航西飞", 240, 100, 1),
        new("Blue", "Alpha", "First", 90, 200, 2),
        new("Hello", "beta", "Second", 300, 300, 3),
    };

    private static SongSortFields Fields(Row r) => new(r.Title, r.Artist, r.Album, r.Duration, r.DateAdded, r.Id);

    [Fact]
    public void QueryMatchesTitleArtistOrAlbumIgnoringCase()
    {
        var byTitle = SongListRules.FilterAndSortSongs(Rows, SongSortKey.Title, "hello", null, Fields);
        Assert.Single(byTitle);
        Assert.Equal(3, byTitle[0].Id);

        var byArtist = SongListRules.FilterAndSortSongs(Rows, SongSortKey.Title, "ALPHA", null, Fields);
        Assert.Single(byArtist);
        Assert.Equal(2, byArtist[0].Id);

        var byAlbum = SongListRules.FilterAndSortSongs(Rows, SongSortKey.Title, "西飞", null, Fields);
        Assert.Single(byAlbum);
        Assert.Equal(1, byAlbum[0].Id);
    }

    [Fact]
    public void DurationDefaultsToDescendingAndCanBeOverridden()
    {
        var descending = SongListRules.FilterAndSortSongs(Rows, SongSortKey.Duration, "", null, Fields);
        Assert.Equal(new[] { 3, 1, 2 }, descending.Select(r => r.Id));

        var ascending = SongListRules.FilterAndSortSongs(Rows, SongSortKey.Duration, "", false, Fields);
        Assert.Equal(new[] { 2, 1, 3 }, ascending.Select(r => r.Id));
    }

    [Fact]
    public void TitleSortIsStableBySecondaryId()
    {
        var rows = new List<Row>
        {
            new("Same", "B", "", 1, 1, 5),
            new("Same", "A", "", 1, 1, 4),
            new("Alpha", "C", "", 1, 1, 6),
        };
        var sorted = SongListRules.FilterAndSortSongs(rows, SongSortKey.Title, "", false, Fields);
        Assert.Equal(new[] { 6, 4, 5 }, sorted.Select(r => r.Id));
    }

    [Fact]
    public void SourceFilterFollowsOrdinalContract()
    {
        Assert.True(SongSourceFilter.Local.Accepts(0));
        Assert.False(SongSourceFilter.Local.Accepts(1));
        Assert.True(SongSourceFilter.Network.Accepts(2));
        Assert.True(SongSourceFilter.All.Accepts(3));
    }

    [Fact]
    public void ConnectionFilterAlwaysKeepsLocalAndCache()
    {
        var rows = new List<(int Source, int Protocol)> { (0, 1), (1, 1), (2, 2), (3, 0) };
        var enabled = new HashSet<int> { 1 };
        var filtered = ConnectionFilter.FilterByEnabledProtocols(
            rows, enabled, r => r.Source, r => r.Protocol);
        Assert.Equal(3, filtered.Count);
        Assert.DoesNotContain(filtered, r => r.Source == 2);
    }

    [Fact]
    public void NetworkProtocolFilterExcludesLocal()
    {
        var rows = new List<(int Source, int Protocol)> { (0, 0), (1, 0), (1, 1) };
        var filtered = NetworkProtocolRules.FilterByNetworkProtocol(
            rows, NetworkProtocolFilter.WebDAV, r => r.Protocol, r => r.Source);
        Assert.Single(filtered);
        Assert.Equal(1, filtered[0].Source);
    }
}
