using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Models;
using CatClawMusic.Data.Db;

namespace CatClawMusic.Data.Repositories;

public sealed class HistoryRepository(CatClawDatabase db) : IHistoryRepository
{
    public async Task<IReadOnlyList<Song>> GetRecentAsync(int limit, CancellationToken ct = default)
    {
        await db.EnsureInitializedAsync(ct).ConfigureAwait(false);
        using var connection = db.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = $"""
            SELECT {SongSql.SelectColumns} {SongSql.From}
            INNER JOIN (
                SELECT SongId, MAX(PlayedAt) AS LastPlayed
                FROM PlayHistory
                GROUP BY SongId
                ORDER BY LastPlayed DESC
                LIMIT $limit
            ) h ON h.SongId = s.Id
            ORDER BY h.LastPlayed DESC
            """;
        cmd.Parameters.AddWithValue("$limit", Math.Max(1, limit));
        using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var result = new List<Song>();
        while (await reader.ReadAsync(ct).ConfigureAwait(false)) result.Add(SongSql.Read(reader));
        return result;
    }

    public async Task RecordAsync(int songId, CancellationToken ct = default)
    {
        if (songId <= 0) return;
        await db.EnsureInitializedAsync(ct).ConfigureAwait(false);
        using var connection = db.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO PlayHistory (SongId, PlayedAt, PlayCount)
            VALUES ($id, $at, 1)
            """;
        cmd.Parameters.AddWithValue("$id", songId);
        cmd.Parameters.AddWithValue("$at", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }
}
