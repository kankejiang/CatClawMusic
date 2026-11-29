using System.Diagnostics;
using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Models;
using CatClawMusic.Data.Db;
using Microsoft.Data.Sqlite;

namespace CatClawMusic.Data.Remote;

/// <summary>
/// 把 CatClaw Server 歌曲清单导入本地曲库，对齐 Android <c>CatClawServerImporter</c> +
/// Windows <see cref="RemoteSourceService.UpsertAsync"/> 的落库约定：
///   - <c>RemoteId="catclaw:&lt;id&gt;"</c>，Source=WebDAV、Protocol=WebDAV；
///   - FilePath 是**可播放的 stream URL**（<c>{base}/api/stream/{id}</c>），不存服务端 filePath；
///   - 封面写 <c>RemoteCoverPath</c>（相对路径按服务器根拼绝对 URL），歌词相对路径写 <c>LyricsPath</c>；
///   - 去重按 RemoteId：再次导入是增量更新（同一事务内更新已有行/插入新行）；
///   - 分页拉全量：页大小/总量上限防服务端异常翻页；重复页（服务端忽略分页）自动停止。
/// </summary>
public sealed class CatClawServerImporter : ICatClawServerImporter
{
    private readonly CatClawDatabase _db;

    public CatClawServerImporter(CatClawDatabase db)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
    }

    public async Task<RemoteImportResult> ImportAsync(
        ICatClawServerClient client,
        CatClawServerImportOptions? options = null,
        IProgress<RemoteImportProgress>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        options ??= new CatClawServerImportOptions();
        var stopwatch = Stopwatch.StartNew();
        if (!client.IsConfigured)
            return new RemoteImportResult(0, 0, 0, stopwatch.ElapsedMilliseconds);

        // ── 一、分页拉取（去重 + 上限 + 重复页停止）──────────────────────────
        int pageSize = Math.Clamp(options.PageSize, 1, 1000);
        int maxSongs = Math.Max(1, options.MaxSongs);
        int pageCap = maxSongs / pageSize + 2; // 多留两页容忍服务端页大小不一致
        var songs = new List<CatClawServerSong>(Math.Min(maxSongs, pageSize));
        var seenIds = new HashSet<int>();
        for (int page = 1; page <= pageCap && songs.Count < maxSongs; page++)
        {
            ct.ThrowIfCancellationRequested();
            IReadOnlyList<CatClawServerSong> batch = await client
                .GetSongsAsync(page, pageSize, ct)
                .ConfigureAwait(false);
            if (batch.Count == 0) break;

            int added = 0;
            foreach (CatClawServerSong song in batch)
            {
                if (songs.Count >= maxSongs) break;
                if (song.Id <= 0 || string.IsNullOrWhiteSpace(song.Title)) continue;
                if (!seenIds.Add(song.Id)) continue;
                songs.Add(song);
                added++;
            }
            // 服务端忽略分页时每页都回同一批：没有任何新歌就停，避免死循环。
            if (added == 0) break;
        }

        if (songs.Count == 0)
            return new RemoteImportResult(0, 0, 0, stopwatch.ElapsedMilliseconds);

        // ── 二、单事务落库 ────────────────────────────────────────────────────
        await _db.EnsureInitializedAsync(ct).ConfigureAwait(false);
        using SqliteConnection connection = _db.Open();
        using SqliteTransaction transaction = connection.BeginTransaction();
        var knownRemoteIds = LoadExistingRemoteIds(connection, transaction);
        var artistIds = new Dictionary<string, int>(StringComparer.Ordinal);
        var albumIds = new Dictionary<string, int>(StringComparer.Ordinal);
        var touchedAlbums = new HashSet<int>();
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        int inserted = 0, updated = 0, processed = 0;

        foreach (CatClawServerSong song in songs)
        {
            ct.ThrowIfCancellationRequested();
            processed++;
            string remoteId = CatClawServerRules.RemoteId(song.Id);
            if (knownRemoteIds.TryGetValue(remoteId, out int existingId) && !options.UpdateExisting)
                continue; // 增量模式：已有行完全不动

            string streamUrl = client.ResolveStreamUrl(song.Id);
            if (string.IsNullOrWhiteSpace(streamUrl)) continue;
            string? coverUrl = client.CoverUrl(song.CoverArtPath);
            string? lyricsUrl = client.AssetUrl(song.LyricsPath);

            int artistId = EnsureArtist(connection, transaction, song.Artist, artistIds);
            int albumId = EnsureAlbum(connection, transaction, song.Album, song.Artist, artistId, coverUrl, albumIds);
            if (albumId > 0) touchedAlbums.Add(albumId);

            long modified = NormalizeServerTime(song.DateModified, now);
            if (existingId > 0)
            {
                UpdateSong(connection, transaction, song, existingId, artistId, albumId,
                    streamUrl, coverUrl, lyricsUrl, modified);
                updated++;
            }
            else
            {
                InsertSong(connection, transaction, song, artistId, albumId,
                    streamUrl, coverUrl, lyricsUrl, now, modified);
                inserted++;
            }

            int done = inserted + updated;
            if (done % 20 == 0)
                progress?.Report(new RemoteImportProgress(processed, songs.Count, "导入中"));
        }

        foreach (int albumId in touchedAlbums)
            RefreshAlbumCount(connection, transaction, albumId);
        transaction.Commit();

        stopwatch.Stop();
        progress?.Report(new RemoteImportProgress(songs.Count, songs.Count, "导入完成"));
        return new RemoteImportResult(songs.Count, inserted, updated, stopwatch.ElapsedMilliseconds);
    }

    // ───────────────────────────── 查询/写入 ─────────────────────────────

    /// <summary>已导入过的 CatClaw Server 歌曲（RemoteId → 本地 Songs.Id）。</summary>
    private static Dictionary<string, int> LoadExistingRemoteIds(
        SqliteConnection connection,
        SqliteTransaction transaction)
    {
        var result = new Dictionary<string, int>(StringComparer.Ordinal);
        using var cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = """
            SELECT Id, RemoteId FROM Songs
            WHERE Source = $source AND Protocol = $protocol AND RemoteId LIKE 'catclaw:%'
            """;
        cmd.Parameters.AddWithValue("$source", (int)SongSource.WebDAV);
        cmd.Parameters.AddWithValue("$protocol", (int)ProtocolType.WebDAV);
        using SqliteDataReader reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            if (reader.IsDBNull(1)) continue;
            result[reader.GetString(1)] = reader.GetInt32(0);
        }
        return result;
    }

    private static void InsertSong(
        SqliteConnection connection,
        SqliteTransaction transaction,
        CatClawServerSong song,
        int artistId,
        int albumId,
        string streamUrl,
        string? coverUrl,
        string? lyricsUrl,
        long now,
        long modified)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = """
            INSERT INTO Songs
                (Title, ArtistId, AlbumId, Duration, FilePath, FileSize, Bitrate,
                 TrackNumber, Year, Genre, DateAdded, DateModified, CoverArtPath,
                 LyricsPath, Source, Protocol, RemoteId, MediaStoreId, RemoteCoverPath)
            VALUES
                ($title, $artistId, $albumId, $duration, $path, $size, $bitrate,
                 $track, $year, $genre, $added, $modified, NULL,
                 $lyrics, $source, $protocol, $remoteId, 0, $remoteCover)
            """;
        BindSong(cmd, song, artistId, albumId, streamUrl, coverUrl, lyricsUrl, now, modified);
        cmd.Parameters.AddWithValue("$added", now);
        cmd.ExecuteNonQuery();
    }

    private static void UpdateSong(
        SqliteConnection connection,
        SqliteTransaction transaction,
        CatClawServerSong song,
        int id,
        int artistId,
        int albumId,
        string streamUrl,
        string? coverUrl,
        string? lyricsUrl,
        long modified)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = """
            UPDATE Songs SET
                Title = $title,
                ArtistId = $artistId,
                AlbumId = $albumId,
                Duration = $duration,
                FilePath = $path,
                FileSize = $size,
                Bitrate = $bitrate,
                TrackNumber = $track,
                Year = $year,
                Genre = $genre,
                DateModified = $modified,
                LyricsPath = COALESCE($lyrics, LyricsPath),
                Source = $source,
                Protocol = $protocol,
                RemoteId = $remoteId,
                RemoteCoverPath = $remoteCover
            WHERE Id = $id
            """;
        BindSong(cmd, song, artistId, albumId, streamUrl, coverUrl, lyricsUrl, 0, modified);
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
    }

    private static void BindSong(
        SqliteCommand cmd,
        CatClawServerSong song,
        int artistId,
        int albumId,
        string streamUrl,
        string? coverUrl,
        string? lyricsUrl,
        long now,
        long modified)
    {
        cmd.Parameters.AddWithValue("$title", song.Title);
        cmd.Parameters.AddWithValue("$artistId", artistId);
        cmd.Parameters.AddWithValue("$albumId", albumId);
        cmd.Parameters.AddWithValue("$duration", song.DurationSeconds);
        cmd.Parameters.AddWithValue("$path", streamUrl);
        cmd.Parameters.AddWithValue("$size", song.FileSize);
        cmd.Parameters.AddWithValue("$bitrate", song.Bitrate);
        cmd.Parameters.AddWithValue("$track", song.TrackNumber);
        cmd.Parameters.AddWithValue("$year", song.Year);
        cmd.Parameters.AddWithValue("$genre", (object?)song.Genre ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$modified", modified);
        cmd.Parameters.AddWithValue("$lyrics", (object?)lyricsUrl ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$source", (int)SongSource.WebDAV);
        cmd.Parameters.AddWithValue("$protocol", (int)ProtocolType.WebDAV);
        cmd.Parameters.AddWithValue("$remoteId", CatClawServerRules.RemoteId(song.Id));
        cmd.Parameters.AddWithValue("$remoteCover", (object?)coverUrl ?? DBNull.Value);
    }

    // ─────────────────────────── 艺人/专辑复用 ───────────────────────────

    private static int EnsureArtist(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string name,
        Dictionary<string, int> cache)
    {
        string key = (name ?? "").Trim();
        if (key.Length == 0) return 0;
        if (cache.TryGetValue(key, out int cached)) return cached;

        using var find = connection.CreateCommand();
        find.Transaction = transaction;
        find.CommandText = "SELECT Id FROM Artists WHERE Name = $name ORDER BY Id LIMIT 1";
        find.Parameters.AddWithValue("$name", key);
        object? existing = find.ExecuteScalar();
        int id = existing is null or DBNull ? 0 : Convert.ToInt32(existing);
        if (id == 0)
        {
            using var insert = connection.CreateCommand();
            insert.Transaction = transaction;
            insert.CommandText = "INSERT INTO Artists (Name) VALUES ($name)";
            insert.Parameters.AddWithValue("$name", key);
            insert.ExecuteNonQuery();
            id = LastInsertId(connection, transaction);
        }
        cache[key] = id;
        return id;
    }

    private static int EnsureAlbum(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string title,
        string artist,
        int artistId,
        string? coverUrl,
        Dictionary<string, int> cache)
    {
        string key = (title ?? "").Trim();
        if (key.Length == 0) return 0;
        string cacheKey = $"{artistId}\u001f{key}";
        if (cache.TryGetValue(cacheKey, out int cached)) return cached;

        using var find = connection.CreateCommand();
        find.Transaction = transaction;
        find.CommandText = """
            SELECT Id FROM Albums
            WHERE COALESCE(Title, '') = $title AND COALESCE(ArtistId, 0) = $artistId
            ORDER BY Id LIMIT 1
            """;
        find.Parameters.AddWithValue("$title", key);
        find.Parameters.AddWithValue("$artistId", artistId);
        object? existing = find.ExecuteScalar();
        int id = existing is null or DBNull ? 0 : Convert.ToInt32(existing);
        if (id == 0)
        {
            using var insert = connection.CreateCommand();
            insert.Transaction = transaction;
            insert.CommandText = """
                INSERT INTO Albums (Title, Name, Artist, ArtistId, CoverArtPath, SongCount)
                VALUES ($title, $title, $artist, $artistId, $cover, 0)
                """;
            insert.Parameters.AddWithValue("$title", key);
            insert.Parameters.AddWithValue("$artist", artist ?? "");
            insert.Parameters.AddWithValue("$artistId", artistId);
            insert.Parameters.AddWithValue("$cover", (object?)coverUrl ?? DBNull.Value);
            insert.ExecuteNonQuery();
            id = LastInsertId(connection, transaction);
        }
        else if (!string.IsNullOrWhiteSpace(coverUrl))
        {
            using var cover = connection.CreateCommand();
            cover.Transaction = transaction;
            cover.CommandText = "UPDATE Albums SET CoverArtPath = $cover WHERE Id = $id";
            cover.Parameters.AddWithValue("$cover", coverUrl);
            cover.Parameters.AddWithValue("$id", id);
            cover.ExecuteNonQuery();
        }
        cache[cacheKey] = id;
        return id;
    }

    private static void RefreshAlbumCount(
        SqliteConnection connection,
        SqliteTransaction transaction,
        int albumId)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = """
            UPDATE Albums SET SongCount = (SELECT COUNT(*) FROM Songs s WHERE s.AlbumId = Albums.Id)
            WHERE Id = $id
            """;
        cmd.Parameters.AddWithValue("$id", albumId);
        cmd.ExecuteNonQuery();
    }

    private static int LastInsertId(SqliteConnection connection, SqliteTransaction transaction)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = "SELECT last_insert_rowid()";
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    /// <summary>服务端 dateModified 可能是秒也可能是毫秒；统一成 Windows 远程曲的秒约定。</summary>
    private static long NormalizeServerTime(long value, long fallbackSeconds)
    {
        if (value <= 0) return fallbackSeconds;
        // 大于 1e10 视为毫秒时间戳（秒级到 2286 年都不会超过它）。
        return value > 10_000_000_000 ? value / 1000 : value;
    }
}
