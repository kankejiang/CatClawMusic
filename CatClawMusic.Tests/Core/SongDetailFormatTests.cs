using CatClawMusic.Core.Models;
using Xunit;

namespace CatClawMusic.Tests.Core;

public sealed class SongDetailFormatTests
{
    [Fact]
    public void MissingValuesStayEmptyInsteadOfZero()
    {
        Assert.Equal("", SongDetailFormat.Duration(0));
        Assert.Equal("", SongDetailFormat.Bytes(0));
        Assert.Equal("", SongDetailFormat.Bitrate(0));
        Assert.Equal("", SongDetailFormat.Track(0));
        Assert.Equal("", SongDetailFormat.Year(0));
        Assert.Equal("", SongDetailFormat.Date(0));
        Assert.Equal("", SongDetailFormat.FileFormat(null));
    }

    [Fact]
    public void FormatsDurationBytesAndDate()
    {
        Assert.Equal("0:05", SongDetailFormat.Duration(5));
        Assert.Equal("1:02:03", SongDetailFormat.Duration(3723));
        Assert.Equal("1.0 KB", SongDetailFormat.Bytes(1024));
        Assert.Equal("1.5 MB", SongDetailFormat.Bytes(1572864));
        Assert.Equal("MP3", SongDetailFormat.FileFormat("https://x/y/a.mp3?token=1"));
        Assert.Equal("FLAC", SongDetailFormat.FileFormat(@"C:\Music\a.flac"));
    }

    [Fact]
    public void DateAcceptsSecondsAndLegacyMilliseconds()
    {
        var utc = TimeZoneInfo.Utc;
        Assert.Equal("2024-01-01", SongDetailFormat.Date(1704067200, utc));
        Assert.Equal("2024-01-01", SongDetailFormat.Date(1704067200000, utc));
    }

    [Fact]
    public void LyricsSourcePrefersSidecar()
    {
        Assert.Equal("file", SongDetailFormat.LyricsSource("/x/a.lrc"));
        Assert.Equal("embedded", SongDetailFormat.LyricsSource(null, true));
        Assert.Equal("", SongDetailFormat.LyricsSource("", false));
    }
}
