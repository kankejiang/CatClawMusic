using CatClawMusic.Core.Abstractions;
using CatClawMusic.Data.Remote;
using Xunit;

namespace CatClawMusic.Tests.Data;

public sealed class RemoteCacheServiceTests
{
    [Fact]
    public async Task StatsSeparatesKindsAndClearsAudioOnly()
    {
        using var test = new TestDatabase();
        var audioDir = Path.Combine(test.Paths.DataDirectory, "remote-cache");
        var lyricsDir = Path.Combine(audioDir, "lyrics");
        var coversDir = Path.Combine(test.Paths.CoversDirectory, "remote");
        Directory.CreateDirectory(audioDir);
        Directory.CreateDirectory(lyricsDir);
        Directory.CreateDirectory(coversDir);
        await File.WriteAllBytesAsync(Path.Combine(audioDir, "a.mp3"), new byte[100]);
        await File.WriteAllBytesAsync(Path.Combine(lyricsDir, "a.lrc"), new byte[20]);
        await File.WriteAllBytesAsync(Path.Combine(coversDir, "a.jpg"), new byte[30]);

        var service = new RemoteCacheService(test.Paths);
        var stats = await service.GetStatsAsync();
        Assert.Equal(100, stats.AudioBytes);
        Assert.Equal(20, stats.LyricsBytes);
        Assert.Equal(30, stats.CoverBytes);
        Assert.Equal(3, stats.TotalFiles);

        var afterAudio = await service.ClearAsync(RemoteCacheKind.Audio);
        Assert.Equal(0, afterAudio.AudioBytes);
        Assert.Equal(20, afterAudio.LyricsBytes);
        Assert.Equal(30, afterAudio.CoverBytes);
        Assert.False(File.Exists(Path.Combine(audioDir, "a.mp3")));
        Assert.True(File.Exists(Path.Combine(lyricsDir, "a.lrc")));

        var afterAll = await service.ClearAsync(RemoteCacheKind.All);
        Assert.Equal(0, afterAll.TotalBytes);
        Assert.False(File.Exists(Path.Combine(coversDir, "a.jpg")));
    }
}
