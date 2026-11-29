using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Models;
using CatClawMusic.Data.Db;

namespace CatClawMusic.Data.Repositories;

public sealed class PlaylistRepository(CatClawDatabase db) : IPlaylistRepository
{
    public async Task<IReadOnlyList<Playlist>> GetPlaylistsAsync(CancellationToken ct = default)
    {
        await db.EnsureInitializedAsync(ct).ConfigureAwait(false);
        using var connection = db.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT Id, COALESCE(Name, ''), COALESCE(CreatedAt, 0), COALESCE(UpdatedAt, 0),
                   COALESCE(SongCount, 0), COALESCE(IsSystem, 0), COALESCE(SortOrder, 0)
            FROM Playlists
            ORDER BY COALESCE(SortOrder, 0), Id
            """;
        using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var result = new List<Playlist>();
        while (await reader.ReadAsync(ct).ConfigureAwait(false)) result.Add(ReadPlaylist(reader));
        return result;
    }

    public async Task<Playlist?> GetPlaylistAsync(int id, CancellationToken ct = default)
    {
        await db.EnsureInitializedAsync(ct).ConfigureAwait(false);
        using var connection = db.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT Id, COALESCE(Name, ''), COALESCE(CreatedAt, 0), COALESCE(UpdatedAt, 0),
                   COALESCE(SongCount, 0), COALESCE(IsSystem, 0), COALESCE(SortOrder, 0)
            FROM Playlists
            WHERE Id = $id
            """;
        cmd.Parameters.AddWithValue("$id", id);
        using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await reader.ReadAsync(ct).ConfigureAwait(false) ? ReadPlaylist(reader) : null;
    }

    public async Task<bool> RenameAsync(int id, string name, CancellationToken ct = default)
    {
        string trimmed = name.Trim();
        if (trimmed.Length == 0) return false;
        await db.EnsureInitializedAsync(ct).ConfigureAwait(false);
        using var connection = db.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            UPDATE Playlists
            SET Name = $name, UpdatedAt = $now
            WHERE Id = $id AND COALESCE(IsSystem, 0) = 0
            """;
        cmd.Parameters.AddWithValue("$name", trimmed);
        cmd.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        cmd.Parameters.AddWithValue("$id", id);
        return await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false) > 0;
    }

    public async Task<bool> DeleteAsync(int id, CancellationToken ct = default)
    {
        await db.EnsureInitializedAsync(ct).ConfigureAwait(false);
        using var connection = db.Open();
        using var transaction = connection.BeginTransaction();
        using (var links = connection.CreateCommand())
        {
            links.Transaction = transaction;
            links.CommandText = "DELETE FROM PlaylistSongs WHERE PlaylistId = $id";
            links.Parameters.AddWithValue("$id", id);
            await links.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        int removed;
        using (var playlist = connection.CreateCommand())
        {
            playlist.Transaction = transaction;
            playlist.CommandText = "DELETE FROM Playlists WHERE Id = $id AND COALESCE(IsSystem, 0) = 0";
            playlist.Parameters.AddWithValue("$id", id);
            removed = await playlist.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        transaction.Commit();
        return removed > 0;
    }

    public async Task<int> CreateAsync(string name, CancellationToken ct = default)
    {
        await db.EnsureInitializedAsync(ct).ConfigureAwait(false);
        using var connection = db.Open();
        using var cmd = connection.CreateCommand();
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        cmd.CommandText = """
            INSERT INTO Playlists (Name, CreatedAt, UpdatedAt, SongCount, IsSystem, SortOrder)
            VALUES ($name, $now, $now, 0, 0,
                    (SELECT COALESCE(MAX(SortOrder), 0) + 1 FROM Playlists))
            """;
        cmd.Parameters.AddWithValue("$name", name.Trim());
        cmd.Parameters.AddWithValue("$now", now);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        using var idCmd = connection.CreateCommand();
        idCmd.CommandText = "SELECT last_insert_rowid()";
        return Convert.ToInt32(await idCmd.ExecuteScalarAsync(ct).ConfigureAwait(false));
    }

    public async Task AddSongAsync(int playlistId, int songId, CancellationToken ct = default)
    {
        await db.EnsureInitializedAsync(ct).ConfigureAwait(false);
        using var connection = db.Open();
        using var transaction = connection.BeginTransaction();
        using (var cmd = connection.CreateCommand())
        {
            cmd.Transaction = transaction;
            cmd.CommandText = """
                INSERT OR IGNORE INTO PlaylistSongs (PlaylistId, SongId, Position)
                VALUES ($pid, $sid,
                        (SELECT COALESCE(MAX(Position), -1) + 1 FROM PlaylistSongs WHERE PlaylistId = $pid))
                """;
            cmd.Parameters.AddWithValue("$pid", playlistId);
            cmd.Parameters.AddWithValue("$sid", songId);
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        using (var touch = connection.CreateCommand())
        {
            touch.Transaction = transaction;
            touch.CommandText = """
                UPDATE Playlists
                SET SongCount = (SELECT COUNT(*) FROM PlaylistSongs WHERE PlaylistId = $pid),
                    UpdatedAt = $now
                WHERE Id = $pid
                """;
            touch.Parameters.AddWithValue("$pid", playlistId);
            touch.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            await touch.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        transaction.Commit();
    }

    public async Task RemoveSongAsync(int playlistId, int songId, CancellationToken ct = default)
    {
        await db.EnsureInitializedAsync(ct).ConfigureAwait(false);
        using var connection = db.Open();
        using var transaction = connection.BeginTransaction();
        using (var cmd = connection.CreateCommand())
        {
            cmd.Transaction = transaction;
            cmd.CommandText = "DELETE FROM PlaylistSongs WHERE PlaylistId = $pid AND SongId = $sid";
            cmd.Parameters.AddWithValue("$pid", playlistId);
            cmd.Parameters.AddWithValue("$sid", songId);
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        using (var touch = connection.CreateCommand())
        {
            touch.Transaction = transaction;
            touch.CommandText = """
                UPDATE Playlists
                SET SongCount = (SELECT COUNT(*) FROM PlaylistSongs WHERE PlaylistId = $pid),
                    UpdatedAt = $now
                WHERE Id = $pid
                """;
            touch.Parameters.AddWithValue("$pid", playlistId);
            touch.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            await touch.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        transaction.Commit();
    }

    public async Task<IReadOnlyList<Song>> GetSongsAsync(int playlistId, CancellationToken ct = default)
    {
        await db.EnsureInitializedAsync(ct).ConfigureAwait(false);
        using var connection = db.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = $"""
            SELECT {SongSql.SelectColumns} {SongSql.From}
            INNER JOIN PlaylistSongs p ON p.SongId = s.Id
            WHERE p.PlaylistId = $pid
            ORDER BY p.Position, p.Id
            """;
        cmd.Parameters.AddWithValue("$pid", playlistId);
        using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var result = new List<Song>();
        while (await reader.ReadAsync(ct).ConfigureAwait(false)) result.Add(SongSql.Read(reader));
        return result;
    }

    private static Playlist ReadPlaylist(Microsoft.Data.Sqlite.SqliteDataReader reader) => new()
    {
        Id = reader.GetInt32(0),
        Name = reader.IsDBNull(1) ? "" : reader.GetString(1),
        CreatedAt = reader.IsDBNull(2) ? 0 : reader.GetInt64(2),
        UpdatedAt = reader.IsDBNull(3) ? 0 : reader.GetInt64(3),
        SongCount = reader.IsDBNull(4) ? 0 : reader.GetInt32(4),
        IsSystem = reader.GetInt32(5) != 0,
        SortOrder = reader.IsDBNull(6) ? 0 : reader.GetInt32(6),
    };
}
