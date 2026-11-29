using System.Text;
using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Models;
using CatClawMusic.Core.Playback;
using CatClawMusic.Core.Settings;
using CatClawMusic.Data;
using CatClawMusic.Data.Playback;
using CatClawMusic.Data.Settings;
using Xunit;

namespace CatClawMusic.Tests.Data;

/// <summary>
/// 播放队列持久化：QueueSnapshotCodec 编码进 AppSettings.PlayQueueSnapshot（不覆盖其它设置）、
/// 往返（中文/封面/远程曲）、空队列/坏数据/超限截断、2 秒防抖只落最后一次、Flush/Clear、坏设置静默。
/// </summary>
public sealed class PlayQueuePersistenceTests
{
    private sealed class Env : IDisposable
    {
        public Env()
        {
            Root = TestPaths.TempDirectory("play-queue");
            Paths = new AppPaths(Root);
            Store = new JsonSettingsStore(Paths);
        }

        public string Root { get; }

        public AppPaths Paths { get; }

        public JsonSettingsStore Store { get; }

        public PlayQueuePersistenceService Create(TimeSpan? debounce = null) =>
            new(Store, debounce ?? TimeSpan.FromMilliseconds(30));

        public async Task<AppSettings> ReadSettingsAsync() => await Store.LoadAsync();

        public void Dispose()
        {
            try { Directory.Delete(Root, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 临时目录清理失败不影响测试结论。
            }
        }
    }

    private sealed class ThrowingSettingsStore : ISettingsStore
    {
        public Task<AppSettings> LoadAsync(CancellationToken ct = default) =>
            Task.FromResult(new AppSettings());

        public Task SaveAsync(AppSettings settings, CancellationToken ct = default) =>
            throw new IOException("settings.json 磁盘只读");
    }

    private static Song LocalSong(int id, string title, string artist = "歌手", string album = "专辑") => new()
    {
        Id = id,
        Title = title,
        Artist = artist,
        Album = album,
        DurationSeconds = 200 + id,
        FilePath = $"D:\\Music\\{id}.mp3",
        CoverArtPath = $"D:\\Covers\\{id}.jpg",
        Source = SongSource.Local,
        Protocol = ProtocolType.WebDAV,
    };

    private static Song RemoteSong(int id, string title) => new()
    {
        Id = id,
        Title = title,
        Artist = "远程歌手",
        Album = "远程专辑",
        DurationSeconds = 321,
        FilePath = "http://server/music/remote.flac",
        CoverArtPath = "http://server/covers/remote.jpg",
        Source = SongSource.WebDAV,
        Protocol = ProtocolType.WebDAV,
        RemoteId = "/music/remote.flac",
    };

    private static List<Song> Songs(int count, string prefix = "歌曲")
    {
        var list = new List<Song>(count);
        for (int index = 0; index < count; index++)
            list.Add(LocalSong(index + 1, prefix + index));
        return list;
    }

    // ── 往返 ────────────────────────────────────────────────────────────────

    [Fact]
    public async Task SaveThenLoadRoundTripsQueueIndexModeAndSongFields()
    {
        using var env = new Env();
        using var service = env.Create(TimeSpan.Zero);
        var queue = new List<Song>
        {
            LocalSong(1, "夜航西飞", "陈粒", "洄游"),
            RemoteSong(2, "远程的歌"),
            LocalSong(3, "普通歌"),
        };

        await service.SaveAsync(queue, 1, PlayMode.Shuffle);
        await service.FlushAsync();
        PlayQueue.PlayQueueSnapshot? loaded = await service.LoadAsync();

        Assert.NotNull(loaded);
        Assert.Equal(1, loaded!.CurrentIndex);
        Assert.Equal(PlayMode.Shuffle, loaded.Mode);
        Assert.Equal(new[] { 1, 2, 3 }, loaded.Songs.Select(song => song.Id));
        Song chinese = loaded.Songs[0];
        Assert.Equal("夜航西飞", chinese.Title);
        Assert.Equal("陈粒", chinese.Artist);
        Assert.Equal("洄游", chinese.Album);
        Assert.Equal(201, chinese.DurationSeconds);
        Assert.Equal("D:\\Music\\1.mp3", chinese.FilePath);
        Assert.Equal("D:\\Covers\\1.jpg", chinese.CoverArtPath);
        Song remote = loaded.Songs[1];
        Assert.Equal(SongSource.WebDAV, remote.Source);
        Assert.Equal("http://server/music/remote.flac", remote.FilePath);
        Assert.Equal("/music/remote.flac", remote.RemoteId);
        Assert.Equal("http://server/covers/remote.jpg", remote.CoverArtPath);
    }

    [Fact]
    public async Task SaveNormalizesIndexAndInvalidMode()
    {
        using var env = new Env();
        using var service = env.Create(TimeSpan.Zero);

        await service.SaveAsync(Songs(3), 99, (PlayMode)123);
        await service.FlushAsync();
        PlayQueue.PlayQueueSnapshot? loaded = await service.LoadAsync();

        Assert.NotNull(loaded);
        Assert.Equal(2, loaded!.CurrentIndex); // 夹到最后一首
        Assert.Equal(PlayMode.ListRepeat, loaded.Mode); // 非法模式回落

        await service.SaveAsync(Songs(3), -5, PlayMode.SingleRepeat);
        await service.FlushAsync();
        Assert.Equal(0, (await service.LoadAsync())!.CurrentIndex);
    }

    // ── 空队列 / 坏数据 ─────────────────────────────────────────────────────

    [Fact]
    public async Task EmptyQueueClearsSnapshot()
    {
        using var env = new Env();
        using var service = env.Create(TimeSpan.Zero);

        await service.SaveAsync(Songs(2), 0, PlayMode.ListRepeat);
        await service.FlushAsync();
        Assert.NotNull(await service.LoadAsync());

        await service.SaveAsync(Array.Empty<Song>(), -1, PlayMode.ListRepeat);
        await service.FlushAsync();

        Assert.Null(await service.LoadAsync());
        Assert.Equal("", (await env.ReadSettingsAsync()).PlayQueueSnapshot);
    }

    [Theory]
    [InlineData("not-a-queue")]
    [InlineData("catclaw-queue-v1\t0\tListRepeat\n")]
    [InlineData("catclaw-queue-v1\t-1\tListRepeat\ngarbage line here")]
    [InlineData("")]
    public async Task BadSnapshotDataReturnsNull(string snapshot)
    {
        using var env = new Env();
        await env.Store.SaveAsync(new AppSettings { PlayQueueSnapshot = snapshot });
        using var service = env.Create(TimeSpan.Zero);

        Assert.Null(await service.LoadAsync());
    }

    [Fact]
    public async Task OversizedSnapshotTextReturnsNull()
    {
        using var env = new Env();
        var oversized = new string('x', PlayQueuePersistenceService.MaxSnapshotBytes + 100);
        await env.Store.SaveAsync(new AppSettings { PlayQueueSnapshot = oversized });
        using var service = env.Create(TimeSpan.Zero);

        Assert.Null(await service.LoadAsync());
    }

    // ── 上限截断 ────────────────────────────────────────────────────────────

    [Fact]
    public async Task OversizedQueueIsTruncatedToFiveHundredSongs()
    {
        using var env = new Env();
        using var service = env.Create(TimeSpan.Zero);
        List<Song> queue = Songs(600);

        await service.SaveAsync(queue, 599, PlayMode.Sequential);
        await service.FlushAsync();
        PlayQueue.PlayQueueSnapshot? loaded = await service.LoadAsync();

        Assert.NotNull(loaded);
        Assert.Equal(PlayQueuePersistenceService.MaxSongs, loaded!.Songs.Count);
        Assert.Equal("歌曲0", loaded.Songs[0].Title);
        Assert.Equal(PlayQueuePersistenceService.MaxSongs - 1, loaded.CurrentIndex);
        Assert.Equal(PlayMode.Sequential, loaded.Mode);
    }

    [Fact]
    public async Task OversizedEncodedSnapshotIsTruncatedByByteLimitAndKeepsPrefix()
    {
        using var env = new Env();
        using var service = env.Create(TimeSpan.Zero);
        var queue = new List<Song>();
        for (int index = 0; index < 400; index++)
            queue.Add(LocalSong(index + 1, $"超长标题{index}-" + new string('长', 1200)));

        await service.SaveAsync(queue, 399, PlayMode.ListRepeat);
        await service.FlushAsync();

        string encoded = (await env.ReadSettingsAsync()).PlayQueueSnapshot;
        Assert.True(Encoding.UTF8.GetByteCount(encoded) <= PlayQueuePersistenceService.MaxSnapshotBytes,
            $"编码后 {Encoding.UTF8.GetByteCount(encoded)} 字节超过上限");
        PlayQueue.PlayQueueSnapshot? loaded = await service.LoadAsync();
        Assert.NotNull(loaded);
        Assert.True(loaded!.Songs.Count > 0);
        Assert.True(loaded.Songs.Count < 400);
        Assert.StartsWith("超长标题0-", loaded.Songs[0].Title);
        Assert.True(loaded.CurrentIndex < loaded.Songs.Count);
    }

    // ── 不覆盖其它设置 ──────────────────────────────────────────────────────

    [Fact]
    public async Task SaveKeepsOtherAppSettingsFields()
    {
        using var env = new Env();
        var initial = new AppSettings
        {
            Volume = 0.42f,
            Theme = "Light",
            AppLanguage = "zh-CN",
            RemoteCacheLimitMb = 321,
            AiModel = "local-model",
            AiMaxToolRounds = 7,
        };
        await env.Store.SaveAsync(initial);
        using var service = env.Create(TimeSpan.Zero);

        await service.SaveAsync(Songs(2), 0, PlayMode.ListRepeat);
        await service.FlushAsync();
        AppSettings saved = await env.ReadSettingsAsync();

        Assert.NotEqual("", saved.PlayQueueSnapshot);
        Assert.Equal(0.42f, saved.Volume);
        Assert.Equal("Light", saved.Theme);
        Assert.Equal("zh-CN", saved.AppLanguage);
        Assert.Equal(321, saved.RemoteCacheLimitMb);
        Assert.Equal("local-model", saved.AiModel);
        Assert.Equal(7, saved.AiMaxToolRounds);
    }

    // ── 防抖 / Flush / Clear ────────────────────────────────────────────────

    [Fact]
    public async Task DebounceWritesOnlyLatestSnapshot()
    {
        using var env = new Env();
        using var service = env.Create(TimeSpan.FromMilliseconds(700));

        await service.SaveAsync(new[] { LocalSong(1, "第一次") }, 0, PlayMode.ListRepeat);
        await service.SaveAsync(new[] { LocalSong(2, "第二次") }, 0, PlayMode.Sequential);
        await service.SaveAsync(new[] { LocalSong(3, "最后一次") }, 0, PlayMode.SingleRepeat);

        // 防抖窗口内还没落盘（读的是 settings.json，不是内存 pending）。
        Assert.Null(await service.LoadAsync());

        await Task.Delay(1200);
        PlayQueue.PlayQueueSnapshot? loaded = await service.LoadAsync();
        Assert.NotNull(loaded);
        Assert.Single(loaded!.Songs);
        Assert.Equal(3, loaded.Songs[0].Id);
        Assert.Equal(PlayMode.SingleRepeat, loaded.Mode);
    }

    [Fact]
    public async Task FlushWritesImmediatelyWithoutWaitingFullDebounce()
    {
        using var env = new Env();
        using var service = env.Create(TimeSpan.FromSeconds(30));

        await service.SaveAsync(new[] { LocalSong(7, "立即落盘") }, 0, PlayMode.ListRepeat);
        await service.FlushAsync();

        PlayQueue.PlayQueueSnapshot? loaded = await service.LoadAsync();
        Assert.NotNull(loaded);
        Assert.Equal(7, loaded!.Songs[0].Id);
    }

    [Fact]
    public async Task ClearRemovesSnapshotButKeepsOtherSettings()
    {
        using var env = new Env();
        await env.Store.SaveAsync(new AppSettings { Volume = 0.77f, Theme = "Dark" });
        using var service = env.Create(TimeSpan.FromSeconds(30));

        await service.SaveAsync(Songs(2), 1, PlayMode.Shuffle);
        await service.FlushAsync();
        await service.ClearAsync();

        Assert.Null(await service.LoadAsync());
        AppSettings saved = await env.ReadSettingsAsync();
        Assert.Equal("", saved.PlayQueueSnapshot);
        Assert.Equal(0.77f, saved.Volume);
        Assert.Equal("Dark", saved.Theme);
    }

    [Fact]
    public async Task ClearCancelsPendingDebouncedWrite()
    {
        using var env = new Env();
        using var service = env.Create(TimeSpan.FromMilliseconds(80));

        await service.SaveAsync(Songs(2), 0, PlayMode.ListRepeat);
        await service.ClearAsync();
        await Task.Delay(300);

        Assert.Null(await service.LoadAsync());
        Assert.Equal("", (await env.ReadSettingsAsync()).PlayQueueSnapshot);
    }

    [Fact]
    public async Task DisposeStopsPendingDebouncedWrite()
    {
        using var env = new Env();
        var service = env.Create(TimeSpan.FromMilliseconds(120));

        await service.SaveAsync(Songs(2), 0, PlayMode.ListRepeat);
        service.Dispose();
        await Task.Delay(300);

        Assert.Equal("", (await env.ReadSettingsAsync()).PlayQueueSnapshot);
    }

    [Fact]
    public async Task SaveFailureIsSilentAndRecordedInLastError()
    {
        using var service = new PlayQueuePersistenceService(new ThrowingSettingsStore(), TimeSpan.Zero);

        await service.SaveAsync(Songs(1), 0, PlayMode.ListRepeat);
        await service.FlushAsync();

        Assert.NotNull(service.LastError);
        Assert.Contains("只读", service.LastError!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CancellationIsPropagatedBeforeScheduling()
    {
        using var env = new Env();
        using var service = env.Create(TimeSpan.Zero);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => service.SaveAsync(Songs(1), 0, PlayMode.ListRepeat, cts.Token));
    }
}
