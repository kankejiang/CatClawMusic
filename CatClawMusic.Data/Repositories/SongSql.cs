using CatClawMusic.Core.Models;
using Microsoft.Data.Sqlite;

namespace CatClawMusic.Data.Repositories;

/// <summary>Songs 查询的公共 SELECT 与行映射；所有曲库查询共用一份，避免列顺序漂移。</summary>
internal static class SongSql
{
    public const string SelectColumns = """
        s.Id, s.Title,
        COALESCE(a.Name, '') AS ArtistName,
        COALESCE(NULLIF(al.Title, ''), al.Name, '') AS AlbumName,
        s.Duration, s.FilePath, s.FileSize, s.Bitrate, s.TrackNumber, s.Year, s.Genre,
        s.DateAdded, s.DateModified, s.CoverArtPath, s.LyricsPath, s.Source, s.Protocol,
        s.RemoteId, s.MediaStoreId, s.RemoteCoverPath, s.ArtistId, s.AlbumId
        """;

    public const string From = """
        FROM Songs s
        LEFT JOIN Artists a ON a.Id = s.ArtistId
        LEFT JOIN Albums al ON al.Id = s.AlbumId
        """;

    public static Song Read(SqliteDataReader reader)
    {
        return new Song
        {
            Id = reader.GetInt32(0),
            Title = reader.IsDBNull(1) ? "" : reader.GetString(1),
            Artist = reader.IsDBNull(2) ? "" : reader.GetString(2),
            Album = reader.IsDBNull(3) ? "" : reader.GetString(3),
            DurationSeconds = reader.IsDBNull(4) ? 0 : reader.GetInt32(4),
            FilePath = reader.IsDBNull(5) ? "" : reader.GetString(5),
            FileSizeBytes = reader.IsDBNull(6) ? 0 : reader.GetInt64(6),
            BitrateKbps = reader.IsDBNull(7) ? 0 : reader.GetInt32(7),
            TrackNumber = reader.IsDBNull(8) ? 0 : reader.GetInt32(8),
            Year = reader.IsDBNull(9) ? 0 : reader.GetInt32(9),
            Genre = reader.IsDBNull(10) ? null : reader.GetString(10),
            DateAdded = reader.IsDBNull(11) ? 0 : reader.GetInt64(11),
            DateModified = reader.IsDBNull(12) ? 0 : reader.GetInt64(12),
            CoverArtPath = reader.IsDBNull(13) ? null : reader.GetString(13),
            LyricsPath = reader.IsDBNull(14) ? null : reader.GetString(14),
            Source = (SongSource)(reader.IsDBNull(15) ? 0 : reader.GetInt32(15)),
            Protocol = (ProtocolType)(reader.IsDBNull(16) ? 0 : reader.GetInt32(16)),
            RemoteId = reader.IsDBNull(17) ? null : reader.GetString(17),
            MediaStoreId = reader.IsDBNull(18) ? 0 : reader.GetInt64(18),
            RemoteCoverPath = reader.IsDBNull(19) ? null : reader.GetString(19),
            ArtistId = reader.IsDBNull(20) ? 0 : reader.GetInt32(20),
            AlbumId = reader.IsDBNull(21) ? 0 : reader.GetInt32(21),
        };
    }
}
