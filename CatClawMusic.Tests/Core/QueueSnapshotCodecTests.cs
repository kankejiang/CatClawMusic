using CatClawMusic.Core.Models;
using CatClawMusic.Core.Playback;
using Xunit;

namespace CatClawMusic.Tests.Core;

public class QueueSnapshotCodecTests
{
    [Fact]
    public void RoundTripsTabsNewlinesAndMode()
    {
        var queue = new PlayQueue();
        queue.SetSongs(new[]
        {
            new Song { Id = 7, Title = "A\tB", Artist = "C\nD", Album = "E\\F", DurationSeconds = 123, FilePath = @"D:\Music\a.mp3", CoverArtPath = @"D:\c.png" },
            new Song { Id = 8, Title = "第二首", Artist = "歌手", Album = "专辑", DurationSeconds = 45, FilePath = "/m/a.flac" },
        });
        queue.SelectAt(1);
        queue.PlayMode = PlayMode.ListRepeat;

        string encoded = QueueSnapshotCodec.Encode(queue.Snapshot());
        var decoded = QueueSnapshotCodec.Decode(encoded);

        Assert.Equal(2, decoded.Songs.Count);
        Assert.Equal(1, decoded.CurrentIndex);
        Assert.Equal(PlayMode.ListRepeat, decoded.Mode);
        Assert.Equal("A\tB", decoded.Songs[0].Title);
        Assert.Equal("C\nD", decoded.Songs[0].Artist);
        Assert.Equal("E\\F", decoded.Songs[0].Album);
        Assert.Equal(123, decoded.Songs[0].DurationSeconds);
    }

    [Fact]
    public void InvalidHeaderReturnsEmptyQueue()
    {
        var snapshot = QueueSnapshotCodec.Decode("not-a-queue");
        Assert.Empty(snapshot.Songs);
        Assert.Equal(-1, snapshot.CurrentIndex);
        Assert.Equal(PlayMode.ListRepeat, snapshot.Mode);
    }

    [Fact]
    public void NeteaseExpiringUrlIsRewrittenToOuterPlaceholder()
    {
        var queue = new PlayQueue();
        queue.SetSongs(new[]
        {
            new Song
            {
                Id = 1,
                Title = "x",
                FilePath = "https://m701.music.126.net/2026/abc.mp3",
                RemoteId = "netease:12345",
            },
        });
        string encoded = QueueSnapshotCodec.Encode(queue.Snapshot());
        Assert.Contains("outer/url?id=12345.mp3", encoded);
        Assert.DoesNotContain("m701.music.126.net", encoded);
    }
}
