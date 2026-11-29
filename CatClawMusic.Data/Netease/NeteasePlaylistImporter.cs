using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Models;
using CatClawMusic.Core.Netease;
using CatClawMusic.Data.Db;
using Microsoft.Data.Sqlite;

namespace CatClawMusic.Data.Netease;

/// <summary>导入失败的具名原因；消息直接进 UI 提示。</summary>
public enum NeteasePlaylistImportStatus
{
    Success,

    /// <summary>输入里没有歌单链接/ID。</summary>
    InvalidLink,

    /// <summary>取不到歌单：链接失效、需要登录、网络失败。</summary>
    FetchFailed,

    /// <summary>歌单存在但一首歌都没有。</summary>
    EmptyPlaylist,

    /// <summary>本地写库失败（已回滚），或读取本地状态失败。</summary>
    Failed,
}

/// <summary>
/// 导入结果。<see cref="Imported"/> 是**实际进歌单的去重曲目数**；
/// <see cref="LocalMatched"/> + <see cref="Online"/> 是逐条处理次数（同一首在歌单里重复时会计多次，
/// 与 Android 口径一致）；<see cref="Skipped"/> 是歌单自称有、接口没给到（超长歌单）或字段残缺被跳过的曲目数。
/// </summary>
public sealed record NeteasePlaylistImportResult(
    NeteasePlaylistImportStatus Status,
    int PlaylistId = 0,
    string PlaylistName = "",
    int Imported = 0,
    int LocalMatched = 0,
    int Online = 0,
    int OnlineAdded = 0,
    int Skipped = 0,
    string? Error = null)
{
    public bool IsSuccess => Status == NeteasePlaylistImportStatus.Success;
}

/// <summary>
/// 把网易云歌单导入本地歌单，逐条对齐 Android <c>data/netease/NeteasePlaylistImporter.kt</c>。
///
/// 落库策略（决定这个功能的边界）：
/// <list type="number">
/// <item><b>本地已有的曲目优先</b>：标题+艺术家归一化后能对上的，直接引用本地 SongId ——
///   导入的歌单播的是用户自己那份文件，音质/离线都不受影响；</item>
/// <item><b>本地没有的记成在线曲</b>：<c>Source=WebDAV(1)</c>、<c>Protocol=WebDAV(0)</c>、
///   <c>RemoteId="netease:&lt;songId&gt;"</c>，<c>FilePath</c> 存
///   <c>https://music.163.com/song/media/outer/url?id=…</c> 跳转入口（**不是**最终 CDN 地址，
///   后者几小时就过期），封面写 <c>RemoteCoverPath</c>；同一 remoteId 已存在则复用，多个歌单只入库一次；</item>
/// <item>字段残缺/超长歌单没给到的曲目计入 <c>Skipped</c>，不硬塞。</item>
/// </list>
///
/// 写入整段包在一个 SQLite 事务里：歌单 + 关联 + 在线曲一次提交，中途失败/取消全部回滚，
/// 不会留下「歌单建了但只有一半歌」的半成品。
/// </summary>
public sealed class NeteasePlaylistImporter : INeteasePlaylistImporter
{
    /// <summary>在线曲 RemoteId 前缀（与 Android <c>NeteasePlaylistClient.REMOTE_PREFIX</c> 一致）。</summary>
    public const string RemotePrefix = "netease:";

    /// <summary>进度回调步长（每 20 首 + 最后一首，Android 同）。</summary>
    public const int ProgressStep = 20;

    private const string PlaylistNameFallback = "网易云歌单";

    private readonly CatClawDatabase _db;
    private readonly IPlaylistRepository _playlists;
    private readonly Func<string, CancellationToken, Task<NeteasePlaylistSnapshot?>> _fetchPlaylist;

    /// <summary>
    /// 可测构造：注入「按歌单 ID 取快照」委托。生产可直接用
    /// <c>(id, ct) =&gt; neteaseService.GetPlaylistSnapshotAsync(id, ct)</c>（或下面接 <see cref="INeteaseService"/> 的重载）。
    /// </summary>
    public NeteasePlaylistImporter(
        CatClawDatabase db,
        IPlaylistRepository playlists,
        Func<string, CancellationToken, Task<NeteasePlaylistSnapshot?>> fetchPlaylist)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _playlists = playlists ?? throw new ArgumentNullException(nameof(playlists));
        _fetchPlaylist = fetchPlaylist ?? throw new ArgumentNullException(nameof(fetchPlaylist));
    }

    /// <summary>生产构造：直接接 <see cref="INeteaseService"/>。</summary>
    public NeteasePlaylistImporter(
        CatClawDatabase db,
        IPlaylistRepository playlists,
        INeteaseService netease)
        : this(
            db,
            playlists,
            (playlistId, ct) => (netease ?? throw new ArgumentNullException(nameof(netease)))
                .GetPlaylistSnapshotAsync(playlistId, ct))
    {
    }

    /// <summary>在线曲的入口 URL（不是最终 CDN 地址；最终地址由播放链路的解析器现取）。</summary>
    public static string PlayUrlFallback(string trackId) =>
        "https://music.163.com/song/media/outer/url?id=" + (trackId ?? "").Trim() + ".mp3";

    /// <param name="rawInput">用户粘贴的内容：纯 ID、网页链接、分享短链、分享文案都认。</param>
    /// <param name="onProgress">进度回调：每 20 首与最后一首各一次（done, total）。</param>
    public async Task<NeteasePlaylistImportResult> ImportAsync(
        string rawInput,
        Action<int, int>? onProgress = null,
        CancellationToken ct = default)
    {
        string? playlistId = NeteasePlaylistLink.Parse(rawInput);
        if (string.IsNullOrWhiteSpace(playlistId))
            return new NeteasePlaylistImportResult(
                NeteasePlaylistImportStatus.InvalidLink,
                Error: "链接里没有歌单 ID（请粘贴歌单链接、分享文案或纯数字 ID）");

        NeteasePlaylistSnapshot? snapshot;
        try
        {
            snapshot = await _fetchPlaylist(playlistId, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception error)
        {
            return new NeteasePlaylistImportResult(
                NeteasePlaylistImportStatus.FetchFailed,
                Error: "取歌单失败：" + error.Message);
        }

        if (snapshot is null)
            return new NeteasePlaylistImportResult(
                NeteasePlaylistImportStatus.FetchFailed,
                Error: "取不到歌单（链接可能失效，或该歌单需要登录）");
        if (snapshot.Tracks.Count == 0)
            return new NeteasePlaylistImportResult(
                NeteasePlaylistImportStatus.EmptyPlaylist,
                Error: "这个歌单是空的");

        await _db.EnsureInitializedAsync(ct).ConfigureAwait(false);

        IReadOnlyList<Playlist> existingPlaylists;
        try
        {
            existingPlaylists = await _playlists.GetPlaylistsAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception error)
        {
            return new NeteasePlaylistImportResult(
                NeteasePlaylistImportStatus.Failed,
                Error: "读取本地歌单失败：" + error.Message);
        }

        string baseName = string.IsNullOrWhiteSpace(snapshot.Name) ? PlaylistNameFallback : snapshot.Name.Trim();
        string playlistName = UniqueName(existingPlaylists.Select(playlist => playlist.Name), baseName);

        WriteOutcome outcome;
        try
        {
            outcome = await WriteAsync(snapshot, playlistName, onProgress, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception error)
        {
            return new NeteasePlaylistImportResult(
                NeteasePlaylistImportStatus.Failed,
                Error: "导入失败（已回滚，本地库未被改动）：" + error.Message);
        }

        // 事务已提交：读取回最终名称只是锦上添花，失败不能把成功改成"已回滚"。
        string finalName = playlistName;
        try
        {
            Playlist? created = await _playlists.GetPlaylistAsync(outcome.PlaylistId, ct).ConfigureAwait(false);
            if (created is not null) finalName = created.Name;
        }
        catch (Exception)
        {
            // 回读失败沿用导入时选的名称
        }

        return new NeteasePlaylistImportResult(
            NeteasePlaylistImportStatus.Success,
            PlaylistId: outcome.PlaylistId,
            PlaylistName: finalName,
            Imported: outcome.Imported,
            LocalMatched: outcome.LocalMatched,
            Online: outcome.Online,
            OnlineAdded: outcome.OnlineAdded,
            Skipped: outcome.Skipped);
    }

    /// <summary>事务写入：在线曲/艺人/专辑 → 歌单 → 关联，一次提交。</summary>
    private async Task<WriteOutcome> WriteAsync(
        NeteasePlaylistSnapshot snapshot,
        string playlistName,
        Action<int, int>? onProgress,
        CancellationToken ct)
    {
        // 匹配只读一次库：整库投影成候选，比逐首歌查一次 SQL 快两个数量级。
        IReadOnlyList<MatchCandidate> candidates = await ReadLocalCandidatesAsync(ct).ConfigureAwait(false);
        var matcher = new SongMatcher(candidates);

        using SqliteConnection connection = _db.Open();
        using SqliteTransaction transaction = connection.BeginTransaction();

        Dictionary<string, int> knownRemote = await ReadKnownRemoteAsync(connection, transaction, ct)
            .ConfigureAwait(false);
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        int total = snapshot.Tracks.Count;
        var songIds = new List<int>(total);
        var artistIds = new Dictionary<string, int>(StringComparer.Ordinal);
        var albumIds = new Dictionary<string, int>(StringComparer.Ordinal);
        int localMatched = 0, online = 0, onlineAdded = 0, malformed = 0;
        string playlistCover = snapshot.CoverUrl ?? "";

        for (int index = 0; index < total; index++)
        {
            ct.ThrowIfCancellationRequested();
            OnlineTrack track = snapshot.Tracks[index];
            if (string.IsNullOrWhiteSpace(track.Id) || string.IsNullOrWhiteSpace(track.Title))
            {
                // 字段残缺不硬塞；Android 依赖客户端已过滤，这里防御一下（也计入 skipped）。
                malformed++;
                continue;
            }

            MatchCandidate? local = matcher.Match(track.Title, track.Artist, track.DurationSeconds);
            if (local is not null)
            {
                localMatched++;
                songIds.Add(local.Id);
            }
            else
            {
                string remoteKey = RemotePrefix + track.Id.Trim();
                if (knownRemote.TryGetValue(remoteKey, out int previous))
                {
                    online++;
                    songIds.Add(previous);
                }
                else
                {
                    int artistId = await EnsureArtistAsync(connection, transaction, track.Artist, artistIds, ct)
                        .ConfigureAwait(false);
                    string cover = string.IsNullOrWhiteSpace(track.CoverUrl) ? playlistCover : track.CoverUrl!;
                    int albumId = await EnsureAlbumAsync(
                        connection, transaction, track.Album, track.Artist, cover, artistId, albumIds, ct)
                        .ConfigureAwait(false);
                    int songId = await InsertOnlineSongAsync(
                        connection, transaction, track, artistId, albumId, cover, remoteKey, now, ct)
                        .ConfigureAwait(false);
                    // 同一首歌在歌单里出现两次也只入库一次（Android 靠 upsertSong 兜，这里显式记下）。
                    knownRemote[remoteKey] = songId;
                    online++;
                    onlineAdded++;
                    songIds.Add(songId);
                }
            }

            if ((index + 1) % ProgressStep == 0 || index == total - 1)
                onProgress?.Invoke(index + 1, total);
        }

        List<int> distinctSongIds = songIds.Distinct().ToList();
        long playlistId = await InsertPlaylistAsync(
            connection, transaction, playlistName, distinctSongIds.Count, now, ct).ConfigureAwait(false);
        await InsertPlaylistSongsAsync(connection, transaction, playlistId, distinctSongIds, ct).ConfigureAwait(false);
        transaction.Commit();

        int skipped = Math.Max(0, snapshot.TrackCount - total) + malformed;
        return new WriteOutcome(
            (int)playlistId,
            distinctSongIds.Count,
            localMatched,
            online,
            onlineAdded,
            skipped);
    }

    private readonly record struct WriteOutcome(
        int PlaylistId,
        int Imported,
        int LocalMatched,
        int Online,
        int OnlineAdded,
        int Skipped);

    /// <summary>本地曲库投影（只取本地文件；在线曲不参与"本地命中"判定，否则会自己匹配自己）。</summary>
    private async Task<IReadOnlyList<MatchCandidate>> ReadLocalCandidatesAsync(CancellationToken ct)
    {
        using SqliteConnection connection = _db.Open();
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT s.Id, COALESCE(s.Title, ''), COALESCE(a.Name, ''), COALESCE(s.Duration, 0)
            FROM Songs s
            LEFT JOIN Artists a ON a.Id = s.ArtistId
            WHERE COALESCE(s.Source, 0) = 0
            """;
        var candidates = new List<MatchCandidate>();
        using SqliteDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            candidates.Add(new MatchCandidate(
                reader.GetInt32(0),
                reader.IsDBNull(1) ? "" : reader.GetString(1),
                reader.IsDBNull(2) ? "" : reader.GetString(2),
                reader.IsDBNull(3) ? 0 : reader.GetInt32(3)));
        }
        return candidates;
    }

    private static async Task<Dictionary<string, int>> ReadKnownRemoteAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        CancellationToken ct)
    {
        var known = new Dictionary<string, int>(StringComparer.Ordinal);
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = "SELECT Id, RemoteId FROM Songs WHERE RemoteId LIKE 'netease:%'";
        using SqliteDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            if (reader.IsDBNull(1)) continue;
            known[reader.GetString(1)] = reader.GetInt32(0);
        }
        return known;
    }

    private static async Task<int> EnsureArtistAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string artist,
        Dictionary<string, int> cache,
        CancellationToken ct)
    {
        string name = (artist ?? "").Trim();
        if (name.Length == 0) return 0;
        if (cache.TryGetValue(name, out int cached)) return cached;

        int artistId;
        using (SqliteCommand find = connection.CreateCommand())
        {
            find.Transaction = transaction;
            find.CommandText = "SELECT Id FROM Artists WHERE Name = $name LIMIT 1";
            find.Parameters.AddWithValue("$name", name);
            object? found = await find.ExecuteScalarAsync(ct).ConfigureAwait(false);
            artistId = found is null or DBNull ? 0 : Convert.ToInt32(found);
        }
        if (artistId == 0)
        {
            using SqliteCommand insert = connection.CreateCommand();
            insert.Transaction = transaction;
            insert.CommandText = "INSERT INTO Artists (Name) VALUES ($name)";
            insert.Parameters.AddWithValue("$name", name);
            await insert.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            artistId = await LastInsertIdAsync(connection, transaction, ct).ConfigureAwait(false);
        }
        cache[name] = artistId;
        return artistId;
    }

    private static async Task<int> EnsureAlbumAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string album,
        string artist,
        string cover,
        int artistId,
        Dictionary<string, int> cache,
        CancellationToken ct)
    {
        string title = (album ?? "").Trim();
        if (title.Length == 0) return 0;
        // 专辑同名不同艺术家是两件事，缓存键必须带 artistId，否则会串专辑。
        string key = title + "|" + artistId;
        if (cache.TryGetValue(key, out int cached)) return cached;

        int albumId;
        using (SqliteCommand find = connection.CreateCommand())
        {
            find.Transaction = transaction;
            find.CommandText = """
                SELECT Id FROM Albums
                WHERE COALESCE(NULLIF(Title, ''), Name) = $title AND COALESCE(ArtistId, 0) = $artistId
                LIMIT 1
                """;
            find.Parameters.AddWithValue("$title", title);
            find.Parameters.AddWithValue("$artistId", artistId);
            object? found = await find.ExecuteScalarAsync(ct).ConfigureAwait(false);
            albumId = found is null or DBNull ? 0 : Convert.ToInt32(found);
        }
        if (albumId == 0)
        {
            using SqliteCommand insert = connection.CreateCommand();
            insert.Transaction = transaction;
            insert.CommandText = """
                INSERT INTO Albums (Title, Name, Artist, ArtistId, CoverArtPath)
                VALUES ($title, $title, $artist, $artistId, $cover)
                """;
            insert.Parameters.AddWithValue("$title", title);
            insert.Parameters.AddWithValue("$artist", (artist ?? "").Trim());
            insert.Parameters.AddWithValue("$artistId", artistId);
            insert.Parameters.AddWithValue("$cover", (object?)(string.IsNullOrWhiteSpace(cover) ? null : cover) ?? DBNull.Value);
            await insert.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            albumId = await LastInsertIdAsync(connection, transaction, ct).ConfigureAwait(false);
        }
        cache[key] = albumId;
        return albumId;
    }

    /// <summary>
    /// 在线曲入库。列值对齐 <see cref="CatClawMusic.Data.Remote.RemoteSourceService"/> 的远程曲约定：
    /// Source=WebDAV(1)、Protocol=WebDAV(0)、RemoteId、RemoteCoverPath；FilePath 是入口 URL 而非 CDN 直链。
    /// </summary>
    private static async Task<int> InsertOnlineSongAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        OnlineTrack track,
        int artistId,
        int albumId,
        string cover,
        string remoteKey,
        long now,
        CancellationToken ct)
    {
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = """
            INSERT INTO Songs
                (Title, ArtistId, AlbumId, Duration, FilePath, FileSize, Bitrate,
                 TrackNumber, Year, Genre, DateAdded, DateModified, CoverArtPath,
                 LyricsPath, Source, Protocol, RemoteId, MediaStoreId, RemoteCoverPath)
            VALUES
                ($title, $artistId, $albumId, $duration, $path, 0, 0,
                 0, 0, NULL, $added, $modified, NULL,
                 NULL, $source, $protocol, $remoteId, 0, $remoteCover)
            """;
        cmd.Parameters.AddWithValue("$title", track.Title.Trim());
        cmd.Parameters.AddWithValue("$artistId", artistId);
        cmd.Parameters.AddWithValue("$albumId", albumId);
        cmd.Parameters.AddWithValue("$duration", Math.Max(0, track.DurationSeconds));
        cmd.Parameters.AddWithValue("$path", PlayUrlFallback(track.Id));
        cmd.Parameters.AddWithValue("$added", now);
        cmd.Parameters.AddWithValue("$modified", now);
        cmd.Parameters.AddWithValue("$source", (int)SongSource.WebDAV);
        cmd.Parameters.AddWithValue("$protocol", (int)ProtocolType.WebDAV);
        cmd.Parameters.AddWithValue("$remoteId", remoteKey);
        cmd.Parameters.AddWithValue(
            "$remoteCover",
            (object?)(string.IsNullOrWhiteSpace(cover) ? null : cover) ?? DBNull.Value);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        return await LastInsertIdAsync(connection, transaction, ct).ConfigureAwait(false);
    }

    private static async Task<long> InsertPlaylistAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string name,
        int songCount,
        long now,
        CancellationToken ct)
    {
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = """
            INSERT INTO Playlists (Name, CreatedAt, UpdatedAt, SongCount, IsSystem, SortOrder)
            VALUES ($name, $now, $now, $count, 0,
                    (SELECT COALESCE(MAX(SortOrder), 0) + 1 FROM Playlists))
            """;
        cmd.Parameters.AddWithValue("$name", name);
        cmd.Parameters.AddWithValue("$now", now);
        cmd.Parameters.AddWithValue("$count", songCount);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        return await LastInsertIdAsync(connection, transaction, ct).ConfigureAwait(false);
    }

    private static async Task InsertPlaylistSongsAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        long playlistId,
        IReadOnlyList<int> songIds,
        CancellationToken ct)
    {
        for (int position = 0; position < songIds.Count; position++)
        {
            ct.ThrowIfCancellationRequested();
            using SqliteCommand cmd = connection.CreateCommand();
            cmd.Transaction = transaction;
            cmd.CommandText = """
                INSERT INTO PlaylistSongs (PlaylistId, SongId, Position)
                VALUES ($pid, $sid, $position)
                """;
            cmd.Parameters.AddWithValue("$pid", playlistId);
            cmd.Parameters.AddWithValue("$sid", songIds[position]);
            cmd.Parameters.AddWithValue("$position", position);
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
    }

    private static async Task<int> LastInsertIdAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        CancellationToken ct)
    {
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = "SELECT last_insert_rowid()";
        return Convert.ToInt32(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false));
    }

    /// <summary>
    /// VM 只依赖 Core 契约（<see cref="INeteasePlaylistImporter"/>）：这里把 Data 侧结果
    /// 一对一映射到 <see cref="NeteasePlaylistImportSummary"/>，避免 WinUI 工程引用 Data 类型。
    /// </summary>
    async Task<NeteasePlaylistImportSummary> INeteasePlaylistImporter.ImportAsync(
        string rawInput,
        Action<int, int>? onProgress,
        CancellationToken ct)
    {
        NeteasePlaylistImportResult result = await ImportAsync(rawInput, onProgress, ct).ConfigureAwait(false);
        return new NeteasePlaylistImportSummary(
            result.Status switch
            {
                NeteasePlaylistImportStatus.Success => NeteasePlaylistImportOutcome.Success,
                NeteasePlaylistImportStatus.InvalidLink => NeteasePlaylistImportOutcome.InvalidLink,
                NeteasePlaylistImportStatus.FetchFailed => NeteasePlaylistImportOutcome.FetchFailed,
                NeteasePlaylistImportStatus.EmptyPlaylist => NeteasePlaylistImportOutcome.EmptyPlaylist,
                _ => NeteasePlaylistImportOutcome.Failed,
            },
            result.PlaylistId,
            result.PlaylistName,
            result.Imported,
            result.LocalMatched,
            result.Online,
            result.OnlineAdded,
            result.Skipped,
            result.Error);
    }

    /// <summary>
    /// 同名歌单不覆盖也不合并：覆盖会删掉用户自己往里加的歌，合并则让「再导一次」变成静默翻倍。
    /// 追加序号是唯一无损的选择（Android <c>uniqueName</c> 同策略）。
    /// </summary>
    private static string UniqueName(IEnumerable<string> existingNames, string baseName)
    {
        var names = new HashSet<string>(existingNames, StringComparer.Ordinal);
        if (!names.Contains(baseName)) return baseName;
        for (int index = 2; index <= 99; index++)
        {
            string candidate = $"{baseName}（{index}）";
            if (!names.Contains(candidate)) return candidate;
        }
        return $"{baseName}（{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() % 1000}）";
    }
}
