using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Backup;
using CatClawMusic.Data.Backup;
using Xunit;

namespace CatClawMusic.Tests.Data;

public class BackupServiceTests
{
    [Fact]
    public async Task BackupAndRestoreRoundTripsCoreLibraryDataAndCovers()
    {
        using var test = new TestDatabase();
        string coverSource = Path.Combine(test.Paths.CoversDirectory, "artists", "seed.jpg");
        Directory.CreateDirectory(Path.GetDirectoryName(coverSource)!);
        await File.WriteAllBytesAsync(coverSource, new byte[] { 1, 2, 3 });

        using (var connection = test.Open())
        {
            using var artist = connection.CreateCommand();
            artist.CommandText = """
                INSERT INTO Artists (Name, Gender, Birthday, Region, Description, Cover)
                VALUES ('A', 'F', '2000-01-01', 'CN', 'old', $cover)
                """;
            artist.Parameters.AddWithValue("$cover", coverSource);
            artist.ExecuteNonQuery();

            using var songs = connection.CreateCommand();
            songs.CommandText = """
                INSERT INTO Songs (Title, ArtistId, Duration, FilePath, Source) VALUES
                    ('Song A', (SELECT Id FROM Artists LIMIT 1), 180, '/m/a.mp3', 0),
                    ('Song B', (SELECT Id FROM Artists LIMIT 1), 120, '/m/b.mp3', 0)
                """;
            songs.ExecuteNonQuery();

            using var playlist = connection.CreateCommand();
            playlist.CommandText = "INSERT INTO Playlists (Name, SongCount, IsSystem, SortOrder) VALUES ('Morning', 1, 0, 1)";
            playlist.ExecuteNonQuery();

            using var link = connection.CreateCommand();
            link.CommandText = """
                INSERT INTO PlaylistSongs (PlaylistId, SongId, Position)
                VALUES ((SELECT Id FROM Playlists WHERE Name='Morning'), 1, 0)
                """;
            link.ExecuteNonQuery();

            using var favorite = connection.CreateCommand();
            favorite.CommandText = "INSERT INTO Favorites (SongId, AddedAt) VALUES (2, 123)";
            favorite.ExecuteNonQuery();

            using var history = connection.CreateCommand();
            history.CommandText = "INSERT INTO PlayHistory (SongId, PlayedAt, PlayCount) VALUES (1, 456, 2)";
            history.ExecuteNonQuery();
        }

        var service = new BackupService(test.Db, test.Paths);
        var created = await service.CreateAsync(
            BackupItems.Playlists | BackupItems.PlayHistory | BackupItems.Favorites | BackupItems.Artists | BackupItems.ArtistCovers);
        Assert.True(File.Exists(created.Path));
        Assert.EndsWith(".zip", created.Name);

        using (var connection = test.Open())
        {
            using var wipe = connection.CreateCommand();
            wipe.CommandText = """
                DELETE FROM PlaylistSongs;
                DELETE FROM Playlists;
                DELETE FROM Favorites;
                DELETE FROM PlayHistory;
                UPDATE Artists SET Gender = NULL, Birthday = NULL, Region = NULL, Description = NULL, Cover = NULL;
                """;
            wipe.ExecuteNonQuery();
        }

        await service.RestoreAsync(created.Path,
            BackupItems.Playlists | BackupItems.PlayHistory | BackupItems.Favorites | BackupItems.Artists | BackupItems.ArtistCovers);

        using var check = test.Open();
        Assert.Equal(1, Scalar(check, "SELECT COUNT(*) FROM Playlists"));
        Assert.Equal(1, Scalar(check, "SELECT COALESCE(MAX(SongCount), 0) FROM Playlists"));
        Assert.Equal(1, Scalar(check, "SELECT COUNT(*) FROM Favorites"));
        Assert.Equal(2, Scalar(check, "SELECT COALESCE(SUM(PlayCount), 0) FROM PlayHistory"));
        Assert.Equal(2, Scalar(check, "SELECT COALESCE(SUM(PlayCount), 0) FROM DailyPlayStat"));
        Assert.Equal(1, Scalar(check, "SELECT COUNT(*) FROM DailySongStat"));
        Assert.Equal("F", Text(check, "SELECT Gender FROM Artists WHERE Name='A'"));
        Assert.Equal("old", Text(check, "SELECT Description FROM Artists WHERE Name='A'"));
        Assert.NotEqual("", Text(check, "SELECT Cover FROM Artists WHERE Name='A'"));
        Assert.True(File.Exists(Text(check, "SELECT Cover FROM Artists WHERE Name='A'")));
    }

    [Fact]
    public async Task RestoreMatchesSongsByTitleWhenLocalIdsDiffer()
    {
        string backupPath;
        using (var source = new TestDatabase())
        {
            using (var connection = source.Open())
            {
                using var artist = connection.CreateCommand();
                artist.CommandText = "INSERT INTO Artists (Name) VALUES ('A')";
                artist.ExecuteNonQuery();
                using var songs = connection.CreateCommand();
                songs.CommandText = """
                    INSERT INTO Songs (Title, ArtistId, FilePath, Source) VALUES
                        ('Same Title', (SELECT Id FROM Artists LIMIT 1), '/m/a.mp3', 0)
                    """;
                songs.ExecuteNonQuery();
                using var playlist = connection.CreateCommand();
                playlist.CommandText = """
                    INSERT INTO Playlists (Name, SongCount) VALUES ('Portable', 1);
                    INSERT INTO PlaylistSongs (PlaylistId, SongId, Position)
                    VALUES ((SELECT Id FROM Playlists WHERE Name='Portable'), 1, 0);
                    """;
                playlist.ExecuteNonQuery();
            }
            var service = new BackupService(source.Db, source.Paths);
            var created = await service.CreateAsync(BackupItems.Playlists);
            backupPath = Path.Combine(TestPaths.TempDirectory("backup-import"), created.Name);
            File.Copy(created.Path, backupPath);
        }

        using var target = new TestDatabase();
        using (var connection = target.Open())
        {
            using var artist = connection.CreateCommand();
            artist.CommandText = "INSERT INTO Artists (Name) VALUES ('A')";
            artist.ExecuteNonQuery();
            using var songs = connection.CreateCommand();
            songs.CommandText = """
                INSERT INTO Songs (Title, ArtistId, FilePath, Source) VALUES
                    ('Same Title', (SELECT Id FROM Artists LIMIT 1), '/m/a2.mp3', 0)
                """;
            songs.ExecuteNonQuery();
        }

        var targetService = new BackupService(target.Db, target.Paths);
        await targetService.RestoreAsync(backupPath, BackupItems.Playlists);

        using var check = target.Open();
        Assert.Equal(1, Scalar(check, "SELECT COUNT(*) FROM Playlists"));
        Assert.Equal(1, Scalar(check, "SELECT COUNT(*) FROM PlaylistSongs"));
        Assert.Equal(1, Scalar(check, "SELECT SongId FROM PlaylistSongs LIMIT 1"));
    }

    [Fact]
    public async Task EmptySelectionIsRejected()
    {
        using var test = new TestDatabase();
        var service = new BackupService(test.Db, test.Paths);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.CreateAsync(BackupItems.None));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.RestoreAsync("missing.zip", BackupItems.None));
    }

    private static int Scalar(Microsoft.Data.Sqlite.SqliteConnection connection, string sql)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    private static string Text(Microsoft.Data.Sqlite.SqliteConnection connection, string sql)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToString(cmd.ExecuteScalar()) ?? "";
    }
}
