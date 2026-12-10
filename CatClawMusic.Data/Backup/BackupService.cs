using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Backup;
using CatClawMusic.Data.Db;
using Microsoft.Data.Sqlite;

namespace CatClawMusic.Data.Backup;

/// <summary>
/// 备份/恢复实现。备份 = 一份 <c>backup.json</c>（+ 艺人封面）打成单个
/// <c>backup_yyyyMMdd_HHmmss.zip</c>，落在 <c>%LOCALAPPDATA%\CatClawMusic\Backups</c>。
/// 格式与 Android 端逐条对齐（camelCase、<c>covers/</c> 前缀、五类内容），备份文件可跨端恢复。
/// 恢复歌单/收藏/历史时先按本地 SongId 对，对不上再按「标题 + 歌手」匹配。
/// </summary>
public sealed class BackupService : IBackupService
{
    private const string BackupJsonEntry = "backup.json";
    private const string CoversEntryPrefix = "covers/";
    private const string BackupsDirectoryName = "Backups";
    private const string ArtistCoversDirectoryName = "artists";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        // 中文不转义成 \uXXXX：备份文件要能直接看、跨端比对。
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly CatClawDatabase _db;
    private readonly IAppPaths _paths;

    public BackupService(CatClawDatabase db, IAppPaths paths)
    {
        _db = db;
        _paths = paths;
        BackupDirectory = Path.Combine(paths.DataDirectory, BackupsDirectoryName);
    }

    public string BackupDirectory { get; }

    /// <summary>艺人封面缓存目录：与曲库扫描的封面分开放，恢复时只覆盖这里。</summary>
    private string ArtistCoversDirectory => Path.Combine(_paths.CoversDirectory, ArtistCoversDirectoryName);

    public async Task<BackupFileInfo> CreateAsync(
        BackupItems items, IProgress<BackupProgress>? progress = null, CancellationToken ct = default)
    {
        if (items == BackupItems.None) throw new InvalidOperationException("至少选择一项备份内容");

        await _db.EnsureInitializedAsync(ct).ConfigureAwait(false);
        Report(progress, 0, "准备备份...");

        DateTime now = DateTime.Now;
        string baseName = "backup_" + now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
        var data = new BackupData
        {
            CreatedAt = now.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture),
        };

        using var connection = _db.Open();

        if (items.HasFlag(BackupItems.Playlists))
        {
            data.Playlists = ReadPlaylists(connection);
            data.PlaylistSongs = ReadPlaylistSongs(connection);
        }
        if (items.HasFlag(BackupItems.PlayHistory)) data.PlayHistory = ReadPlayHistory(connection);
        if (items.HasFlag(BackupItems.Favorites)) data.Favorites = ReadFavorites(connection);
        Report(progress, 15, "正在读取基础数据...");

        Directory.CreateDirectory(BackupDirectory);
        string zipPath = Path.Combine(BackupDirectory, baseName + ".zip");

        if (items.HasFlag(BackupItems.Artists))
        {
            data.Artists = ReadArtists(connection);
            Report(progress, 25, "正在读取艺术家元数据...");
        }

        // 封面先落到与 zip 同名的临时目录，打包完即删；中途失败也走 finally 清理。
        string coversTempDirectory = Path.Combine(BackupDirectory, baseName + "_covers");
        try
        {
            if (items.HasFlag(BackupItems.ArtistCovers))
            {
                data.ArtistCovers = StageArtistCovers(connection, coversTempDirectory, progress, startPercent: 30, endPercent: 60);
                Report(progress, 60, "正在整理备份数据...");
            }
            else
            {
                Report(progress, 50, "正在整理备份数据...");
            }

            string json = JsonSerializer.Serialize(data, JsonOptions);
            Report(progress, 75, "正在生成备份文件...");
            await WriteZipAsync(zipPath, json, coversTempDirectory, ct).ConfigureAwait(false);
        }
        finally
        {
            TryDeleteDirectory(coversTempDirectory);
        }

        Report(progress, 100, "备份完成");
        var file = new FileInfo(zipPath);
        return new BackupFileInfo(zipPath, file.Name, file.Exists ? file.Length : 0);
    }

    public Task<IReadOnlyList<BackupFileInfo>> ListAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (!Directory.Exists(BackupDirectory))
        {
            return Task.FromResult<IReadOnlyList<BackupFileInfo>>([]);
        }

        var files = new List<BackupFileInfo>();
        foreach (string path in Directory.GetFiles(BackupDirectory))
        {
            string name = Path.GetFileName(path);
            if (!name.StartsWith("backup_", StringComparison.OrdinalIgnoreCase)) continue;
            if (!name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
                && !name.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            long size = 0;
            try
            {
                size = new FileInfo(path).Length;
            }
            catch
            {
                // 文件刚好被删除/占用：大小降级为 0，仍列出条目。
            }
            files.Add(new BackupFileInfo(path, name, size));
        }

        // 按文件名倒序 = 新备份在前（文件名里的时间戳就是排序键）。
        files.Sort((a, b) => string.CompareOrdinal(b.Name, a.Name));
        return Task.FromResult<IReadOnlyList<BackupFileInfo>>(files);
    }

    public async Task RestoreAsync(
        string path, BackupItems items, IProgress<BackupProgress>? progress = null, CancellationToken ct = default)
    {
        if (items == BackupItems.None) throw new InvalidOperationException("至少选择一项备份内容");
        if (!File.Exists(path)) throw new FileNotFoundException("备份文件不存在", path);

        await _db.EnsureInitializedAsync(ct).ConfigureAwait(false);
        Report(progress, 0, "准备恢复...");

        BackupData data = await ReadBackupDataAsync(path, ct).ConfigureAwait(false);
        Report(progress, 15, "正在读取备份信息...");

        using var connection = _db.Open();
        using var transaction = connection.BeginTransaction();

        List<LocalSong> localSongs = ReadLocalSongs(connection, transaction);
        var songIds = localSongs.Select(song => song.Id).ToHashSet();
        var songByKey = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (LocalSong song in localSongs)
        {
            songByKey.TryAdd(SongKey(song.Title, song.Artist), song.Id);
        }

        // 先按备份里的本地 id 对；对不上再按「标题 + 歌手」找（换设备/重扫后 id 会变）。
        int? MatchSong(int backupSongId, string? title, string? artist)
        {
            if (songIds.Contains(backupSongId)) return backupSongId;
            if (!string.IsNullOrWhiteSpace(title)
                && songByKey.TryGetValue(SongKey(title, artist ?? ""), out int matched))
            {
                return matched;
            }
            return null;
        }

        if (items.HasFlag(BackupItems.Playlists))
        {
            RestorePlaylists(connection, transaction, data, MatchSong);
            Report(progress, 35, "正在恢复歌单...");
        }

        if (items.HasFlag(BackupItems.PlayHistory))
        {
            RestorePlayHistory(connection, transaction, data, MatchSong);
            Report(progress, 50, "正在恢复播放记录...");
        }

        if (items.HasFlag(BackupItems.Favorites))
        {
            RestoreFavorites(connection, transaction, data, MatchSong);
            Report(progress, 60, "正在恢复收藏...");
        }

        if (items.HasFlag(BackupItems.Artists))
        {
            RestoreArtistMetadata(connection, transaction, data.Artists);
            Report(progress, 70, "正在恢复艺术家元数据...");
        }

        if (items.HasFlag(BackupItems.ArtistCovers))
        {
            if (data.ArtistCovers.Count > 0)
            {
                await RestoreArtistCoversAsync(connection, transaction, path, data, progress, 75, 95, ct)
                    .ConfigureAwait(false);
                Report(progress, 95, "正在完成恢复...");
            }
            else if (items.HasFlag(BackupItems.Artists))
            {
                Report(progress, 85, "正在完成恢复...");
            }
        }
        else if (items.HasFlag(BackupItems.Artists))
        {
            Report(progress, 85, "正在完成恢复...");
        }

        transaction.Commit();
        Report(progress, 100, "恢复完成");
    }

    // ---------------------------------------------------------------- 备份读取

    private static List<PlaylistBackupEntry> ReadPlaylists(SqliteConnection connection)
    {
        var result = new List<PlaylistBackupEntry>();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT Id, COALESCE(Name, ''), COALESCE(CreatedAt, 0), COALESCE(UpdatedAt, 0),
                   COALESCE(SongCount, 0), COALESCE(IsSystem, 0), COALESCE(SortOrder, 0)
            FROM Playlists
            ORDER BY COALESCE(SortOrder, 0), Id
            """;
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            result.Add(new PlaylistBackupEntry
            {
                Id = reader.GetInt32(0),
                Name = reader.IsDBNull(1) ? "" : reader.GetString(1),
                CreatedAt = reader.IsDBNull(2) ? 0 : reader.GetInt64(2),
                UpdatedAt = reader.IsDBNull(3) ? 0 : reader.GetInt64(3),
                SongCount = reader.IsDBNull(4) ? 0 : reader.GetInt32(4),
                IsSystem = !reader.IsDBNull(5) && reader.GetInt32(5) != 0,
                SortOrder = reader.IsDBNull(6) ? 0 : reader.GetInt32(6),
            });
        }
        return result;
    }

    private static List<PlaylistSongBackupEntry> ReadPlaylistSongs(SqliteConnection connection)
    {
        var result = new List<PlaylistSongBackupEntry>();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT ps.PlaylistId, ps.SongId, s.Title, COALESCE(a.Name, ''), COALESCE(ps.Position, 0)
            FROM PlaylistSongs ps
            LEFT JOIN Songs s ON s.Id = ps.SongId
            LEFT JOIN Artists a ON a.Id = s.ArtistId
            ORDER BY ps.PlaylistId, COALESCE(ps.Position, 0), ps.Id
            """;
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            result.Add(new PlaylistSongBackupEntry
            {
                PlaylistId = reader.GetInt32(0),
                SongId = reader.GetInt32(1),
                SongTitle = reader.IsDBNull(2) ? null : reader.GetString(2),
                SongArtist = reader.IsDBNull(3) ? null : reader.GetString(3),
                Position = reader.IsDBNull(4) ? 0 : reader.GetInt32(4),
            });
        }
        return result;
    }

    private static List<PlayHistoryBackupEntry> ReadPlayHistory(SqliteConnection connection)
    {
        var result = new List<PlayHistoryBackupEntry>();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT h.SongId, s.Title, COALESCE(a.Name, ''), COALESCE(h.PlayCount, 1), COALESCE(h.PlayedAt, 0)
            FROM PlayHistory h
            LEFT JOIN Songs s ON s.Id = h.SongId
            LEFT JOIN Artists a ON a.Id = s.ArtistId
            ORDER BY COALESCE(h.PlayedAt, 0) DESC, h.Id DESC
            """;
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            result.Add(new PlayHistoryBackupEntry
            {
                SongId = reader.GetInt32(0),
                SongTitle = reader.IsDBNull(1) ? null : reader.GetString(1),
                SongArtist = reader.IsDBNull(2) ? null : reader.GetString(2),
                PlayCount = reader.IsDBNull(3) ? 0 : reader.GetInt32(3),
                PlayedAt = reader.IsDBNull(4) ? 0 : reader.GetInt64(4),
            });
        }
        return result;
    }

    private static List<FavoriteBackupEntry> ReadFavorites(SqliteConnection connection)
    {
        var result = new List<FavoriteBackupEntry>();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT f.SongId, s.Title, COALESCE(a.Name, ''), COALESCE(f.AddedAt, 0)
            FROM Favorites f
            LEFT JOIN Songs s ON s.Id = f.SongId
            LEFT JOIN Artists a ON a.Id = s.ArtistId
            ORDER BY COALESCE(f.AddedAt, 0) DESC, f.SongId
            """;
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            result.Add(new FavoriteBackupEntry
            {
                SongId = reader.GetInt32(0),
                SongTitle = reader.IsDBNull(1) ? null : reader.GetString(1),
                SongArtist = reader.IsDBNull(2) ? null : reader.GetString(2),
                AddedAt = reader.IsDBNull(3) ? 0 : reader.GetInt64(3),
            });
        }
        return result;
    }

    private static List<ArtistBackupEntry> ReadArtists(SqliteConnection connection)
    {
        var result = new List<ArtistBackupEntry>();
        using var cmd = connection.CreateCommand();
        // 没有资料的艺人没必要进备份（Android 端同样只带资料行）。
        cmd.CommandText = """
            SELECT Name, Gender, Birthday, Region, Description
            FROM Artists
            WHERE TRIM(COALESCE(Gender, '')) <> ''
               OR TRIM(COALESCE(Birthday, '')) <> ''
               OR TRIM(COALESCE(Region, '')) <> ''
               OR TRIM(COALESCE(Description, '')) <> ''
            ORDER BY Id
            """;
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            result.Add(new ArtistBackupEntry
            {
                Name = reader.IsDBNull(0) ? "" : reader.GetString(0),
                Gender = reader.IsDBNull(1) ? null : reader.GetString(1),
                Birthday = reader.IsDBNull(2) ? null : reader.GetString(2),
                Region = reader.IsDBNull(3) ? null : reader.GetString(3),
                Description = reader.IsDBNull(4) ? null : reader.GetString(4),
            });
        }
        return result;
    }

    private List<ArtistCoverBackupEntry> StageArtistCovers(
        SqliteConnection connection, string tempDirectory, IProgress<BackupProgress>? progress,
        int startPercent, int endPercent)
    {
        var entries = new List<ArtistCoverBackupEntry>();
        var artists = new List<(string Name, string? Cover)>();
        using (var cmd = connection.CreateCommand())
        {
            cmd.CommandText = "SELECT COALESCE(Name, ''), Cover FROM Artists ORDER BY Id";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                artists.Add((reader.IsDBNull(0) ? "" : reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1)));
            }
        }

        var resolved = new List<(string Name, string Path)>();
        foreach ((string name, string? cover) in artists)
        {
            string? path = ResolveArtistCoverPath(name, cover);
            if (path is not null) resolved.Add((name, path));
        }
        if (resolved.Count == 0) return entries;

        Directory.CreateDirectory(tempDirectory);
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int index = 0;
        foreach ((string name, string path) in resolved)
        {
            index++;
            try
            {
                string safe = SanitizeFileName(name);
                string fileName = safe + ".jpg";
                int suffix = 1;
                while (!taken.Add(fileName))
                {
                    fileName = $"{safe}_{suffix}.jpg";
                    suffix++;
                }
                File.Copy(path, Path.Combine(tempDirectory, fileName), overwrite: true);
                entries.Add(new ArtistCoverBackupEntry { ArtistName = name, FileName = fileName });
            }
            catch
            {
                // 单张封面失败不影响整份备份：跳过它继续。
            }
            Report(progress, startPercent + (endPercent - startPercent) * index / resolved.Count,
                $"正在复制艺术家照片 ({index}/{resolved.Count})...");
        }
        return entries;
    }

    private string? ResolveArtistCoverPath(string artistName, string? cover)
    {
        if (!string.IsNullOrWhiteSpace(cover))
        {
            if (File.Exists(cover)) return cover;
            if (!Path.IsPathRooted(cover))
            {
                string combined = Path.Combine(ArtistCoversDirectory, cover);
                if (File.Exists(combined)) return combined;
            }
        }

        string safe = SanitizeFileName(artistName);
        foreach (string candidate in new[] { safe + ".jpg", safe + "_qq.jpg", safe + "_netease.jpg" })
        {
            string path = Path.Combine(ArtistCoversDirectory, candidate);
            if (File.Exists(path)) return path;
        }

        if (Directory.Exists(ArtistCoversDirectory))
        {
            foreach (string file in Directory.GetFiles(ArtistCoversDirectory))
            {
                string stem = Path.GetFileNameWithoutExtension(file);
                if (stem.Equals(safe, StringComparison.OrdinalIgnoreCase)
                    || stem.StartsWith(safe + "_", StringComparison.OrdinalIgnoreCase))
                {
                    return file;
                }
            }
        }
        return null;
    }

    private static async Task WriteZipAsync(
        string zipPath, string json, string coversDirectory, CancellationToken ct)
    {
        using var stream = File.Create(zipPath);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Create);
        ZipArchiveEntry jsonEntry = archive.CreateEntry(BackupJsonEntry, CompressionLevel.Optimal);
        await using (Stream entryStream = jsonEntry.Open())
        await using (var writer = new StreamWriter(entryStream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)))
        {
            await writer.WriteAsync(json.AsMemory(), ct).ConfigureAwait(false);
        }

        if (!Directory.Exists(coversDirectory)) return;
        foreach (string file in Directory.GetFiles(coversDirectory))
        {
            archive.CreateEntryFromFile(file, CoversEntryPrefix + Path.GetFileName(file), CompressionLevel.Optimal);
        }
    }

    private static async Task<BackupData> ReadBackupDataAsync(string path, CancellationToken ct)
    {
        string json;
        if (string.Equals(Path.GetExtension(path), ".zip", StringComparison.OrdinalIgnoreCase))
        {
            using var stream = File.OpenRead(path);
            using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
            ZipArchiveEntry entry = archive.GetEntry(BackupJsonEntry)
                ?? throw new InvalidOperationException("备份 zip 中未找到 backup.json");
            using Stream entryStream = entry.Open();
            using var reader = new StreamReader(entryStream, Encoding.UTF8);
            json = await reader.ReadToEndAsync(ct).ConfigureAwait(false);
        }
        else
        {
            json = await File.ReadAllTextAsync(path, ct).ConfigureAwait(false);
        }

        BackupData? data = JsonSerializer.Deserialize<BackupData>(json, JsonOptions)
            ?? throw new InvalidOperationException("备份文件格式无效");

        // 对端（尤其是手写/旧版 JSON）可能把数组写成 null：读侧一律当空表，别让恢复路径空引用。
        data.Playlists ??= [];
        data.PlaylistSongs ??= [];
        data.PlayHistory ??= [];
        data.Favorites ??= [];
        data.Artists ??= [];
        data.ArtistCovers ??= [];
        data.LlmConfigs ??= [];
        data.ChatMessages ??= [];
        return data;
    }

    // ---------------------------------------------------------------- 恢复写入

    private static void RestorePlaylists(
        SqliteConnection connection, SqliteTransaction transaction, BackupData data,
        Func<int, string?, string?, int?> matchSong)
    {
        var existingNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var cmd = connection.CreateCommand())
        {
            cmd.Transaction = transaction;
            cmd.CommandText = "SELECT COALESCE(Name, '') FROM Playlists";
            using var reader = cmd.ExecuteReader();
            while (reader.Read()) existingNames.Add(reader.GetString(0));
        }

        var oldToNew = new Dictionary<int, int>();
        foreach (PlaylistBackupEntry playlist in data.Playlists)
        {
            string name = (playlist.Name ?? "").Trim();
            if (name.Length == 0 || !existingNames.Add(name)) continue;
            oldToNew[playlist.Id] = InsertPlaylist(connection, transaction, name);
        }
        if (oldToNew.Count == 0) return;

        var songsByPlaylist = new Dictionary<int, List<int>>();
        foreach (PlaylistSongBackupEntry entry in data.PlaylistSongs)
        {
            if (!oldToNew.TryGetValue(entry.PlaylistId, out int playlistId)) continue;
            int? songId = matchSong(entry.SongId, entry.SongTitle, entry.SongArtist);
            if (songId is null) continue;
            if (!songsByPlaylist.TryGetValue(playlistId, out List<int>? songIds))
            {
                songsByPlaylist[playlistId] = songIds = [];
            }
            songIds.Add(songId.Value);
        }

        foreach ((int playlistId, List<int> songIds) in songsByPlaylist)
        {
            AddPlaylistSongs(connection, transaction, playlistId, songIds);
        }
    }

    private static void RestorePlayHistory(
        SqliteConnection connection, SqliteTransaction transaction, BackupData data,
        Func<int, string?, string?, int?> matchSong)
    {
        // 同一首歌的多条备份记录合并成一次写入，避免恢复出几十条同曲历史。
        var merged = new Dictionary<int, int>();
        foreach (PlayHistoryBackupEntry entry in data.PlayHistory)
        {
            if (entry.PlayCount <= 0) continue;
            int? songId = matchSong(entry.SongId, entry.SongTitle, entry.SongArtist);
            if (songId is null) continue;
            merged[songId.Value] = merged.GetValueOrDefault(songId.Value) + entry.PlayCount;
        }
        if (merged.Count == 0) return;

        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        foreach ((int songId, int playCount) in merged)
        {
            using var cmd = connection.CreateCommand();
            cmd.Transaction = transaction;
            cmd.CommandText = "INSERT INTO PlayHistory (SongId, PlayedAt, PlayCount) VALUES ($song, $at, $count)";
            cmd.Parameters.AddWithValue("$song", songId);
            cmd.Parameters.AddWithValue("$at", now);
            cmd.Parameters.AddWithValue("$count", playCount);
            cmd.ExecuteNonQuery();
        }

        RebuildStatsFromHistory(connection, transaction);
    }

    /// <summary>
    /// 恢复只补 <c>PlayHistory</c> 行，三张统计汇总表不会自己动；按历史全量重算，
    /// 否则会出现「恢复成功但统计页没变化」。时长不在历史里，重算后计 0 分（与旧数据回填口径一致）。
    /// </summary>
    private static void RebuildStatsFromHistory(SqliteConnection connection, SqliteTransaction transaction)
    {
        using (var clear = connection.CreateCommand())
        {
            clear.Transaction = transaction;
            clear.CommandText = """
                DELETE FROM DailyPlayStat;
                DELETE FROM HourlyPlayStat;
                DELETE FROM DailySongStat;
                """;
            clear.ExecuteNonQuery();
        }

        // 老记录可能写的是毫秒，也可能是秒；按数量级归一化后再按本地时区分桶。
        const string normalized = """
            SELECT CASE WHEN PlayedAt > 100000000000 THEN PlayedAt / 1000 ELSE PlayedAt END AS ts,
                   COALESCE(PlayCount, 1) AS plays,
                   COALESCE(SongId, 0) AS songId
            FROM PlayHistory
            """;

        using (var daily = connection.CreateCommand())
        {
            daily.Transaction = transaction;
            daily.CommandText = $"""
                INSERT INTO DailyPlayStat(Date, PlayCount, TotalDurationMs, NightPlayCount)
                SELECT date(ts, 'unixepoch', 'localtime'),
                       COALESCE(SUM(plays), 0),
                       0,
                       COALESCE(SUM(CASE WHEN CAST(strftime('%H', ts, 'unixepoch', 'localtime') AS INTEGER) >= 21
                                           OR CAST(strftime('%H', ts, 'unixepoch', 'localtime') AS INTEGER) < 5
                                          THEN plays ELSE 0 END), 0)
                FROM ({normalized})
                GROUP BY date(ts, 'unixepoch', 'localtime')
                """;
            daily.ExecuteNonQuery();
        }

        using (var hourly = connection.CreateCommand())
        {
            hourly.Transaction = transaction;
            hourly.CommandText = $"""
                INSERT INTO HourlyPlayStat(DateHour, Date, Hour, PlayCount, TotalDurationMs)
                SELECT strftime('%Y-%m-%d %H', ts, 'unixepoch', 'localtime'),
                       date(ts, 'unixepoch', 'localtime'),
                       CAST(strftime('%H', ts, 'unixepoch', 'localtime') AS INTEGER),
                       COALESCE(SUM(plays), 0),
                       0
                FROM ({normalized})
                GROUP BY strftime('%Y-%m-%d %H', ts, 'unixepoch', 'localtime')
                """;
            hourly.ExecuteNonQuery();
        }

        using (var song = connection.CreateCommand())
        {
            song.Transaction = transaction;
            song.CommandText = $"""
                INSERT INTO DailySongStat(DateSong, Date, SongId, PlayCount, TotalDurationMs)
                SELECT date(ts, 'unixepoch', 'localtime') || '|' || songId,
                       date(ts, 'unixepoch', 'localtime'),
                       songId,
                       COALESCE(SUM(plays), 0),
                       0
                FROM ({normalized})
                WHERE songId > 0
                GROUP BY date(ts, 'unixepoch', 'localtime'), songId
                """;
            song.ExecuteNonQuery();
        }
    }

    private static void RestoreFavorites(
        SqliteConnection connection, SqliteTransaction transaction, BackupData data,
        Func<int, string?, string?, int?> matchSong)
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        foreach (FavoriteBackupEntry entry in data.Favorites)
        {
            int? songId = matchSong(entry.SongId, entry.SongTitle, entry.SongArtist);
            if (songId is null) continue;
            using var cmd = connection.CreateCommand();
            cmd.Transaction = transaction;
            cmd.CommandText = "INSERT OR IGNORE INTO Favorites (SongId, AddedAt) VALUES ($song, $at)";
            cmd.Parameters.AddWithValue("$song", songId.Value);
            cmd.Parameters.AddWithValue("$at", now);
            cmd.ExecuteNonQuery();
        }
    }

    private static void RestoreArtistMetadata(
        SqliteConnection connection, SqliteTransaction transaction, List<ArtistBackupEntry> artists)
    {
        foreach (ArtistBackupEntry entry in artists)
        {
            string name = (entry.Name ?? "").Trim();
            if (name.Length == 0) continue;
            // 只补空字段，不覆盖用户自己改过的资料（与 Android / 旧版 Windows 同规则）。
            using var cmd = connection.CreateCommand();
            cmd.Transaction = transaction;
            cmd.CommandText = """
                UPDATE Artists SET
                    Gender = CASE WHEN TRIM(COALESCE(Gender, '')) = '' AND TRIM(COALESCE($gender, '')) <> ''
                                  THEN $gender ELSE Gender END,
                    Birthday = CASE WHEN TRIM(COALESCE(Birthday, '')) = '' AND TRIM(COALESCE($birthday, '')) <> ''
                                    THEN $birthday ELSE Birthday END,
                    Region = CASE WHEN TRIM(COALESCE(Region, '')) = '' AND TRIM(COALESCE($region, '')) <> ''
                                  THEN $region ELSE Region END,
                    Description = CASE WHEN TRIM(COALESCE(Description, '')) = '' AND TRIM(COALESCE($description, '')) <> ''
                                       THEN $description ELSE Description END
                WHERE Name = $name
                """;
            cmd.Parameters.AddWithValue("$gender", (object?)entry.Gender ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$birthday", (object?)entry.Birthday ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$region", (object?)entry.Region ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$description", (object?)entry.Description ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$name", name);
            cmd.ExecuteNonQuery();
        }
    }

    private async Task RestoreArtistCoversAsync(
        SqliteConnection connection, SqliteTransaction transaction, string backupPath, BackupData data,
        IProgress<BackupProgress>? progress, int startPercent, int endPercent, CancellationToken ct)
    {
        // 旧版裸 JSON 备份没有 covers/ 条目，只有 zip 才能恢复封面。
        if (!string.Equals(Path.GetExtension(backupPath), ".zip", StringComparison.OrdinalIgnoreCase)) return;

        var artistIdByName = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        using (var cmd = connection.CreateCommand())
        {
            cmd.Transaction = transaction;
            cmd.CommandText = "SELECT Id, COALESCE(Name, '') FROM Artists";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                string name = reader.IsDBNull(1) ? "" : reader.GetString(1);
                artistIdByName.TryAdd(name, reader.GetInt32(0));
            }
        }

        Directory.CreateDirectory(ArtistCoversDirectory);
        using var stream = File.OpenRead(backupPath);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
        int total = data.ArtistCovers.Count;
        int index = 0;
        foreach (ArtistCoverBackupEntry entry in data.ArtistCovers)
        {
            index++;
            string artistName = entry.ArtistName ?? "";
            if (artistIdByName.TryGetValue(artistName, out int artistId))
            {
                ZipArchiveEntry? zipEntry = archive.GetEntry(CoversEntryPrefix + (entry.FileName ?? ""));
                if (zipEntry is not null)
                {
                    try
                    {
                        string safe = SanitizeFileName(artistName);
                        string destPath = Path.Combine(ArtistCoversDirectory, safe + ".jpg");
                        await using (Stream source = zipEntry.Open())
                        await using (FileStream dest = File.Create(destPath))
                        {
                            await source.CopyToAsync(dest, ct).ConfigureAwait(false);
                        }

                        using var update = connection.CreateCommand();
                        update.Transaction = transaction;
                        update.CommandText = "UPDATE Artists SET Cover = $cover WHERE Id = $id";
                        update.Parameters.AddWithValue("$cover", destPath);
                        update.Parameters.AddWithValue("$id", artistId);
                        update.ExecuteNonQuery();
                    }
                    catch
                    {
                        // 单张解压失败继续走：封面是附属数据，不该让整次恢复失败。
                    }
                }
            }
            Report(progress, startPercent + (endPercent - startPercent) * index / Math.Max(total, 1),
                $"正在解压艺术家照片 ({index}/{total})...");
        }
    }

    // ---------------------------------------------------------------- 小工具

    private static List<LocalSong> ReadLocalSongs(SqliteConnection connection, SqliteTransaction transaction)
    {
        var result = new List<LocalSong>();
        using var cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = """
            SELECT s.Id, COALESCE(s.Title, ''), COALESCE(a.Name, '')
            FROM Songs s
            LEFT JOIN Artists a ON a.Id = s.ArtistId
            ORDER BY s.Id
            """;
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            result.Add(new LocalSong(
                reader.GetInt32(0),
                reader.IsDBNull(1) ? "" : reader.GetString(1),
                reader.IsDBNull(2) ? "" : reader.GetString(2)));
        }
        return result;
    }

    private static int InsertPlaylist(SqliteConnection connection, SqliteTransaction transaction, string name)
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        using var cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = """
            INSERT INTO Playlists (Name, CreatedAt, UpdatedAt, SongCount, IsSystem, SortOrder)
            VALUES ($name, $now, $now, 0, 0,
                    (SELECT COALESCE(MAX(SortOrder), 0) + 1 FROM Playlists))
            """;
        cmd.Parameters.AddWithValue("$name", name);
        cmd.Parameters.AddWithValue("$now", now);
        cmd.ExecuteNonQuery();

        using var idCmd = connection.CreateCommand();
        idCmd.Transaction = transaction;
        idCmd.CommandText = "SELECT last_insert_rowid()";
        return Convert.ToInt32(idCmd.ExecuteScalar());
    }

    private static void AddPlaylistSongs(
        SqliteConnection connection, SqliteTransaction transaction, int playlistId, List<int> songIds)
    {
        foreach (int songId in songIds)
        {
            using var cmd = connection.CreateCommand();
            cmd.Transaction = transaction;
            // 重复由 ux_playlist_songs_playlist_song 挡掉；位置接在现有末尾，不打乱用户排好的顺序。
            cmd.CommandText = """
                INSERT OR IGNORE INTO PlaylistSongs (PlaylistId, SongId, Position)
                VALUES ($pid, $sid,
                        (SELECT COALESCE(MAX(Position), -1) + 1 FROM PlaylistSongs WHERE PlaylistId = $pid))
                """;
            cmd.Parameters.AddWithValue("$pid", playlistId);
            cmd.Parameters.AddWithValue("$sid", songId);
            cmd.ExecuteNonQuery();
        }

        using var touch = connection.CreateCommand();
        touch.Transaction = transaction;
        touch.CommandText = """
            UPDATE Playlists
            SET SongCount = (SELECT COUNT(*) FROM PlaylistSongs WHERE PlaylistId = $pid),
                UpdatedAt = $now
            WHERE Id = $pid
            """;
        touch.Parameters.AddWithValue("$pid", playlistId);
        touch.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        touch.ExecuteNonQuery();
    }

    private static string SongKey(string title, string artist) => $"{title.Trim()}|{artist.Trim()}";

    private static string SanitizeFileName(string name)
    {
        var builder = new StringBuilder(name.Length);
        foreach (char c in name)
        {
            builder.Append(char.IsLetterOrDigit(c) || c is '.' or '_' or '-' or ' ' ? c : '_');
        }
        string cleaned = builder.ToString().Trim();
        return cleaned.Length == 0 ? "unknown" : cleaned;
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        }
        catch
        {
            // 临时目录清不掉不影响已生成的备份文件。
        }
    }

    private static void Report(IProgress<BackupProgress>? progress, int percent, string message)
        => progress?.Report(new BackupProgress(percent, message));

    private sealed record LocalSong(int Id, string Title, string Artist);
}
