using CatClawMusic.Core.Models;
using CatClawMusic.Data.Repositories;
using Xunit;

namespace CatClawMusic.Tests.Data;

public class RepositoryTests
{
    private static (int artistId, int albumId, int songId) SeedSong(TestDatabase test, string title = "Title")
    {
        using var connection = test.Open();
        using var artist = connection.CreateCommand();
        artist.CommandText = "INSERT INTO Artists (Name) VALUES ('Artist')";
        artist.ExecuteNonQuery();

        using var album = connection.CreateCommand();
        album.CommandText = "INSERT INTO Albums (Title, Name, Artist, SongCount, Year, ArtistId) VALUES ('Album','Album','Artist',1,2020,(SELECT Id FROM Artists LIMIT 1))";
        album.ExecuteNonQuery();

        using var song = connection.CreateCommand();
        song.CommandText = """
            INSERT INTO Songs (Title, ArtistId, AlbumId, Duration, FilePath, FileSize, Bitrate, TrackNumber, Year,
                               DateAdded, DateModified, Source, Protocol)
            VALUES ($title, (SELECT Id FROM Artists LIMIT 1), (SELECT Id FROM Albums LIMIT 1),
                    180, '/music/a.mp3', 1024, 320, 1, 2020, 1000, 1000, 0, 0)
            """;
        song.Parameters.AddWithValue("$title", title);
        song.ExecuteNonQuery();

        int artistId = ScalarInt(connection, "SELECT Id FROM Artists LIMIT 1");
        int albumId = ScalarInt(connection, "SELECT Id FROM Albums LIMIT 1");
        int songId = ScalarInt(connection, "SELECT Id FROM Songs LIMIT 1");
        return (artistId, albumId, songId);
    }

    private static int ScalarInt(Microsoft.Data.Sqlite.SqliteConnection connection, string sql)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    [Fact]
    public async Task LibraryRepositoryJoinsArtistAndAlbumNames()
    {
        using var test = new TestDatabase();
        SeedSong(test, "夜航西飞");
        var repo = new LibraryRepository(test.Db);

        var songs = await repo.GetSongsAsync();
        Assert.Single(songs);
        Assert.Equal("夜航西飞", songs[0].Title);
        Assert.Equal("Artist", songs[0].Artist);
        Assert.Equal("Album", songs[0].Album);
        Assert.Equal(180, songs[0].DurationSeconds);

        var albums = await repo.GetAlbumsAsync();
        Assert.Single(albums);
        Assert.Equal("Album", albums[0].Title);

        var artists = await repo.GetArtistsAsync();
        Assert.Single(artists);
        Assert.Equal(1, artists[0].SongCount);
    }

    [Fact]
    public async Task LibraryRepositoryReadsDetailHeadersAndArtistAlbums()
    {
        using var test = new TestDatabase();
        var (artistId, albumId, _) = SeedSong(test, "夜航西飞");
        var repo = new LibraryRepository(test.Db);

        var album = await repo.GetAlbumAsync(albumId);
        Assert.NotNull(album);
        Assert.Equal("Album", album!.Title);
        Assert.Equal("Artist", album.Artist);
        Assert.Equal(2020, album.Year);
        Assert.Equal(1, album.SongCount);

        var artist = await repo.GetArtistAsync(artistId);
        Assert.NotNull(artist);
        Assert.Equal("Artist", artist!.Name);
        Assert.Equal(1, artist.SongCount);

        var albums = await repo.GetAlbumsByArtistAsync(artistId);
        Assert.Single(albums);
        Assert.Equal(albumId, albums[0].Id);
        Assert.Single(await repo.GetSongsByAlbumAsync(albumId));
        Assert.Single(await repo.GetSongsByArtistAsync(artistId));
    }

    [Fact]
    public async Task FavoriteToggleRoundTrips()
    {
        using var test = new TestDatabase();
        var (_, _, songId) = SeedSong(test);
        var repo = new FavoriteRepository(test.Db);

        Assert.Empty(await repo.GetFavoriteIdsAsync());
        await repo.ToggleAsync(songId);
        Assert.Contains(songId, await repo.GetFavoriteIdsAsync());
        Assert.Single(await repo.GetFavoritesAsync());
        await repo.ToggleAsync(songId);
        Assert.Empty(await repo.GetFavoriteIdsAsync());
    }

    [Fact]
    public async Task HistoryRecentDeduplicatesSongs()
    {
        using var test = new TestDatabase();
        var (_, _, songId) = SeedSong(test);
        var repo = new HistoryRepository(test.Db);
        await repo.RecordAsync(songId);
        await repo.RecordAsync(songId);

        var recent = await repo.GetRecentAsync(10);
        Assert.Single(recent);
        Assert.Equal(songId, recent[0].Id);
    }

    [Fact]
    public async Task PlaylistAddRemoveKeepsSongCount()
    {
        using var test = new TestDatabase();
        var (_, _, songId) = SeedSong(test);
        var repo = new PlaylistRepository(test.Db);

        int playlistId = await repo.CreateAsync("测试歌单");
        await repo.AddSongAsync(playlistId, songId);
        Assert.Equal(1, (await repo.GetPlaylistsAsync()).Single(p => p.Id == playlistId).SongCount);
        Assert.Single(await repo.GetSongsAsync(playlistId));

        await repo.RemoveSongAsync(playlistId, songId);
        Assert.Equal(0, (await repo.GetPlaylistsAsync()).Single(p => p.Id == playlistId).SongCount);
        Assert.Empty(await repo.GetSongsAsync(playlistId));

        Assert.Equal("测试歌单", (await repo.GetPlaylistAsync(playlistId))!.Name);
        Assert.True(await repo.RenameAsync(playlistId, "  新名字  "));
        Assert.Equal("新名字", (await repo.GetPlaylistAsync(playlistId))!.Name);
        Assert.False(await repo.RenameAsync(playlistId, "   "));
        Assert.True(await repo.DeleteAsync(playlistId));
        Assert.Null(await repo.GetPlaylistAsync(playlistId));
        Assert.Empty(await repo.GetPlaylistsAsync());
    }

    [Fact]
    public async Task AlbumCoverFallsBackToSongCoverWhenAlbumCoverIsMissing()
    {
        using var test = new TestDatabase();
        var (artistId, albumId, songId) = SeedSong(test, "带封面的歌");
        using (var connection = test.Open())
        {
            using var cmd = connection.CreateCommand();
            cmd.CommandText = "UPDATE Songs SET CoverArtPath='C:\\covers\\song-1.jpg' WHERE Id=$id";
            cmd.Parameters.AddWithValue("$id", songId);
            cmd.ExecuteNonQuery();
        }
        var repo = new LibraryRepository(test.Db);

        Assert.Equal(@"C:\covers\song-1.jpg", (await repo.GetAlbumsAsync()).Single().CoverArtPath);
        Assert.Equal(@"C:\covers\song-1.jpg", (await repo.GetAlbumAsync(albumId))!.CoverArtPath);
        Assert.Equal(@"C:\covers\song-1.jpg", (await repo.GetAlbumsByArtistAsync(artistId)).Single().CoverArtPath);
    }

    [Fact]
    public async Task AlbumOwnCoverWinsOverSongCoverFallback()
    {
        using var test = new TestDatabase();
        var (artistId, albumId, songId) = SeedSong(test, "带封面的歌");
        using (var connection = test.Open())
        {
            using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                UPDATE Albums SET CoverArtPath='D:\album-cover.jpg' WHERE Id=$albumId;
                UPDATE Songs SET CoverArtPath='D:\song-cover.jpg' WHERE Id=$songId;
                """;
            cmd.Parameters.AddWithValue("$albumId", albumId);
            cmd.Parameters.AddWithValue("$songId", songId);
            cmd.ExecuteNonQuery();
        }
        var repo = new LibraryRepository(test.Db);

        Assert.Equal(@"D:\album-cover.jpg", (await repo.GetAlbumsAsync()).Single().CoverArtPath);
        Assert.Equal(@"D:\album-cover.jpg", (await repo.GetAlbumAsync(albumId))!.CoverArtPath);
        Assert.Equal(@"D:\album-cover.jpg", (await repo.GetAlbumsByArtistAsync(artistId)).Single().CoverArtPath);
    }

    [Fact]
    public async Task AlbumWithoutAnyCoverStaysNull()
    {
        using var test = new TestDatabase();
        var (_, albumId, _) = SeedSong(test, "无封面的歌");
        var repo = new LibraryRepository(test.Db);

        Assert.Null((await repo.GetAlbumsAsync()).Single().CoverArtPath);
        Assert.Null((await repo.GetAlbumAsync(albumId))!.CoverArtPath);
    }
}
