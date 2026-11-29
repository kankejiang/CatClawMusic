using CatClawMusic.Core.Library;
using Xunit;

namespace CatClawMusic.Tests.Core;

/// <summary>
/// 远程侧车规则：窄歌词集合（.lrc/.ttml）、封面集合、大小写/URL/反斜杠、父目录参与配对键。
/// </summary>
public sealed class SidecarRulesTests
{
    // ---------- 扩展名集合 ----------

    [Theory]
    [InlineData("song.lrc", true)]
    [InlineData("SONG.LRC", true)]
    [InlineData("song.ttml", true)]
    [InlineData("Song.Ttml", true)]
    [InlineData("dir/song.Lrc", true)]
    [InlineData("https://host/a/song.lrc?sign=1", true)]
    [InlineData("song.xml", false)] // Android 远程集合故意不含本地宽集合
    [InlineData("song.krc", false)]
    [InlineData("song.qrc", false)]
    [InlineData("song.txt", false)]
    [InlineData("song", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsLyricsSidecarFollowsNarrowRemoteSet(string? name, bool expected) =>
        Assert.Equal(expected, SidecarRules.IsLyricsSidecar(name));

    [Theory]
    [InlineData("cover.jpg", true)]
    [InlineData("COVER.JPG", true)]
    [InlineData("cover.jpeg", true)]
    [InlineData("cover.png", true)]
    [InlineData("cover.webp", true)]
    [InlineData("cover.bmp", true)]
    [InlineData("https://host/a/cover.PNG?x=1", true)]
    [InlineData("cover.gif", false)]
    [InlineData("cover", false)]
    [InlineData(null, false)]
    public void IsImageSidecarRecognisesImageExtensions(string? name, bool expected) =>
        Assert.Equal(expected, SidecarRules.IsImageSidecar(name));

    // ---------- 扩展名解析 ----------

    [Theory]
    [InlineData("a.LRC", "lrc")]
    [InlineData("a.tar.gz", "gz")]
    [InlineData("noext", "")]
    [InlineData("a.", "")]
    [InlineData("dir/a.FLAC?sign=1", "flac")]
    [InlineData("a.lrc#fragment", "lrc")]
    [InlineData(@"C:\music\a.MP3", "mp3")]
    [InlineData("https://host/a/b/aiff", "")]
    [InlineData(null, "")]
    public void ExtensionOfIsLowercaseWithoutDot(string? nameOrPath, string expected) =>
        Assert.Equal(expected, SidecarRules.ExtensionOf(nameOrPath));

    // ---------- 配对键 ----------

    [Fact]
    public void SidecarKeyIncludesParentDirectory()
    {
        Assert.Equal("/music/专辑/song", SidecarRules.SidecarKey("/music/专辑", "song.lrc"));

        // 同名文件在不同专辑下必须是不同的键
        string albumA = SidecarRules.SidecarKey("/music/A", "song.lrc");
        string albumB = SidecarRules.SidecarKey("/music/B", "song.lrc");
        Assert.NotEqual(albumA, albumB);
    }

    [Fact]
    public void SidecarKeyIgnoresExtensionAndCase()
    {
        Assert.Equal(
            SidecarRules.SidecarKey("/music", "song.lrc"),
            SidecarRules.SidecarKey("/music", "song.FLAC"));
    }

    [Theory]
    [InlineData("/music/", "song.lrc", "/music/song")]
    [InlineData(@"C:\music\", "song.flac", "C:/music/song")]
    [InlineData("/", "song.lrc", "/song")]
    [InlineData("", "song.lrc", "song")] // Windows 便利化：无父目录时不加前导斜杠
    [InlineData("/music", "", "")]
    public void SidecarKeyNormalisesParentDirectory(string parentDir, string fileName, string expected) =>
        Assert.Equal(expected, SidecarRules.SidecarKey(parentDir, fileName));

    [Fact]
    public void SidecarKeyKeepsDotsInTitle()
    {
        Assert.Equal("/music/01. Intro", SidecarRules.SidecarKey("/music", "01. Intro.flac"));
    }

    [Theory]
    [InlineData("/music/song.mp3", "/music/song")]
    [InlineData(@"C:\music\song.flac", "C:/music/song")]
    [InlineData("/song.lrc", "/song")]
    [InlineData("https://host/a/song.flac?sig=1", "https://host/a/song")]
    [InlineData("song.lrc", "song")]
    [InlineData("", "")]
    public void SidecarKeyPathOverloadMatchesParentAndName(string path, string expected) =>
        Assert.Equal(expected, SidecarRules.SidecarKey(path));

    [Fact]
    public void LastSegmentStripsQueryAndBackslashes()
    {
        Assert.Equal("song.lrc", SidecarRules.LastSegment("/music/song.lrc?x=1"));
        Assert.Equal("song.flac", SidecarRules.LastSegment(@"C:\music\song.flac"));
        Assert.Equal("song", SidecarRules.LastSegment("/music/song/"));
        Assert.Equal("", SidecarRules.LastSegment(null!));
    }
}
