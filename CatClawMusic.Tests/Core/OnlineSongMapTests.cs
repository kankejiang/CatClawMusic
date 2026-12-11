using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Models;
using CatClawMusic.Core.Netease;
using Xunit;

namespace CatClawMusic.Tests.Core;

public class OnlineSongMapTests
{
    [Fact]
    public void SongIdFor_NegatesTrackId()
    {
        Assert.Equal(-186016, OnlineSongMap.SongIdFor("186016"));
        Assert.Equal(-1, OnlineSongMap.SongIdFor("0"));
        Assert.Equal(-1, OnlineSongMap.SongIdFor("-5"));
        Assert.Equal(-1, OnlineSongMap.SongIdFor("abc"));
        Assert.Equal(-1, OnlineSongMap.SongIdFor("99999999999999"));
        Assert.Equal(-1, OnlineSongMap.SongIdFor(null));
    }

    [Fact]
    public void RemoteId_RoundTrips()
    {
        string remoteId = OnlineSongMap.RemoteId("186016");
        Assert.Equal("netease:186016", remoteId);
        Assert.True(OnlineSongMap.IsNeteaseRemoteId(remoteId));
        Assert.Equal("186016", OnlineSongMap.TrackId(remoteId));
    }

    [Fact]
    public void TrackId_NonNeteaseRemoteIdIsEmpty()
    {
        Assert.False(OnlineSongMap.IsNeteaseRemoteId(null));
        Assert.False(OnlineSongMap.IsNeteaseRemoteId("webdav:42"));
        Assert.Equal("", OnlineSongMap.TrackId("webdav:42"));
    }

    [Fact]
    public void ToSong_MapsTrackAndStream()
    {
        var track = new OnlineTrack("186016", "晴天", "周杰伦", "叶惠美", 269, "https://cdn/cover.jpg", false, false);

        Song song = OnlineSongMap.ToSong(track, "https://cdn/stream.mp3", "/tmp/lyrics.lrc");

        Assert.Equal(-186016, song.Id);
        Assert.Equal("晴天", song.Title);
        Assert.Equal("周杰伦", song.Artist);
        Assert.Equal("叶惠美", song.Album);
        Assert.Equal(269, song.DurationSeconds);
        Assert.Equal("https://cdn/stream.mp3", song.FilePath);
        Assert.Equal("https://cdn/cover.jpg", song.CoverArtPath);
        Assert.Equal("/tmp/lyrics.lrc", song.LyricsPath);
        Assert.Equal(SongSource.Cache, song.Source);
        Assert.Equal(ProtocolType.WebDAV, song.Protocol);
        Assert.Equal("netease:186016", song.RemoteId);
    }
}
