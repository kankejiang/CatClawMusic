using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Batch;
using CatClawMusic.Data;
using CatClawMusic.Data.Batch;
using CatClawMusic.Data.Library;
using CatClawMusic.Data.Repositories;
using CatClawMusic.Data.SongTools;
using Xunit;

namespace CatClawMusic.Tests.Data;

/// <summary>
/// 标签写盘后的曲库同步（Android TagSyncService 的桌面等价物）：
/// Songs 行更新、艺人/专辑复用与新建、无变化不重复写、远程曲跳过、SongArtists/AlbumSongCount 维护、
/// 批量 editTags 与歌曲工具 WriteTags 写盘后同步、失败路径不抛。
/// </summary>
public sealed class TagSyncTests
{
    // ── 测试数据 ────────────────────────────────────────────────────────────

    private static string TempRoot(string prefix) => TestPaths.TempDirectory(prefix);

    private static void Cleanup(string root)
    {
        try
        {
            Directory.Delete(root, recursive: true);
        }
        catch (Exception)
        {
            // 清理失败不影响结果
        }
    }

    private static string DummyAudio(string root, string name)
    {
        Directory.CreateDirectory(root);
        string path = Path.Combine(root, name);
        File.WriteAllBytes(path, new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 });
        return path;
    }

    private static int EnsureArtistRow(TestDatabase test, string name)
    {
        using var connection = test.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "INSERT INTO Artists(Name) VALUES($name); SELECT last_insert_rowid();";
        cmd.Parameters.AddWithValue("$name", name);
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    private static int EnsureAlbumRow(TestDatabase test, string title, int artistId, int year, int songCount = 1)
    {
        using var connection = test.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO Albums(Title, Name, Artist, SongCount, Year, ArtistId, ReleaseYear)
            VALUES($title, $title, '', $count, $year, $artistId, $year);
            SELECT last_insert_rowid();
            """;
        cmd.Parameters.AddWithValue("$title", title);
        cmd.Parameters.AddWithValue("$count", songCount);
        cmd.Parameters.AddWithValue("$year", year);
        cmd.Parameters.AddWithValue("$artistId", artistId > 0 ? artistId : DBNull.Value);
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    private static int SeedSong(
        TestDatabase test,
        string filePath,
        string title = "旧标题",
        string? artist = null,
        string? album = null,
        string? genre = null,
        int year = 0,
        int track = 0,
        int source = 0)
    {
        int artistId = artist is null ? 0 : EnsureArtistRow(test, artist);
        int albumId = album is null ? 0 : EnsureAlbumRow(test, album, artistId, year);
        using var connection = test.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO Songs (Title, ArtistId, AlbumId, Duration, FilePath, FileSize, Bitrate,
                               TrackNumber, Year, Genre, DateAdded, DateModified, Source, Protocol, MediaStoreId)
            VALUES ($title, $artistId, $albumId, 180, $path, 1024, 320,
                    $track, $year, $genre, 1000, 1000, $source, 0, 0);
            SELECT last_insert_rowid();
            """;
        cmd.Parameters.AddWithValue("$title", title);
        cmd.Parameters.AddWithValue("$artistId", artistId > 0 ? artistId : DBNull.Value);
        cmd.Parameters.AddWithValue("$albumId", albumId > 0 ? albumId : DBNull.Value);
        cmd.Parameters.AddWithValue("$path", filePath);
        cmd.Parameters.AddWithValue("$track", track);
        cmd.Parameters.AddWithValue("$year", year);
        cmd.Parameters.AddWithValue("$genre", (object?)genre ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$source", source);
        int songId = Convert.ToInt32(cmd.ExecuteScalar());
        if (artistId > 0)
        {
            using var link = connection.CreateCommand();
            link.CommandText = "INSERT INTO SongArtists(SongId, ArtistId) VALUES($id, $artistId)";
            link.Parameters.AddWithValue("$id", songId);
            link.Parameters.AddWithValue("$artistId", artistId);
            link.ExecuteNonQuery();
        }
        return songId;
    }

    private sealed record SongRow(
        string Title,
        int ArtistId,
        int AlbumId,
        string? Genre,
        int Year,
        int TrackNumber,
        long DateModified);

    private static SongRow ReadSong(TestDatabase test, int songId)
    {
        using var connection = test.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT Title, COALESCE(ArtistId, 0), COALESCE(AlbumId, 0), Genre,
                   COALESCE(Year, 0), COALESCE(TrackNumber, 0), COALESCE(DateModified, 0)
            FROM Songs WHERE Id = $id
            """;
        cmd.Parameters.AddWithValue("$id", songId);
        using var reader = cmd.ExecuteReader();
        Assert.True(reader.Read());
        return new SongRow(
            reader.GetString(0),
            reader.GetInt32(1),
            reader.GetInt32(2),
            reader.IsDBNull(3) ? null : reader.GetString(3),
            reader.GetInt32(4),
            reader.GetInt32(5),
            reader.GetInt64(6));
    }

    private static int Count(TestDatabase test, string table)
    {
        using var connection = test.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = $"SELECT COUNT(*) FROM {table}";
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    private static int AlbumSongCount(TestDatabase test, int albumId)
    {
        using var connection = test.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT COALESCE(SongCount, 0) FROM Albums WHERE Id = $id";
        cmd.Parameters.AddWithValue("$id", albumId);
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    private static int SongArtistLinks(TestDatabase test, int songId, int artistId)
    {
        using var connection = test.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM SongArtists WHERE SongId = $id AND ArtistId = $artistId";
        cmd.Parameters.AddWithValue("$id", songId);
        cmd.Parameters.AddWithValue("$artistId", artistId);
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    private static TagSyncService Sync(TestDatabase test) => new(test.Db);

    private static EditableTags Tags(
        string title = "",
        string artist = "",
        string album = "",
        string genre = "",
        string date = "",
        string track = "") => new()
    {
        Title = title,
        Artist = artist,
        Album = album,
        Genre = genre,
        Date = date,
        TrackNumber = track,
    };

    // ── 一、Songs 行同步 ────────────────────────────────────────────────────

    [Fact]
    public async Task SyncUpdatesSongsRowColumnsAndDateModified()
    {
        using var test = new TestDatabase();
        string root = TempRoot("tagsync-update");
        try
        {
            string file = DummyAudio(root, "song.mp3");
            int songId = SeedSong(test, file, title: "旧标题", artist: "旧艺人", album: "旧专辑",
                genre: "Old", year: 2019, track: 1);

            TagSyncResult result = await Sync(test).SyncAsync(
                songId, Tags(title: "新标题", genre: "Rock", date: "2024-05-01", track: "7"));

            Assert.True(result.Ok);
            Assert.True(result.Changed);
            SongRow row = ReadSong(test, songId);
            Assert.Equal("新标题", row.Title);
            Assert.Equal("Rock", row.Genre);
            Assert.Equal(2024, row.Year);
            Assert.Equal(7, row.TrackNumber);
            Assert.True(row.DateModified > 1000); // 由同步刷新（种子值是 1000 秒）
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public async Task SyncCreatesArtistAndAlbumThenReusesThem()
    {
        using var test = new TestDatabase();
        string root = TempRoot("tagsync-create");
        try
        {
            string file1 = DummyAudio(root, "a.mp3");
            string file2 = DummyAudio(root, "b.mp3");
            int song1 = SeedSong(test, file1);
            int song2 = SeedSong(test, file2);

            TagSyncResult first = await Sync(test).SyncAsync(
                song1, Tags(title: "夜航西飞", artist: "陈粒", album: "洄游", date: "2023"));
            Assert.True(first.Ok);
            Assert.True(first.Changed);
            Assert.Equal(1, Count(test, "Artists"));
            Assert.Equal(1, Count(test, "Albums"));

            SongRow row1 = ReadSong(test, song1);
            Assert.Equal("夜航西飞", row1.Title);
            Assert.True(row1.ArtistId > 0);
            Assert.True(row1.AlbumId > 0);
            Assert.Equal(1, AlbumSongCount(test, row1.AlbumId));
            Assert.Equal(1, SongArtistLinks(test, song1, row1.ArtistId));

            // 第二首歌同名艺人/专辑 → 复用 id，不新增行
            TagSyncResult second = await Sync(test).SyncAsync(
                song2, Tags(title: "另一首", artist: "陈粒", album: "洄游", date: "2023"));
            Assert.True(second.Ok);
            Assert.Equal(1, Count(test, "Artists"));
            Assert.Equal(1, Count(test, "Albums"));
            SongRow row2 = ReadSong(test, song2);
            Assert.Equal(row1.ArtistId, row2.ArtistId);
            Assert.Equal(row1.AlbumId, row2.AlbumId);
            Assert.Equal(2, AlbumSongCount(test, row1.AlbumId));
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public async Task SyncReusesExistingNamesIgnoringCaseAndWhitespace()
    {
        using var test = new TestDatabase();
        string root = TempRoot("tagsync-reuse");
        try
        {
            string file = DummyAudio(root, "song.mp3");
            int existingArtist = EnsureArtistRow(test, "Chén Lì");
            int existingAlbum = EnsureAlbumRow(test, "洄游", existingArtist, 2023);
            int songId = SeedSong(test, file);
            int artistsBefore = Count(test, "Artists");
            int albumsBefore = Count(test, "Albums");

            TagSyncResult result = await Sync(test).SyncAsync(
                songId, Tags(artist: "  chén lì  ", album: "  洄游  ", date: "2023"));

            Assert.True(result.Ok);
            SongRow row = ReadSong(test, songId);
            Assert.Equal(existingArtist, row.ArtistId);
            Assert.Equal(existingAlbum, row.AlbumId);
            Assert.Equal(artistsBefore, Count(test, "Artists"));
            Assert.Equal(albumsBefore, Count(test, "Albums"));
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public async Task SyncNoChangeDoesNotWriteAgain()
    {
        using var test = new TestDatabase();
        string root = TempRoot("tagsync-noop");
        try
        {
            string file = DummyAudio(root, "song.mp3");
            int songId = SeedSong(test, file, title: "歌", artist: "艺人", album: "专辑",
                genre: "Rock", year: 2024, track: 3);
            long before = ReadSong(test, songId).DateModified;

            TagSyncResult first = await Sync(test).SyncAsync(
                songId, Tags(title: "歌", artist: "艺人", album: "专辑", genre: "Rock", date: "2024", track: "3"));
            TagSyncResult second = await Sync(test).SyncAsync(
                songId, Tags(title: "歌", artist: "艺人", album: "专辑", genre: "Rock", date: "2024", track: "3"));

            Assert.True(first.Ok);
            Assert.False(first.Changed);
            Assert.True(second.Ok);
            Assert.False(second.Changed);
            Assert.Equal(1, Count(test, "Artists"));
            Assert.Equal(1, Count(test, "Albums"));
            Assert.Equal(before, ReadSong(test, songId).DateModified); // 无变化不 touch DateModified
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public async Task SyncBlankFieldsKeepExistingValues()
    {
        using var test = new TestDatabase();
        string root = TempRoot("tagsync-blank");
        try
        {
            string file = DummyAudio(root, "song.mp3");
            int songId = SeedSong(test, file, title: "旧标题", artist: "旧艺人", album: "旧专辑",
                genre: "Rock", year: 2020, track: 4);
            SongRow before = ReadSong(test, songId);

            TagSyncResult result = await Sync(test).SyncAsync(songId, Tags(title: "新标题")); // 只改标题

            Assert.True(result.Ok);
            SongRow after = ReadSong(test, songId);
            Assert.Equal("新标题", after.Title);
            Assert.Equal(before.ArtistId, after.ArtistId);
            Assert.Equal(before.AlbumId, after.AlbumId);
            Assert.Equal(before.Genre, after.Genre);
            Assert.Equal(before.Year, after.Year);
            Assert.Equal(before.TrackNumber, after.TrackNumber);
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public async Task SyncMovesAlbumAndRefreshesBothSongCounts()
    {
        using var test = new TestDatabase();
        string root = TempRoot("tagsync-albumcount");
        try
        {
            string file = DummyAudio(root, "song.mp3");
            int songId = SeedSong(test, file, artist: "陈粒", album: "旧专辑", year: 2019);
            SongRow seeded = ReadSong(test, songId);
            int oldAlbum = seeded.AlbumId;
            int artistId = seeded.ArtistId;
            int newAlbum = EnsureAlbumRow(test, "新专辑", artistId, 2024, songCount: 0);

            TagSyncResult result = await Sync(test).SyncAsync(
                songId, Tags(artist: "陈粒", album: "新专辑", date: "2024"));

            Assert.True(result.Ok);
            Assert.Equal(newAlbum, ReadSong(test, songId).AlbumId);
            Assert.Equal(0, AlbumSongCount(test, oldAlbum));
            Assert.Equal(1, AlbumSongCount(test, newAlbum));
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public async Task SyncReplacesSongArtistLink()
    {
        using var test = new TestDatabase();
        string root = TempRoot("tagsync-link");
        try
        {
            string file = DummyAudio(root, "song.mp3");
            int oldArtist = EnsureArtistRow(test, "旧艺人");
            int songId = SeedSong(test, file, artist: "旧艺人");

            TagSyncResult result = await Sync(test).SyncAsync(songId, Tags(artist: "新艺人"));

            Assert.True(result.Ok);
            SongRow row = ReadSong(test, songId);
            Assert.NotEqual(oldArtist, row.ArtistId);
            Assert.Equal(1, SongArtistLinks(test, songId, row.ArtistId));
            Assert.Equal(0, SongArtistLinks(test, songId, oldArtist)); // 旧关系已删
        }
        finally
        {
            Cleanup(root);
        }
    }

    // ── 二、失败/远程路径 ───────────────────────────────────────────────────

    [Fact]
    public async Task SyncRemoteSongReturnsFalseWithoutTouchingRow()
    {
        using var test = new TestDatabase();
        int songId = SeedSong(test, "https://music.163.com/song.mp3", title: "在线曲", source: 1);
        SongRow before = ReadSong(test, songId);

        TagSyncResult result = await Sync(test).SyncAsync(songId, Tags(title: "新标题"));

        Assert.False(result.Ok);
        Assert.Contains("远程", result.Message);
        Assert.Equal(before, ReadSong(test, songId));
    }

    [Fact]
    public async Task SyncMissingSongReturnsFalseWithoutThrowing()
    {
        using var test = new TestDatabase();
        TagSyncResult result = await Sync(test).SyncAsync(9999, Tags(title: "新标题"));
        Assert.False(result.Ok);
        Assert.Contains("不存在", result.Message);
    }

    [Fact]
    public async Task SyncDatabaseFailureReturnsFailedWithoutThrowing()
    {
        using var test = new TestDatabase();
        using (var connection = test.Open())
        {
            using var drop = connection.CreateCommand();
            drop.CommandText = "DROP TABLE Songs";
            drop.ExecuteNonQuery();
        }

        TagSyncResult result = await Sync(test).SyncAsync(1, Tags(title: "新标题"));

        Assert.False(result.Ok);
        Assert.False(result.Changed);
        Assert.False(string.IsNullOrWhiteSpace(result.Message));
    }

    // ── 三、写盘路径集成：批量 editTags / 歌曲工具 WriteTags ────────────────

    private sealed class FakeTagEditor : ITagEditor
    {
        public EditableTags Current { get; set; } = new();
        public EditableTags? Written { get; private set; }
        public string? WrittenEmbeddedLyrics { get; private set; }
        public TagEditResult WriteResult { get; set; } = TagEditResult.Success("改了 TITLE", new[] { "TITLE" });

        public Task<TagReadResult> ReadAsync(string filePath, CancellationToken ct = default)
            => Task.FromResult(TagReadResult.Success(Current));

        public Task<TagEditResult> WriteAsync(
            string filePath, EditableTags edited, bool onlyFillMissing = false, CancellationToken ct = default)
        {
            Written = edited;
            return Task.FromResult(WriteResult);
        }

        public Task<string?> ReadEmbeddedLyricsAsync(string filePath, CancellationToken ct = default)
            => Task.FromResult<string?>(null);

        public Task<TagEditResult> WriteEmbeddedLyricsAsync(
            string filePath, string lyricsText, CancellationToken ct = default)
        {
            WrittenEmbeddedLyrics = lyricsText;
            return Task.FromResult(TagEditResult.Success("ok"));
        }

        public Task<bool> HasEmbeddedPictureAsync(string filePath, CancellationToken ct = default)
            => Task.FromResult(false);
    }

    private sealed class FakeLyricsSearch : ILyricsSearchService
    {
        public string? LastError => null;

        public Task<IReadOnlyList<LyricsSearchCandidate>> SearchAsync(
            LyricsSearchTarget target, int limit = 20, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<LyricsSearchCandidate>>(Array.Empty<LyricsSearchCandidate>());

        public Task<LyricsSearchCandidate?> GetExactAsync(
            LyricsSearchTarget target, CancellationToken ct = default) =>
            Task.FromResult<LyricsSearchCandidate?>(null);
    }

    [Fact]
    public async Task BatchEditTagsSyncsSongsRowAfterFileWrite()
    {
        using var test = new TestDatabase();
        string root = TempRoot("tagsync-batch");
        try
        {
            string file = DummyAudio(root, "song.mp3");
            int songId = SeedSong(test, file, title: "旧标题", artist: "旧艺人", album: "旧专辑",
                genre: "Rock", year: 2020, track: 3);
            var tags = new FakeTagEditor
            {
                Current = new EditableTags
                {
                    Title = "旧标题",
                    Artist = "旧艺人",
                    Album = "旧专辑",
                    Genre = "Rock",
                    Date = "2020",
                    TrackNumber = "3",
                },
            };
            var service = new BatchFileService(test.Db, tags, new FakeLyricsSearch());
            var requests = new[]
            {
                new BatchItemRequest(songId, "旧标题", "旧艺人", "旧专辑",
                    TrackNumber: 3, Year: 2020, FilePath: file, DurationSeconds: 180),
            };
            var options = new BatchOptions
            {
                SetFields = new Dictionary<string, string> { ["TITLE"] = "新标题" },
            };

            IReadOnlyList<BatchItemResult> results = await service.RunAsync(
                BatchOperationKind.EditTags, requests, options);

            Assert.Equal(BatchItemOutcome.Success, results[0].Outcome);
            Assert.NotNull(tags.Written);
            Assert.Equal("新标题", tags.Written!.Title);
            Assert.Equal("新标题", ReadSong(test, songId).Title); // 不需重新扫描即可见
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public async Task SongToolsWriteTagsSyncsSongsRowAfterFileWrite()
    {
        using var test = new TestDatabase();
        string root = TempRoot("tagsync-tools");
        try
        {
            string file = DummyAudio(root, "song.mp3");
            int songId = SeedSong(test, file, title: "旧标题", artist: "旧艺人", album: "旧专辑",
                genre: "Old", year: 2019, track: 1);
            var tags = new FakeTagEditor();
            var service = new SongFileToolsService(
                new LibraryRepository(test.Db), test.Paths, test.Db, tags);

            SongFileToolResult result = await service.WriteTagsAsync(
                songId,
                new SongTagEdit("新标题", "新艺人", "新专辑", "Pop", 2024, 5),
                coverSourcePath: null);

            Assert.True(result.Ok);
            SongRow row = ReadSong(test, songId);
            Assert.Equal("新标题", row.Title);
            Assert.Equal("Pop", row.Genre);
            Assert.Equal(2024, row.Year);
            Assert.Equal(5, row.TrackNumber);
            SongRow artist = row;
            using (var connection = test.Open())
            {
                using var cmd = connection.CreateCommand();
                cmd.CommandText = """
                    SELECT a.Name FROM Songs s LEFT JOIN Artists a ON a.Id = s.ArtistId WHERE s.Id = $id
                    """;
                cmd.Parameters.AddWithValue("$id", songId);
                Assert.Equal("新艺人", Convert.ToString(cmd.ExecuteScalar()));
            }
            Assert.True(artist.ArtistId > 0);
        }
        finally
        {
            Cleanup(root);
        }
    }
}
