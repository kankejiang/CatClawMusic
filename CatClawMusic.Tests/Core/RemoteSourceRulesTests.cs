using CatClawMusic.Core.Models;
using Xunit;
using CatClawMusic.Core.Remote;

namespace CatClawMusic.Tests.Core;

public sealed class RemoteSourceRulesTests
{
    [Fact]
    public void BaseUrlUsesDefaultPortsAndTrimsTrailingSlash()
    {
        var webDav = new ConnectionProfile
        {
            Protocol = ProtocolType.WebDAV,
            Host = "nas.local",
            BasePath = "music/",
        };
        Assert.Equal("http://nas.local:80/music", webDav.BaseUrl());

        var secure = webDav with { UseHttps = true, BasePath = "/" };
        Assert.Equal("https://nas.local:443", secure.BaseUrl());

        var navidrome = new ConnectionProfile
        {
            Protocol = ProtocolType.Navidrome,
            Host = "nav.local",
            Port = 4535,
            BasePath = "/",
        };
        Assert.Equal("http://nav.local:4535", navidrome.BaseUrl());
    }

    [Theory]
    [InlineData("track.mp3", true)]
    [InlineData("TRACK.FLAC", true)]
    [InlineData("cover.jpg", false)]
    [InlineData("folder/中文歌.ogg?x=1", true)]
    public void RecognizesAudioFiles(string name, bool expected) =>
        Assert.Equal(expected, RemoteSourceRules.IsAudioFile(name));

    [Fact]
    public void DerivesTitleParentAndSidecarKey()
    {
        Assert.Equal("Dried Out", RemoteSourceRules.TitleFromFileName("/music/Dried Out.mp3"));
        Assert.Equal("/music", RemoteSourceRules.ParentDirectory("/music/Dried Out.mp3"));
        Assert.Equal("/", RemoteSourceRules.ParentDirectory("/track.flac"));
        Assert.Equal("/music/Dried Out", RemoteSourceRules.SidecarKey("/music/Dried Out.lrc"));
    }

    [Fact]
    public void RecognizesSidecars()
    {
        Assert.True(RemoteSourceRules.IsLyricsSidecar("song.lrc"));
        Assert.True(RemoteSourceRules.IsLyricsSidecar("song.TTML"));
        Assert.True(RemoteSourceRules.IsImageSidecar("folder/cover.webp"));
        Assert.False(RemoteSourceRules.IsImageSidecar("song.mp3"));
    }
}
