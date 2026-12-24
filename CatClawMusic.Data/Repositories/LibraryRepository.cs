using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Models;
using CatClawMusic.Data.Db;
using Microsoft.Data.Sqlite;

namespace CatClawMusic.Data.Repositories;

public sealed class LibraryRepository(CatClawDatabase db) : ILibraryRepository
{
    /// <summary>
    /// 专辑展示封面的取值表达式：专辑自己的 CoverArtPath → 旧字段 Cover → 同专辑第一首带封面的歌。
    ///
    /// 扫描器只回写 Songs.CoverArtPath，Albums 的封面列一直是 NULL；桌面端列表/货架只读专辑列，
    /// 结果整排都是占位碟片（点进详情页反而有回退所以有封面）。这里统一回退到歌曲封面，
    /// 与 Android `AlbumListItem.sampleFilePath` 从歌曲取图的兜底一致。
    /// </summary>
    private const string AlbumCoverExpr = """
        COALESCE(NULLIF(al.CoverArtPath, ''), NULLIF(al.Cover, ''),
                 (SELECT s.CoverArtPath FROM Songs s
                  WHERE s.AlbumId = al.Id AND s.CoverArtPath IS NOT NULL AND s.CoverArtPath <> ''
                  ORDER BY CASE WHEN s.TrackNumber > 0 THEN 0 ELSE 1 END, s.TrackNumber ASC, s.Id ASC
                  LIMIT 1))
        """;

    public async Task<IReadOnlyList<Song>> GetSongsAsync(CancellationToken ct = default)
    {
        await db.EnsureInitializedAsync(ct).ConfigureAwait(false);
        using var connection = db.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = $"SELECT {SongSql.SelectColumns} {SongSql.From} ORDER BY s.Title COLLATE NOCASE, s.Id";
        return await ReadSongsAsync(cmd, ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<Album>> GetAlbumsAsync(CancellationToken ct = default)
    {
        await db.EnsureInitializedAsync(ct).ConfigureAwait(false);
        using var connection = db.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = $"""
            SELECT al.Id, al.Title, COALESCE(al.Name, ''), COALESCE(al.Artist, ''),
                   {AlbumCoverExpr} AS CoverArtPath,
                   COALESCE(al.SongCount, 0), COALESCE(al.Year, 0), COALESCE(al.ArtistId, 0), al.Cover,
                   COALESCE(al.ReleaseYear, 0)
            FROM Albums al
            ORDER BY COALESCE(NULLIF(al.Title, ''), al.Name, '') COLLATE NOCASE, al.Id
            """;
        using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var result = new List<Album>();
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            result.Add(new Album
            {
                Id = reader.GetInt32(0),
                Title = reader.IsDBNull(1) ? "" : reader.GetString(1),
                Name = reader.IsDBNull(2) ? "" : reader.GetString(2),
                Artist = reader.IsDBNull(3) ? "" : reader.GetString(3),
                CoverArtPath = reader.IsDBNull(4) ? null : reader.GetString(4),
                SongCount = reader.IsDBNull(5) ? 0 : reader.GetInt32(5),
                Year = reader.IsDBNull(6) ? 0 : reader.GetInt32(6),
                ArtistId = reader.IsDBNull(7) ? 0 : reader.GetInt32(7),
                Cover = reader.IsDBNull(8) ? null : reader.GetString(8),
                ReleaseYear = reader.IsDBNull(9) ? 0 : reader.GetInt32(9),
            });
        }
        return result;
    }

    public async Task<IReadOnlyList<Artist>> GetArtistsAsync(CancellationToken ct = default)
    {
        await db.EnsureInitializedAsync(ct).ConfigureAwait(false);
        using var connection = db.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT a.Id, COALESCE(a.Name, ''), a.Cover, a.Gender, a.Birthday, a.Region, a.Description,
                   (SELECT COUNT(*) FROM Songs s WHERE s.ArtistId = a.Id) AS SongCount
            FROM Artists a
            ORDER BY COALESCE(a.Name, '') COLLATE NOCASE, a.Id
            """;
        using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var result = new List<Artist>();
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            result.Add(new Artist
            {
                Id = reader.GetInt32(0),
                Name = reader.IsDBNull(1) ? "" : reader.GetString(1),
                Cover = reader.IsDBNull(2) ? null : reader.GetString(2),
                Gender = reader.IsDBNull(3) ? null : reader.GetString(3),
                Birthday = reader.IsDBNull(4) ? null : reader.GetString(4),
                Region = reader.IsDBNull(5) ? null : reader.GetString(5),
                Description = reader.IsDBNull(6) ? null : reader.GetString(6),
                SongCount = reader.IsDBNull(7) ? 0 : reader.GetInt32(7),
            });
        }
        return result;
    }

    public async Task<Album?> GetAlbumAsync(int id, CancellationToken ct = default)
    {
        await db.EnsureInitializedAsync(ct).ConfigureAwait(false);
        using var connection = db.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = $"""
            SELECT al.Id, al.Title, COALESCE(al.Name, ''), COALESCE(al.Artist, ''),
                   {AlbumCoverExpr} AS CoverArtPath,
                   (SELECT COUNT(*) FROM Songs s WHERE s.AlbumId = al.Id) AS SongCount,
                   COALESCE(al.Year, 0), COALESCE(al.ArtistId, 0), al.Cover, COALESCE(al.ReleaseYear, 0)
            FROM Albums al
            WHERE al.Id = $id
            """;
        cmd.Parameters.AddWithValue("$id", id);
        using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await reader.ReadAsync(ct).ConfigureAwait(false) ? ReadAlbum(reader) : null;
    }

    public async Task<Artist?> GetArtistAsync(int id, CancellationToken ct = default)
    {
        await db.EnsureInitializedAsync(ct).ConfigureAwait(false);
        using var connection = db.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT a.Id, COALESCE(a.Name, ''), a.Cover, a.Gender, a.Birthday, a.Region, a.Description,
                   (SELECT COUNT(*) FROM Songs s WHERE s.ArtistId = a.Id) AS SongCount
            FROM Artists a
            WHERE a.Id = $id
            """;
        cmd.Parameters.AddWithValue("$id", id);
        using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false)) return null;
        return new Artist
        {
            Id = reader.GetInt32(0),
            Name = reader.IsDBNull(1) ? "" : reader.GetString(1),
            Cover = reader.IsDBNull(2) ? null : reader.GetString(2),
            Gender = reader.IsDBNull(3) ? null : reader.GetString(3),
            Birthday = reader.IsDBNull(4) ? null : reader.GetString(4),
            Region = reader.IsDBNull(5) ? null : reader.GetString(5),
            Description = reader.IsDBNull(6) ? null : reader.GetString(6),
            SongCount = reader.IsDBNull(7) ? 0 : reader.GetInt32(7),
        };
    }

    public async Task<IReadOnlyList<Album>> GetAlbumsByArtistAsync(int artistId, CancellationToken ct = default)
    {
        await db.EnsureInitializedAsync(ct).ConfigureAwait(false);
        using var connection = db.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = $"""
            SELECT al.Id, al.Title, COALESCE(al.Name, ''), COALESCE(al.Artist, ''),
                   {AlbumCoverExpr} AS CoverArtPath,
                   (SELECT COUNT(*) FROM Songs s WHERE s.AlbumId = al.Id) AS SongCount,
                   COALESCE(al.Year, 0), COALESCE(al.ArtistId, 0), al.Cover, COALESCE(al.ReleaseYear, 0)
            FROM Albums al
            WHERE al.ArtistId = $id
               OR EXISTS (SELECT 1 FROM Songs s WHERE s.AlbumId = al.Id AND s.ArtistId = $id)
            ORDER BY COALESCE(NULLIF(al.Title, ''), al.Name, '') COLLATE NOCASE, al.Id
            """;
        cmd.Parameters.AddWithValue("$id", artistId);
        using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var result = new List<Album>();
        while (await reader.ReadAsync(ct).ConfigureAwait(false)) result.Add(ReadAlbum(reader));
        return result;
    }

    private static Album ReadAlbum(SqliteDataReader reader) => new()
    {
        Id = reader.GetInt32(0),
        Title = reader.IsDBNull(1) ? "" : reader.GetString(1),
        Name = reader.IsDBNull(2) ? "" : reader.GetString(2),
        Artist = reader.IsDBNull(3) ? "" : reader.GetString(3),
        CoverArtPath = reader.IsDBNull(4) ? null : reader.GetString(4),
        SongCount = reader.IsDBNull(5) ? 0 : reader.GetInt32(5),
        Year = reader.IsDBNull(6) ? 0 : reader.GetInt32(6),
        ArtistId = reader.IsDBNull(7) ? 0 : reader.GetInt32(7),
        Cover = reader.IsDBNull(8) ? null : reader.GetString(8),
        ReleaseYear = reader.IsDBNull(9) ? 0 : reader.GetInt32(9),
    };

    public async Task<Song?> GetSongAsync(int id, CancellationToken ct = default)
    {
        await db.EnsureInitializedAsync(ct).ConfigureAwait(false);
        using var connection = db.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = $"SELECT {SongSql.SelectColumns} {SongSql.From} WHERE s.Id = $id";
        cmd.Parameters.AddWithValue("$id", id);
        using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await reader.ReadAsync(ct).ConfigureAwait(false) ? SongSql.Read(reader) : null;
    }

    public async Task<IReadOnlyList<Song>> GetSongsByAlbumAsync(int albumId, CancellationToken ct = default)
    {
        await db.EnsureInitializedAsync(ct).ConfigureAwait(false);
        using var connection = db.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = $"""
            SELECT {SongSql.SelectColumns} {SongSql.From}
            WHERE s.AlbumId = $albumId
            ORDER BY COALESCE(s.TrackNumber, 0), s.Title COLLATE NOCASE, s.Id
            """;
        cmd.Parameters.AddWithValue("$albumId", albumId);
        return await ReadSongsAsync(cmd, ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<Song>> GetSongsByArtistAsync(int artistId, CancellationToken ct = default)
    {
        await db.EnsureInitializedAsync(ct).ConfigureAwait(false);
        using var connection = db.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = $"""
            SELECT {SongSql.SelectColumns} {SongSql.From}
            WHERE s.ArtistId = $artistId
            ORDER BY COALESCE(al.Title, al.Name, '') COLLATE NOCASE, COALESCE(s.TrackNumber, 0), s.Title COLLATE NOCASE
            """;
        cmd.Parameters.AddWithValue("$artistId", artistId);
        return await ReadSongsAsync(cmd, ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<Song>> SearchAsync(string query, CancellationToken ct = default)
    {
        await db.EnsureInitializedAsync(ct).ConfigureAwait(false);
        string q = query.Trim();
        if (q.Length == 0) return await GetSongsAsync(ct).ConfigureAwait(false);
        using var connection = db.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = $"""
            SELECT {SongSql.SelectColumns} {SongSql.From}
            WHERE s.Title LIKE $q OR COALESCE(a.Name, '') LIKE $q
               OR COALESCE(al.Title, al.Name, '') LIKE $q
            ORDER BY s.Title COLLATE NOCASE, s.Id
            """;
        cmd.Parameters.AddWithValue("$q", $"%{q}%");
        return await ReadSongsAsync(cmd, ct).ConfigureAwait(false);
    }

    public async Task<int> GetSongCountAsync(CancellationToken ct = default)
    {
        await db.EnsureInitializedAsync(ct).ConfigureAwait(false);
        using var connection = db.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM Songs WHERE Source = 0";
        object? value = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return value is null ? 0 : Convert.ToInt32(value);
    }

    private static async Task<IReadOnlyList<Song>> ReadSongsAsync(SqliteCommand cmd, CancellationToken ct)
    {
        using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var result = new List<Song>();
        while (await reader.ReadAsync(ct).ConfigureAwait(false)) result.Add(SongSql.Read(reader));
        return result;
    }
}
