using CatClawMusic.Data.Library;
using CatClawMusic.Data.Lyrics;
using CatClawMusic.Data.Repositories;
using Xunit;

namespace CatClawMusic.Tests.Data;

public class ScannerAndLyricsTests
{
    [Fact]
    public async Task ScanInsertsUpdatesRemovesAndFindsSidecarLyrics()
    {
        using var test = new TestDatabase();
        string music = TestPaths.TempDirectory("music");
        string audio = Path.Combine(music, "Artist - Title.mp3");
        string lrc = Path.ChangeExtension(audio, ".lrc");
        File.WriteAllBytes(audio, Array.Empty<byte>());
        File.WriteAllText(lrc, "[00:01.00]测试歌词");

        var scanner = new FileLibraryScanner(test.Db, test.Paths);
        var first = await scanner.ScanAsync(new[] { music });
        Assert.Equal(1, first.Scanned);
        Assert.Equal(1, first.Inserted);

        var songs = await new LibraryRepository(test.Db).GetSongsAsync();
        var song = Assert.Single(songs);
        Assert.Equal("Title", song.Title);
        Assert.Equal("Artist", song.Artist);
        Assert.Equal(lrc, song.LyricsPath);

        var second = await scanner.ScanAsync(new[] { music });
        Assert.Equal(1, second.Updated);

        var lyrics = await new LyricsService(test.Db).GetLyricsAsync(song);
        Assert.NotNull(lyrics);
        Assert.Equal("测试歌词", Assert.Single(lyrics!.Lines).Text);

        File.Delete(audio);
        File.Delete(lrc);
        var third = await scanner.ScanAsync(new[] { music });
        Assert.Equal(1, third.Removed);
        Assert.Empty(await new LibraryRepository(test.Db).GetSongsAsync());
    }

    [Fact]
    public async Task OfflineRootDoesNotDeleteItsSongs()
    {
        using var test = new TestDatabase();
        string rootA = TestPaths.TempDirectory("musicA");
        string rootB = TestPaths.TempDirectory("musicB");
        File.WriteAllBytes(Path.Combine(rootA, "a.mp3"), Array.Empty<byte>());
        File.WriteAllBytes(Path.Combine(rootB, "b.mp3"), Array.Empty<byte>());

        var scanner = new FileLibraryScanner(test.Db, test.Paths);
        var repo = new LibraryRepository(test.Db);
        Assert.Equal(2, (await scanner.ScanAsync(new[] { rootA, rootB })).Inserted);

        // 模拟外接盘/网络盘离线：rootB 不存在后重扫，不能把它下面的记录判成失效。
        Directory.Delete(rootB, true);
        var offline = await scanner.ScanAsync(new[] { rootA, rootB });
        Assert.Equal(0, offline.Removed);
        Assert.Equal(2, (await repo.GetSongsAsync()).Count);

        // 连配置里都暂时没有 rootB 时，同样不删。
        var single = await scanner.ScanAsync(new[] { rootA });
        Assert.Equal(0, single.Removed);
        Assert.Equal(2, (await repo.GetSongsAsync()).Count);

        // 但 rootA 下真被删掉的文件仍然正常清理。
        File.Delete(Path.Combine(rootA, "a.mp3"));
        var cleaned = await scanner.ScanAsync(new[] { rootA });
        Assert.Equal(1, cleaned.Removed);
        var remaining = Assert.Single(await repo.GetSongsAsync());
        Assert.EndsWith("b.mp3", remaining.FilePath);
    }

    [Fact]
    public async Task ScanWithoutTagsFallsBackToFileName()
    {
        using var test = new TestDatabase();
        string music = TestPaths.TempDirectory("music2");
        File.WriteAllBytes(Path.Combine(music, "未知 - 无名.flac"), Array.Empty<byte>());

        var scanner = new FileLibraryScanner(test.Db, test.Paths);
        var result = await scanner.ScanAsync(new[] { music });
        Assert.Equal(1, result.Inserted);

        var song = Assert.Single(await new LibraryRepository(test.Db).GetSongsAsync());
        Assert.Equal("无名", song.Title);
        Assert.Equal("未知", song.Artist);
    }
}
