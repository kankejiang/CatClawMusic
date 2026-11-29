using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Models;
using CatClawMusic.Data.Db;

namespace CatClawMusic.Data.Repositories;

public sealed class FavoriteRepository(CatClawDatabase db) : IFavoriteRepository
{
    public async Task<IReadOnlySet<int>> GetFavoriteIdsAsync(CancellationToken ct = default)
    {
        await db.EnsureInitializedAsync(ct).ConfigureAwait(false);
        using var connection = db.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT SongId FROM Favorites";
        using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var result = new HashSet<int>();
        while (await reader.ReadAsync(ct).ConfigureAwait(false)) result.Add(reader.GetInt32(0));
        return result;
    }

    public async Task<IReadOnlyList<Song>> GetFavoritesAsync(CancellationToken ct = default)
    {
        await db.EnsureInitializedAsync(ct).ConfigureAwait(false);
        using var connection = db.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = $"""
            SELECT {SongSql.SelectColumns} {SongSql.From}
            INNER JOIN Favorites f ON f.SongId = s.Id
            ORDER BY f.AddedAt DESC, s.Id
            """;
        using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var result = new List<Song>();
        while (await reader.ReadAsync(ct).ConfigureAwait(false)) result.Add(SongSql.Read(reader));
        return result;
    }

    public async Task ToggleAsync(int songId, CancellationToken ct = default)
    {
        await db.EnsureInitializedAsync(ct).ConfigureAwait(false);
        using var connection = db.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM Favorites WHERE SongId = $id";
        cmd.Parameters.AddWithValue("$id", songId);
        bool exists = Convert.ToInt64(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false)) > 0;

        using var write = connection.CreateCommand();
        if (exists)
        {
            write.CommandText = "DELETE FROM Favorites WHERE SongId = $id";
        }
        else
        {
            write.CommandText = "INSERT INTO Favorites (SongId, AddedAt) VALUES ($id, $at)";
            write.Parameters.AddWithValue("$at", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        }
        write.Parameters.AddWithValue("$id", songId);
        await write.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }
}
