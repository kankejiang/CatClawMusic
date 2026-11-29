using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Library;
using CatClawMusic.Data.Db;
using Microsoft.Data.Sqlite;

namespace CatClawMusic.Data.Library;

/// <summary>
/// Windows 本地曲库扫描：递归枚举目录，TagLibSharp 读标签/时长/内嵌封面，
/// 按 FilePath 唯一增量 upsert，识别同名 .lrc/.ttml/.xml/.krc/.qrc 侧车。
/// </summary>
public sealed class FileLibraryScanner(CatClawDatabase db, IAppPaths paths) : IMusicScanService
{
    private static readonly HashSet<string> AudioExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp3", ".flac", ".m4a", ".aac", ".wav", ".ogg", ".opus", ".ape", ".wma", ".aif", ".aiff",
    };

    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task<ScanResult> ScanAsync(
        IReadOnlyList<string> folders,
        IProgress<ScanProgress>? progress = null,
        CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await db.EnsureInitializedAsync(ct).ConfigureAwait(false);
            return await Task.Run(() => ScanCore(folders, progress, ct), ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private ScanResult ScanCore(
        IReadOnlyList<string> folders,
        IProgress<ScanProgress>? progress,
        CancellationToken ct)
    {
        var files = new List<string>();
        // 只有「本轮真的完整枚举过」的根目录才允许在扫描末尾删除其下失效记录：
        // 外接盘未插 / 网络盘离线 / 根目录中途抛权限异常时，对应记录必须保留。
        var scannedRoots = new List<string>();
        foreach (string folder in folders)
        {
            if (ct.IsCancellationRequested) break;
            string path = folder.Trim();
            if (path.Length == 0 || !Directory.Exists(path)) continue;
            bool complete = true;
            try
            {
                foreach (string file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
                {
                    if (AudioExtensions.Contains(Path.GetExtension(file))) files.Add(file);
                }
            }
            catch (UnauthorizedAccessException)
            {
                // 某个子目录没权限：跳过该目录，并放弃本轮对该根的删除判定（保守）。
                complete = false;
            }
            if (complete) scannedRoots.Add(Path.GetFullPath(path));
        }

        using var connection = db.Open();
        var existing = LoadExistingLocalSongs(connection);
        var artists = LoadArtists(connection);
        var albums = LoadAlbums(connection);

        int scanned = 0, inserted = 0, updated = 0;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Directory.CreateDirectory(paths.CoversDirectory);

        foreach (string file in files)
        {
            if (ct.IsCancellationRequested) break;
            scanned++;
            if (scanned % 25 == 0 || scanned == 1)
                progress?.Report(new ScanProgress(scanned, files.Count, file));
            try
            {
                string fullPath = Path.GetFullPath(file);
                seen.Add(fullPath);
                var tags = ReadTags(fullPath);
                int artistId = EnsureArtist(connection, artists, tags.Artist);
                int albumId = EnsureAlbum(connection, albums, tags.Album, tags.Artist, artistId, tags.Year);

                long fileSize = new FileInfo(fullPath).Length;
                long modified = new DateTimeOffset(File.GetLastWriteTimeUtc(fullPath)).ToUnixTimeMilliseconds();
                long added = existing.TryGetValue(fullPath, out var old) ? old.DateAdded
                    : DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

                int songId;
                if (existing.TryGetValue(fullPath, out var oldSong))
                {
                    songId = oldSong.Id;
                    using var update = connection.CreateCommand();
                    update.CommandText = """
                        UPDATE Songs SET Title=$title, ArtistId=$artistId, AlbumId=$albumId, Duration=$duration,
                            FileSize=$size, Bitrate=$bitrate, TrackNumber=$track, Year=$year, Genre=$genre,
                            DateModified=$modified, DateAdded=$added, Source=0, Protocol=0, MediaStoreId=0,
                            RemoteId=NULL, RemoteCoverPath=NULL
                        WHERE Id=$id
                        """;
                    BindMetadata(update, tags, title: tags.Title, artistId, albumId, fileSize, modified, added);
                    update.Parameters.AddWithValue("$id", songId);
                    update.ExecuteNonQuery();
                    updated++;
                }
                else
                {
                    using var insert = connection.CreateCommand();
                    insert.CommandText = """
                        INSERT INTO Songs
                            (Title, ArtistId, AlbumId, Duration, FilePath, FileSize, Bitrate, TrackNumber, Year,
                             Genre, DateAdded, DateModified, CoverArtPath, LyricsPath, Source, Protocol,
                             RemoteId, MediaStoreId, RemoteCoverPath)
                        VALUES
                            ($title, $artistId, $albumId, $duration, $path, $size, $bitrate, $track, $year,
                             $genre, $added, $modified, NULL, NULL, 0, 0, NULL, 0, NULL)
                        """;
                    BindMetadata(insert, tags, title: tags.Title, artistId, albumId, fileSize, modified, added);
                    insert.Parameters.AddWithValue("$path", fullPath);
                    insert.ExecuteNonQuery();
                    songId = LastInsertId(connection);
                    inserted++;
                }

                string? coverPath = WriteCover(connection, songId, tags.Pictures);
                string? lyricsPath = SidecarLyrics(fullPath);
                using (var pathsCmd = connection.CreateCommand())
                {
                    pathsCmd.CommandText = "UPDATE Songs SET CoverArtPath=$cover, LyricsPath=$lyrics WHERE Id=$id";
                    BindNullable(pathsCmd, "$cover", coverPath);
                    BindNullable(pathsCmd, "$lyrics", lyricsPath);
                    pathsCmd.Parameters.AddWithValue("$id", songId);
                    pathsCmd.ExecuteNonQuery();
                }

                using (var link = connection.CreateCommand())
                {
                    link.CommandText = """
                        INSERT INTO SongArtists (SongId, ArtistId)
                        SELECT $sid, $aid
                        WHERE NOT EXISTS (SELECT 1 FROM SongArtists WHERE SongId=$sid AND ArtistId=$aid)
                        """;
                    link.Parameters.AddWithValue("$sid", songId);
                    link.Parameters.AddWithValue("$aid", artistId);
                    link.ExecuteNonQuery();
                }
            }
            catch (Exception)
            {
                // 单个坏文件（损坏标签/权限）不终止整次扫描
            }
        }

        int removed = 0;
        // 逐根判定（Android MediaScanRules.stalePaths 的桌面等价物）：缺失文件只有落在
        // 本轮完整枚举过的根目录下才算失效，避免离线外接盘/网络盘被误删整库。
        var stale = MediaScanRules.StalePathsUnderRoots(existing.Keys.ToList(), seen, scannedRoots);
        foreach (string path in stale)
        {
            if (!existing.TryGetValue(path, out OldSong? old)) continue;
            using var delete = connection.CreateCommand();
            delete.CommandText = "DELETE FROM Songs WHERE Id=$id";
            delete.Parameters.AddWithValue("$id", old.Id);
            delete.ExecuteNonQuery();
            using var links = connection.CreateCommand();
            links.CommandText = "DELETE FROM SongArtists WHERE SongId=$id";
            links.Parameters.AddWithValue("$id", old.Id);
            links.ExecuteNonQuery();
            removed++;
        }

        using (var refresh = connection.CreateCommand())
        {
            refresh.CommandText = """
                UPDATE Albums SET SongCount =
                    (SELECT COUNT(*) FROM Songs s WHERE s.AlbumId = Albums.Id)
                """;
            refresh.ExecuteNonQuery();
        }

        progress?.Report(new ScanProgress(scanned, files.Count, ""));
        return new ScanResult(scanned, inserted, updated, removed);
    }

    private static void BindMetadata(
        SqliteCommand cmd,
        TrackTags tags,
        string title,
        int artistId,
        int albumId,
        long fileSize,
        long modified,
        long added)
    {
        cmd.Parameters.AddWithValue("$title", title);
        cmd.Parameters.AddWithValue("$artistId", artistId);
        cmd.Parameters.AddWithValue("$albumId", albumId);
        cmd.Parameters.AddWithValue("$duration", tags.DurationSeconds);
        cmd.Parameters.AddWithValue("$size", fileSize);
        cmd.Parameters.AddWithValue("$bitrate", tags.BitrateKbps);
        cmd.Parameters.AddWithValue("$track", tags.TrackNumber);
        cmd.Parameters.AddWithValue("$year", tags.Year);
        cmd.Parameters.AddWithValue("$genre", tags.Genre);
        cmd.Parameters.AddWithValue("$modified", modified);
        cmd.Parameters.AddWithValue("$added", added);
    }

    private static void BindNullable(SqliteCommand cmd, string name, string? value)
    {
        var parameter = cmd.Parameters.Add(name, SqliteType.Text);
        parameter.Value = value ?? (object)DBNull.Value;
    }

    private static Dictionary<string, OldSong> LoadExistingLocalSongs(SqliteConnection connection)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT Id, FilePath, DateAdded FROM Songs WHERE Source = 0";
        using var reader = cmd.ExecuteReader();
        var result = new Dictionary<string, OldSong>(StringComparer.OrdinalIgnoreCase);
        while (reader.Read())
        {
            string path = reader.IsDBNull(1) ? "" : reader.GetString(1);
            if (path.Length == 0) continue;
            result[path] = new OldSong(reader.GetInt32(0), reader.IsDBNull(2) ? 0 : reader.GetInt64(2));
        }
        return result;
    }

    private static Dictionary<string, int> LoadArtists(SqliteConnection connection)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT Id, Name FROM Artists";
        using var reader = cmd.ExecuteReader();
        var result = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        while (reader.Read())
        {
            string name = reader.IsDBNull(1) ? "" : reader.GetString(1);
            result[name] = reader.GetInt32(0);
        }
        return result;
    }

    private static Dictionary<string, int> LoadAlbums(SqliteConnection connection)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT Id, COALESCE(NULLIF(Title, ''), Name, ''), COALESCE(ArtistId, 0) FROM Albums";
        using var reader = cmd.ExecuteReader();
        var result = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        while (reader.Read())
        {
            string title = reader.IsDBNull(1) ? "" : reader.GetString(1);
            int artistId = reader.IsDBNull(2) ? 0 : reader.GetInt32(2);
            result[AlbumKey(title, artistId)] = reader.GetInt32(0);
        }
        return result;
    }

    private static int EnsureArtist(SqliteConnection connection, Dictionary<string, int> cache, string name)
    {
        string value = string.IsNullOrWhiteSpace(name) ? "未知艺术家" : name.Trim();
        if (cache.TryGetValue(value, out int id)) return id;
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "INSERT INTO Artists (Name) VALUES ($name)";
        cmd.Parameters.AddWithValue("$name", value);
        cmd.ExecuteNonQuery();
        id = LastInsertId(connection);
        cache[value] = id;
        return id;
    }

    private static int EnsureAlbum(
        SqliteConnection connection,
        Dictionary<string, int> cache,
        string album,
        string artist,
        int artistId,
        int year)
    {
        string value = string.IsNullOrWhiteSpace(album) ? "未知专辑" : album.Trim();
        string key = AlbumKey(value, artistId);
        if (cache.TryGetValue(key, out int id)) return id;
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO Albums (Title, Name, Artist, SongCount, Year, ArtistId, ReleaseYear)
            VALUES ($title, $title, $artist, 0, $year, $artistId, $year)
            """;
        cmd.Parameters.AddWithValue("$title", value);
        cmd.Parameters.AddWithValue("$artist", artist.Trim());
        cmd.Parameters.AddWithValue("$year", year);
        cmd.Parameters.AddWithValue("$artistId", artistId);
        cmd.ExecuteNonQuery();
        id = LastInsertId(connection);
        cache[key] = id;
        return id;
    }

    private static string AlbumKey(string title, int artistId) => $"{title}\u001f{artistId}";

    private static int LastInsertId(SqliteConnection connection)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT last_insert_rowid()";
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    private string? WriteCover(SqliteConnection connection, int songId, IReadOnlyList<(byte[] Data, string Mime)> pictures)
    {
        if (pictures.Count == 0) return null;
        var picture = pictures[0];
        if (picture.Data.Length == 0) return null;
        string ext = picture.Mime.Contains("png", StringComparison.OrdinalIgnoreCase) ? ".png"
            : picture.Mime.Contains("webp", StringComparison.OrdinalIgnoreCase) ? ".webp"
            : ".jpg";
        string path = Path.Combine(paths.CoversDirectory, $"song-{songId}{ext}");
        try
        {
            File.WriteAllBytes(path, picture.Data);
            return path;
        }
        catch
        {
            return null;
        }
    }

    private static string? SidecarLyrics(string audioPath)
    {
        foreach (string candidate in CatClawMusic.Core.Lyrics.LyricsFileLocator.Candidates(audioPath))
        {
            if (File.Exists(candidate)) return candidate.Replace('/', Path.DirectorySeparatorChar);
        }
        return null;
    }

    private static TrackTags ReadTags(string path)
    {
        try
        {
            using var file = TagLib.File.Create(path);
            string title = file.Tag.Title?.Trim() ?? "";
            string performer = file.Tag.FirstPerformer?.Trim() ?? "";
            string album = file.Tag.Album?.Trim() ?? "";
            // 标签缺失时从「歌手 - 歌名」文件名里拆
            if (title.Length == 0)
            {
                string stem = Path.GetFileNameWithoutExtension(path);
                int dash = stem.IndexOf(" - ", StringComparison.Ordinal);
                if (dash > 0)
                {
                    if (performer.Length == 0) performer = stem[..dash].Trim();
                    title = stem[(dash + 3)..].Trim();
                }
                else
                {
                    title = stem.Trim();
                }
            }
            if (title.Length == 0) title = Path.GetFileNameWithoutExtension(path);

            var pictures = new List<(byte[], string)>();
            if (file.Tag.Pictures is { Length: > 0 })
            {
                foreach (var pic in file.Tag.Pictures)
                {
                    var data = pic.Data?.Data;
                    if (data is { Length: > 0 })
                        pictures.Add((data, pic.MimeType ?? "image/jpeg"));
                }
            }

            return new TrackTags(
                Title: title,
                Artist: performer,
                Album: album,
                DurationSeconds: (int)Math.Round(file.Properties.Duration.TotalSeconds),
                BitrateKbps: file.Properties.AudioBitrate,
                TrackNumber: (int)file.Tag.Track,
                Year: (int)file.Tag.Year,
                Genre: file.Tag.FirstGenre ?? "",
                Pictures: pictures);
        }
        catch
        {
            string stem = Path.GetFileNameWithoutExtension(path);
            string title = stem;
            string artist = "";
            int dash = stem.IndexOf(" - ", StringComparison.Ordinal);
            if (dash > 0)
            {
                artist = stem[..dash].Trim();
                title = stem[(dash + 3)..].Trim();
            }
            return new TrackTags(title, artist, "", 0, 0, 0, 0, "", Array.Empty<(byte[], string)>());
        }
    }

    private sealed record OldSong(int Id, long DateAdded);

    private sealed record TrackTags(
        string Title,
        string Artist,
        string Album,
        int DurationSeconds,
        int BitrateKbps,
        int TrackNumber,
        int Year,
        string Genre,
        IReadOnlyList<(byte[] Data, string Mime)> Pictures);
}
