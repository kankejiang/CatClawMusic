using CatClawMusic.Core.Models;
using CatClawMusic.Core.Playback;
using Xunit;

namespace CatClawMusic.Tests.Core;

public class PlayQueueTests
{
    private static Song Song(int id) => new() { Id = id, Title = $"Song {id}", Artist = "A", Album = "B" };

    private static PlayQueue Queue(params int[] ids)
    {
        var queue = new PlayQueue(new Random(1234));
        queue.SetSongs(ids.Select(Song).ToList());
        return queue;
    }

    [Fact]
    public void NextFollowsOriginalOrderAndPreviousUsesHistory()
    {
        var queue = Queue(1, 2, 3);
        Assert.True(queue.SelectAt(0));
        Assert.Equal(2, queue.Next()!.Id);
        Assert.Equal(3, queue.Next()!.Id);
        Assert.Equal(2, queue.Previous()!.Id);
        Assert.Equal(1, queue.Previous()!.Id);
    }

    [Fact]
    public void ListRepeatWrapsAtEnd()
    {
        var queue = Queue(1, 2, 3);
        queue.PlayMode = PlayMode.ListRepeat;
        queue.SelectAt(2);
        Assert.Equal(1, queue.Next()!.Id);
    }

    [Fact]
    public void SequentialStopsAtEnd()
    {
        var queue = Queue(1);
        queue.PlayMode = PlayMode.Sequential;
        queue.SelectAt(0);
        Assert.Null(queue.Next());
        Assert.Equal(1, queue.CurrentSong!.Id);
    }

    [Fact]
    public void SingleRepeatReturnsCurrent()
    {
        var queue = Queue(1, 2);
        queue.PlayMode = PlayMode.SingleRepeat;
        queue.SelectAt(0);
        Assert.Equal(1, queue.Next()!.Id);
        Assert.Equal(1, queue.CurrentSong!.Id);
    }

    [Fact]
    public void MoveSongKeepsCurrentSongByReference()
    {
        var queue = Queue(1, 2, 3);
        queue.SelectAt(1);
        Assert.True(queue.MoveSong(1, 2));
        Assert.Equal(2, queue.CurrentSong!.Id);
        Assert.Equal(3, queue.Songs()[1].Id);
        Assert.Equal(2, queue.Songs()[2].Id);
    }

    [Fact]
    public void RemoveCurrentMovesToNextAtSamePosition()
    {
        var queue = Queue(1, 2, 3);
        queue.SelectAt(1);
        Assert.True(queue.RemoveSong(2));
        Assert.Equal(3, queue.CurrentSong!.Id);
    }

    [Fact]
    public void AddNextInsertsAfterCurrent()
    {
        var queue = Queue(1, 2, 3);
        queue.SelectAt(0);
        queue.AddNext(Song(99));
        Assert.Equal(new[] { 1, 99, 2, 3 }, queue.Songs().Select(s => s.Id));
    }

    [Fact]
    public void AppendAllDoesNotMoveCurrent()
    {
        var queue = Queue(1, 2);
        queue.SelectAt(0);
        queue.AppendAll(new[] { Song(3) });
        Assert.Equal(1, queue.CurrentSong!.Id);
        Assert.Equal(3, queue.Songs()[2].Id);
    }

    [Fact]
    public void RestorePersistedKeepsOrderAndIndex()
    {
        var queue = new PlayQueue(new Random(1234));
        queue.RestorePersisted(new[] { Song(3), Song(1), Song(2) }, 1, PlayMode.Shuffle);
        Assert.Equal(PlayMode.Shuffle, queue.PlayMode);
        Assert.Equal(3, queue.Songs()[0].Id);
        Assert.Equal(1, queue.CurrentSong!.Id);
    }

    [Fact]
    public void ShuffleModeCyclesWithoutRepeatingUntilWrapped()
    {
        var queue = new PlayQueue(new Random(42));
        queue.SetSongs(Enumerable.Range(1, 5).Select(Song).ToList());
        queue.PlayMode = PlayMode.Shuffle;
        queue.SelectAt(0);
        int first = queue.CurrentSong!.Id;
        var ids = new List<int> { first };
        for (int i = 0; i < 4; i++) ids.Add(queue.Next()!.Id);
        Assert.Equal(5, ids.Distinct().Count());
        Assert.Equal(first, queue.Next()!.Id);
    }

    [Fact]
    public void UpcomingHonorsSequentialStop()
    {
        var queue = Queue(1, 2, 3);
        queue.PlayMode = PlayMode.Sequential;
        queue.SelectAt(1);
        Assert.Single(queue.UpcomingSongs(5));
        Assert.Equal(3, queue.PeekNextSong()!.Id);
    }
}
