using System.Text.Json;
using CatClawMusic.Core.Models;
using CatClawMusic.Core.Remote;
using CatClawMusic.Data.Remote;
using Xunit;

namespace CatClawMusic.Tests.Data;

public sealed class RemoteExtensionTests
{
    [Fact]
    public void SmbPathSplitsShareAndBuildsUnc()
    {
        var profile = new ConnectionProfile
        {
            Protocol = ProtocolType.SMB,
            Host = "nas.local",
            BasePath = "/music/专辑",
            UserName = "demo",
        };
        Assert.Equal("nas.local", SmbPath.NormalizeHost(profile.Host));
        var (share, relative) = SmbPath.Split(profile);
        Assert.Equal("music", share);
        Assert.Equal("专辑", relative);
        Assert.Equal(@"\\nas.local\music", SmbPath.UncRoot(profile));
        Assert.Equal(@"\\nas.local\music\专辑\song.mp3",
            SmbPath.UncPath(profile, "专辑/song.mp3"));
        Assert.Equal("smb://nas.local:445/music/专辑", SmbPath.Display(profile));
    }

    [Fact]
    public void SmbPathHonorsExplicitShareName()
    {
        var profile = new ConnectionProfile
        {
            Protocol = ProtocolType.SMB,
            Host = "smb://nas.local:445/share",
            ShareName = "music",
            BasePath = "专辑",
        };
        Assert.Equal("nas.local", SmbPath.NormalizeHost(profile.Host));
        Assert.Equal("music", SmbPath.Split(profile).Share);
        Assert.Equal(@"\\nas.local\music\专辑", SmbPath.UncPath(profile));
        Assert.Equal("music/专辑/song.mp3", SmbPath.RemoteId(profile, "专辑/song.mp3"));
    }

    [Theory]
    [InlineData("""
        {"lyricsList":{"structuredLyrics":[{"line":[
          {"start":1234,"value":"第一行"},{"start":5678,"value":"第二行"}]}]}}
        """, "[00:01.234]第一行\n[00:05.678]第二行")]
    [InlineData("""
        {"lyricsList":{"lyrics":[{"value":"[00:01.000]内联歌词"}]}}
        """, "[00:01.000]内联歌词")]
    [InlineData("""
        {"lyrics":{"value":"[00:01.000]旧版歌词"}}
        """, "[00:01.000]旧版歌词")]
    public void ParsesThreeSubsonicLyricsShapes(string json, string expected)
    {
        using var document = JsonDocument.Parse(json);
        Assert.Equal(expected, SubsonicClient.ParseLyrics(document.RootElement));
    }
}
