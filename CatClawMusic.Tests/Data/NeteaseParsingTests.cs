using System.Text.Json;
using System.Text.Json.Nodes;
using CatClawMusic.Data.Netease;
using Xunit;

namespace CatClawMusic.Tests.Data;

public sealed class NeteaseParsingTests
{
    [Fact]
    public void ParsesSearchSongAndPlaylistFields()
    {
        var song = JsonNode.Parse("""
            {
              "id": 123456,
              "name": "测试歌曲",
              "ar": [{"name": "歌手甲"}, {"name": "歌手乙"}],
              "al": {"name": "测试专辑", "picUrl": "http://p1.music.126.net/cover.jpg"},
              "dt": 245000,
              "fee": 1,
              "privilege": {"st": 0}
            }
            """) as JsonObject;
        var parsed = NeteaseApiClient.ParseSong(song);
        Assert.NotNull(parsed);
        Assert.Equal("123456", parsed!.Id);
        Assert.Equal("测试歌曲", parsed.Title);
        Assert.Equal("歌手甲 / 歌手乙", parsed.Artist);
        Assert.Equal("测试专辑", parsed.Album);
        Assert.Equal(245, parsed.DurationSeconds);
        Assert.Equal("https://p1.music.126.net/cover.jpg", parsed.CoverUrl);
        Assert.True(parsed.Vip);
        Assert.False(parsed.Blocked);
        Assert.Equal("04:05", parsed.DurationText);

        var playlist = JsonNode.Parse("""
            {"id": 7788, "name": "歌单", "coverImgUrl": "http://cover", "trackCount": 12, "playCount": 99}
            """) as JsonObject;
        var p = NeteaseApiClient.ParsePlaylist(playlist);
        Assert.NotNull(p);
        Assert.Equal("7788", p!.Id);
        Assert.Equal(12, p.SongCount);
        Assert.Equal("https://cover", p.CoverUrl);
    }

    [Fact]
    public void ParsesOfficialLyricsWithTranslation()
    {
        var root = JsonNode.Parse("""
            {
              "lrc": {"lyric": "[00:01.000]第一行"},
              "tlyric": {"lyric": "[00:01.000]First line"},
              "romalrc": {"lyric": "[00:01.000]Line one"}
            }
            """) as JsonObject;
        var lyrics = NeteaseApiClient.ParseLyrics(root);
        Assert.NotNull(lyrics);
        Assert.Equal("[00:01.000]第一行", lyrics!.Lrc);
        Assert.Equal("[00:01.000]First line", lyrics.Translation);
        Assert.Equal("[00:01.000]Line one", lyrics.Roma);
    }

    [Fact]
    public void PasswordUsesLowercaseMd5()
    {
        Assert.Equal("5f4dcc3b5aa765d61d8327deb882cf99",
            NeteaseWeapi.Md5HexLower("password"));
    }
}
