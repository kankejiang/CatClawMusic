using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Diagnostics;
using CatClawMusic.Data.Db;
using Microsoft.Data.Sqlite;

namespace CatClawMusic.Data.Library;

/// <summary>
/// 标签写盘后的曲库行同步，逐项对齐 Android <c>lyrico/write/TagSyncService.kt</c>：
///   - Title/ArtistId/AlbumId/Genre/Year/TrackNumber 写回 <c>Songs</c>（表里没有
///     DiscNumber/Composer/Lyricist/Comment 列，不臆造；DateModified 刷新）；
///   - 艺人按名字复用（忽略大小写/首尾空白），没有才插 <c>Artists(Name)</c>；
///   - 专辑按「标题 + ArtistId」复用（与扫描入库同一约定），没有才插
///     <c>Albums(Title, Name, Artist, SongCount, Year, ArtistId, ReleaseYear)</c>；
///   - <c>Albums.SongCount</c> 是物化列（列表页直接读它），换专辑后刷新新旧两张；
///     <c>Artists.SongCount</c> 不是列（仓库查询用子查询现算），无需维护；
///   - SongArtists 主艺人关系同步，避免统计页 artist 维度漂移；
///   - 空标签字段保持数据库原值（与 Android 的 ifBlank 语义一致），不把用户没改的列清空。
///
/// 契约：不抛异常（除调用方取消），失败返回 <see cref="TagSyncResult"/> 并写诊断日志。
/// </summary>
public sealed class TagSyncService : ITagSyncService
{
    private const string DiagnosticTag = "TagSync";

    private readonly CatClawDatabase _db;
    private readonly IDiagnosticService? _diagnostics;

    public TagSyncService(CatClawDatabase db, IDiagnosticService? diagnostics = null)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _diagnostics = diagnostics;
    }

    public async Task<TagSyncResult> SyncAsync(int songId, EditableTags tags, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(tags);
        try
        {
            await _db.EnsureInitializedAsync(ct).ConfigureAwait(false);
            using SqliteConnection connection = _db.Open();
            SongSnapshot? song = ReadSong(connection, songId);
            if (song is null)
            {
                _diagnostics?.Log(DiagnosticLevel.Warn, DiagnosticTag, $"跳过同步：歌曲 {songId} 不存在");
                return TagSyncResult.Skipped("歌曲不存在");
            }
            if (song.IsRemote)
            {
                _diagnostics?.Log(DiagnosticLevel.Debug, DiagnosticTag, $"跳过同步：歌曲 {songId} 是远程曲目");
                return TagSyncResult.Skipped("远程曲目不同步曲库");
            }

            // ── 计算目标值（空值保持原值，对齐 Android ifBlank 语义）────────────
            string title = string.IsNullOrWhiteSpace(tags.Title) ? song.Title : tags.Title.Trim();
            int year = ParseLeadingYear(tags.Date);
            if (year <= 0) year = song.Year;
            int track = ParseInt(tags.TrackNumber);
            if (track <= 0) track = song.TrackNumber;
            string? genre = string.IsNullOrWhiteSpace(tags.Genre) ? song.Genre : tags.Genre.Trim();

            int artistId = song.ArtistId;
            if (!string.IsNullOrWhiteSpace(tags.Artist)) artistId = EnsureArtist(connection, tags.Artist.Trim());
            int albumId = song.AlbumId;
            if (!string.IsNullOrWhiteSpace(tags.Album))
            {
                string albumArtist = string.IsNullOrWhiteSpace(tags.Artist) ? song.ArtistName : tags.Artist.Trim();
                albumId = EnsureAlbum(connection, tags.Album.Trim(), albumArtist, artistId, year);
            }

            bool changed =
                !string.Equals(title, song.Title, StringComparison.Ordinal) ||
                artistId != song.ArtistId ||
                albumId != song.AlbumId ||
                !string.Equals(genre ?? "", song.Genre ?? "", StringComparison.Ordinal) ||
                year != song.Year ||
                track != song.TrackNumber;

            if (!changed)
            {
                _diagnostics?.Log(DiagnosticLevel.Debug, DiagnosticTag, $"歌曲 {songId} 曲库行已是最新");
                return TagSyncResult.Success(changed: false, "曲库行已是最新");
            }

            using (var update = connection.CreateCommand())
            {
                update.CommandText = """
                    UPDATE Songs SET
                        Title = $title,
                        ArtistId = $artistId,
                        AlbumId = $albumId,
                        Genre = $genre,
                        Year = $year,
                        TrackNumber = $track,
                        DateModified = $now
                    WHERE Id = $id
                    """;
                update.Parameters.AddWithValue("$title", title);
                update.Parameters.AddWithValue("$artistId", artistId > 0 ? artistId : DBNull.Value);
                update.Parameters.AddWithValue("$albumId", albumId > 0 ? albumId : DBNull.Value);
                update.Parameters.AddWithValue("$genre", NullIfBlank(genre));
                update.Parameters.AddWithValue("$year", year);
                update.Parameters.AddWithValue("$track", track);
                update.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToUnixTimeSeconds());
                update.Parameters.AddWithValue("$id", songId);
                if (update.ExecuteNonQuery() == 0)
                {
                    _diagnostics?.Log(DiagnosticLevel.Warn, DiagnosticTag, $"同步失败：歌曲 {songId} 行已消失");
                    return TagSyncResult.Failed("歌曲不存在或已删除");
                }
            }

            if (artistId != song.ArtistId) SyncSongArtistLink(connection, songId, artistId);
            RefreshAlbumSongCounts(connection, song.AlbumId, albumId);

            _diagnostics?.Log(
                DiagnosticLevel.Info,
                DiagnosticTag,
                $"歌曲 {songId} 曲库行已同步（标题/艺人/专辑/流派/年份/音轨）");
            return TagSyncResult.Success(changed: true, "曲库行已同步");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception error)
        {
            _diagnostics?.Log(
                DiagnosticLevel.Error,
                DiagnosticTag,
                $"歌曲 {songId} 曲库同步失败：{error.GetType().Name}: {error.Message}");
            return TagSyncResult.Failed($"曲库同步失败：{error.GetType().Name}: {error.Message}");
        }
    }

    // ─────────────────────────────── 读 ───────────────────────────────

    private static SongSnapshot? ReadSong(SqliteConnection connection, int songId)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT s.Title, COALESCE(s.ArtistId, 0), COALESCE(s.AlbumId, 0),
                   s.Genre, COALESCE(s.Year, 0), COALESCE(s.TrackNumber, 0),
                   COALESCE(s.Source, 0), COALESCE(s.FilePath, ''), COALESCE(a.Name, '')
            FROM Songs s
            LEFT JOIN Artists a ON a.Id = s.ArtistId
            WHERE s.Id = $id
            """;
        cmd.Parameters.AddWithValue("$id", songId);
        using SqliteDataReader reader = cmd.ExecuteReader();
        if (!reader.Read()) return null;
        return new SongSnapshot(
            Title: reader.IsDBNull(0) ? "" : reader.GetString(0),
            ArtistId: reader.GetInt32(1),
            AlbumId: reader.GetInt32(2),
            Genre: reader.IsDBNull(3) ? null : reader.GetString(3),
            Year: reader.GetInt32(4),
            TrackNumber: reader.GetInt32(5),
            Source: reader.GetInt32(6),
            FilePath: reader.GetString(7),
            ArtistName: reader.GetString(8));
    }

    // ─────────────────────────── 艺人/专辑 ───────────────────────────

    /// <summary>按名字复用艺人（忽略大小写/首尾空白）；没有则插入。</summary>
    private static int EnsureArtist(SqliteConnection connection, string name)
    {
        using (var find = connection.CreateCommand())
        {
            find.CommandText = """
                SELECT Id FROM Artists
                WHERE TRIM(COALESCE(Name, '')) COLLATE NOCASE = $name COLLATE NOCASE
                ORDER BY Id LIMIT 1
                """;
            find.Parameters.AddWithValue("$name", name);
            object? found = find.ExecuteScalar();
            if (found is not null and not DBNull) return Convert.ToInt32(found);
        }
        using var insert = connection.CreateCommand();
        insert.CommandText = "INSERT INTO Artists (Name) VALUES ($name); SELECT last_insert_rowid();";
        insert.Parameters.AddWithValue("$name", name);
        return Convert.ToInt32(insert.ExecuteScalar());
    }

    /// <summary>
    /// 按「标题 + ArtistId」复用专辑（与 <c>FileLibraryScanner.EnsureAlbum</c> 同一约定）；
    /// 没有则按扫描入库同样的列插一行（SongCount 由刷新逻辑重算）。
    /// </summary>
    private static int EnsureAlbum(
        SqliteConnection connection,
        string title,
        string artistName,
        int artistId,
        int year)
    {
        using (var find = connection.CreateCommand())
        {
            find.CommandText = """
                SELECT Id FROM Albums
                WHERE COALESCE(NULLIF(Title, ''), Name, '') COLLATE NOCASE = $title COLLATE NOCASE
                  AND COALESCE(ArtistId, 0) = $artistId
                ORDER BY Id LIMIT 1
                """;
            find.Parameters.AddWithValue("$title", title);
            find.Parameters.AddWithValue("$artistId", artistId > 0 ? artistId : 0);
            object? found = find.ExecuteScalar();
            if (found is not null and not DBNull) return Convert.ToInt32(found);
        }
        using var insert = connection.CreateCommand();
        insert.CommandText = """
            INSERT INTO Albums (Title, Name, Artist, SongCount, Year, ArtistId, ReleaseYear)
            VALUES ($title, $title, $artist, 0, $year, $artistId, $year);
            SELECT last_insert_rowid();
            """;
        insert.Parameters.AddWithValue("$title", title);
        insert.Parameters.AddWithValue("$artist", artistName.Trim());
        insert.Parameters.AddWithValue("$year", year);
        insert.Parameters.AddWithValue("$artistId", artistId > 0 ? artistId : DBNull.Value);
        return Convert.ToInt32(insert.ExecuteScalar());
    }

    /// <summary>主艺人关系同步（SongArtists 目前只存主艺人；换艺人时整体替换）。</summary>
    private static void SyncSongArtistLink(SqliteConnection connection, int songId, int artistId)
    {
        using (var delete = connection.CreateCommand())
        {
            delete.CommandText = "DELETE FROM SongArtists WHERE SongId = $id";
            delete.Parameters.AddWithValue("$id", songId);
            delete.ExecuteNonQuery();
        }
        if (artistId <= 0) return;
        using var insert = connection.CreateCommand();
        insert.CommandText = "INSERT INTO SongArtists (SongId, ArtistId) VALUES ($id, $artistId)";
        insert.Parameters.AddWithValue("$id", songId);
        insert.Parameters.AddWithValue("$artistId", artistId);
        insert.ExecuteNonQuery();
    }

    /// <summary>Albums.SongCount 是物化列（GetAlbumsAsync 直接读），换专辑后刷新新旧两张。</summary>
    private static void RefreshAlbumSongCounts(SqliteConnection connection, int oldAlbumId, int newAlbumId)
    {
        foreach (int albumId in new[] { oldAlbumId, newAlbumId }.Distinct())
        {
            if (albumId <= 0) continue;
            using var refresh = connection.CreateCommand();
            refresh.CommandText = """
                UPDATE Albums SET SongCount = (SELECT COUNT(*) FROM Songs s WHERE s.AlbumId = Albums.Id)
                WHERE Id = $id
                """;
            refresh.Parameters.AddWithValue("$id", albumId);
            refresh.ExecuteNonQuery();
        }
    }

    // ─────────────────────────────── 工具 ───────────────────────────────

    private static object NullIfBlank(string? value) =>
        string.IsNullOrWhiteSpace(value) ? DBNull.Value : value.Trim();

    private static int ParseInt(string? value) =>
        int.TryParse(value?.Trim(), out int parsed) ? parsed : 0;

    /// <summary>从 <c>2026</c> / <c>2026-09-24</c> 里取前四位年份；取不到返回 0（Android 同）。</summary>
    private static int ParseLeadingYear(string? date)
    {
        string trimmed = (date ?? "").Trim();
        if (trimmed.Length == 0) return 0;
        string head = trimmed.Length <= 4 ? trimmed : trimmed[..4];
        return int.TryParse(head, out int year) ? year : 0;
    }

    private sealed record SongSnapshot(
        string Title,
        int ArtistId,
        int AlbumId,
        string? Genre,
        int Year,
        int TrackNumber,
        int Source,
        string FilePath,
        string ArtistName)
    {
        public bool IsRemote =>
            Source != 0 ||
            FilePath.StartsWith("http", StringComparison.OrdinalIgnoreCase) ||
            FilePath.StartsWith("smb", StringComparison.OrdinalIgnoreCase) ||
            FilePath.StartsWith(@"\\", StringComparison.Ordinal);
    }
}
