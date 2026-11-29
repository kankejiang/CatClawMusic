using System.Collections.Concurrent;
using System.Data;
using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Library;
using CatClawMusic.Core.Models;
using CatClawMusic.Core.Remote;
using CatClawMusic.Data.Db;
using CatClawMusic.Data.Smb;
using Microsoft.Data.Sqlite;

namespace CatClawMusic.Data.Remote;

/// <summary>
/// 远程音源导入：WebDAV 列目录、Subsonic 专辑拉取、SMB UNC 枚举，统一落到本地 Songs。
/// 远程歌曲的 FilePath 是可播放路径/URL，Source 按协议写 WebDAV 或 SMB。
/// 「补全元数据」的判据全部走 Core <see cref="MetadataBackfillRules"/>（与 Android/C# 同一套）。
/// </summary>
public sealed class RemoteSourceService(
    CatClawDatabase db,
    IRemoteArtworkCache artwork,
    IRemoteLyricsCache lyrics,
    IRemoteTrackCache trackCache) : IRemoteSourceService
{
    /// <summary>
    /// 标签读取注入点：生产用 TagLib 读本地缓存音频；测试可注入假委托（生成临时音频或返回纯 fake 快照），
    /// 避免回填测试依赖真实网络/大文件。
    /// </summary>
    private Func<string, CancellationToken, Task<AudioTagSnapshot?>> _tagReader = ReadTagSnapshotAsync;

    /// <summary>Range 读取注入点：默认走 HTTP Range / 本地 seek；测试可注入假 reader 校验 256KB→2MB→8MB 策略。</summary>
    private readonly IRemoteRangeReader _rangeReader = new RemoteRangeReader();

    internal RemoteSourceService(
        CatClawDatabase db,
        IRemoteArtworkCache artwork,
        IRemoteLyricsCache lyrics,
        IRemoteTrackCache trackCache,
        Func<string, CancellationToken, Task<AudioTagSnapshot?>> tagReader,
        IRemoteRangeReader? rangeReader = null)
        : this(db, artwork, lyrics, trackCache)
    {
        _tagReader = tagReader ?? throw new ArgumentNullException(nameof(tagReader));
        if (rangeReader is not null) _rangeReader = rangeReader;
    }
    public async Task<RemoteTestResult> TestAsync(ConnectionProfile profile, CancellationToken ct = default)
    {
        if (profile.Protocol == ProtocolType.SMB)
        {
            using var smb = new SmbNativeClient();
            return await smb.TestAsync(profile, ct).ConfigureAwait(false);
        }
        if (profile.Protocol == ProtocolType.Navidrome)
        {
            using var client = new SubsonicClient(profile);
            return await client.PingAsync(ct).ConfigureAwait(false);
        }
        using var webDav = new WebDavClient(profile);
        return await webDav.TestAsync(ct).ConfigureAwait(false);
    }

    public async Task<RemoteImportResult> ImportAsync(
        ConnectionProfile profile,
        IProgress<RemoteImportProgress>? progress = null,
        CancellationToken ct = default)
    {
        long started = Environment.TickCount64;
        IReadOnlyList<ImportSong> songs;
        if (profile.Protocol == ProtocolType.Navidrome)
            songs = await LoadNavidromeAsync(profile, progress, ct).ConfigureAwait(false);
        else if (profile.Protocol == ProtocolType.WebDAV)
            songs = await LoadWebDavAsync(profile, progress, ct).ConfigureAwait(false);
        else if (profile.Protocol == ProtocolType.SMB)
            songs = await LoadSmbAsync(profile, progress, ct).ConfigureAwait(false);
        else
            throw new NotSupportedException($"不支持的远程协议：{profile.Protocol}");

        progress?.Report(new RemoteImportProgress(0, songs.Count, "缓存封面与歌词"));
        songs = await CacheCoversAsync(profile, songs, progress, ct).ConfigureAwait(false);
        songs = await CacheLyricsAsync(profile, songs, progress, ct).ConfigureAwait(false);
        var result = await UpsertAsync(profile, songs, progress, ct).ConfigureAwait(false);
        return result with { ElapsedMs = Environment.TickCount64 - started };
    }

    public async Task<RemoteBackfillResult> BackfillMetadataAsync(
        ConnectionProfile profile,
        IProgress<RemoteImportProgress>? progress = null,
        CancellationToken ct = default)
    {
        long started = Environment.TickCount64;
        // Navidrome 清单自带完整元数据，无需回填（与 Android 一致）。
        if (profile.Protocol == ProtocolType.Navidrome)
            return new RemoteBackfillResult(0, 0, 0, 0, Environment.TickCount64 - started);

        try
        {
            return await BackfillCoreAsync(profile, progress, ct).ConfigureAwait(false);
        }
        finally
        {
            // 回填结束清空 Range 整份响应缓存：一次回填可能命中很多「服务端忽略 Range」的大文件，
            // 不清会让整份响应在内存里累积到进程结束（RemoteRangeReader 每 URL 上限 64MB）。
            _rangeReader.ClearWholeResponseCache();
        }
    }

    private async Task<RemoteBackfillResult> BackfillCoreAsync(
        ConnectionProfile profile,
        IProgress<RemoteImportProgress>? progress,
        CancellationToken ct)
    {
        long started = Environment.TickCount64;
        await db.EnsureInitializedAsync(ct).ConfigureAwait(false);
        var rows = LoadMissingMetadata(profile);
        if (rows.Count == 0)
            return new RemoteBackfillResult(0, 0, 0, 0, Environment.TickCount64 - started);

        // Range 三级取头/尾（避免整首下载）：256KB 头 → 2MB 头（flac/ape/wav 等大标签容器）
        // → 8MB 尾（m4a/mp4/moov 在尾部）；都不行才回落整首缓存路径。
        // 服务端不支持 Range（回 200 整份）时由 RemoteRangeReader 缓存整份，同一文件只请求一次。
        int updated = 0, skipped = 0, failed = 0, processed = 0;
        var patches = new ConcurrentBag<BackfillPatch>();
        using var gate = new SemaphoreSlim(MetadataBackfillRules.Workers, MetadataBackfillRules.Workers);
        var tasks = rows.Select(async row =>
        {
            await gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                ct.ThrowIfCancellationRequested();
                // 内存复查：排队期间别的导入/回填可能已把该行补全（SQL 与这里用同一判据）。
                if (!MetadataBackfillRules.NeedsBackfill(row.Duration, row.ArtistId))
                {
                    Interlocked.Increment(ref skipped);
                    return;
                }

                var song = new Song
                {
                    Id = row.Id,
                    Title = row.Title,
                    FilePath = row.FilePath,
                    Source = row.Source,
                    Protocol = profile.Protocol,
                    RemoteId = row.RemoteId,
                    FileSizeBytes = row.FileSize,
                };
                RangeFetchResult range = await FetchTagsWithRangesAsync(song, ct).ConfigureAwait(false);
                if (range.NotAudio)
                {
                    // LooksLikeAudio 预检失败：半截下载/加密/伪装成音频的文件，不回落整首白下。
                    Interlocked.Increment(ref skipped);
                    return;
                }
                AudioTagSnapshot? fetched = range.Tags;
                if (!MetadataBackfillRules.HasUseful(fetched))
                {
                    // Range 不可用（null）或三级窗口都没解出来：回落整首缓存路径，保持兼容。
                    string local = await trackCache.GetLocalPathAsync(song, ct).ConfigureAwait(false);
                    fetched = await _tagReader(local, ct).ConfigureAwait(false);
                }
                if (!MetadataBackfillRules.HasUseful(fetched))
                {
                    Interlocked.Increment(ref skipped);
                    return;
                }

                var current = new AudioTagSnapshot(
                    Title: row.Title,
                    Artist: row.ArtistName,
                    Album: row.AlbumName,
                    DurationMs: row.Duration > 0 ? row.Duration * 1000L : 0,
                    BitrateKbps: row.Bitrate,
                    Year: row.Year,
                    TrackNumber: row.TrackNumber,
                    Genre: row.Genre);
                // WebDAV 骨架标题来自文件名，可能带百分号编码；decodeTitle 用 PercentDecode（`+` 不转空格）。
                AudioTagSnapshot merged = MetadataBackfillRules.Merge(
                    current,
                    fetched,
                    decodeTitle: profile.Protocol == ProtocolType.WebDAV);
                patches.Add(new BackfillPatch(row, merged));
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                Interlocked.Increment(ref failed);
            }
            finally
            {
                gate.Release();
                int done = Interlocked.Increment(ref processed);
                if (MetadataBackfillRules.ReportsProgress(done, rows.Count))
                    progress?.Report(new RemoteImportProgress(done, rows.Count, "读取音频元数据"));
            }
        }).ToArray();
        await Task.WhenAll(tasks).ConfigureAwait(false);

        if (!patches.IsEmpty)
        {
            // 按 Id 排序保证分批与落库顺序稳定；每 PersistBatch 行一个事务：
            // 取消时已提交的批次不白跑，未提交的最多丢一批（50 行）。
            List<BackfillPatch> ordered = patches.OrderBy(patch => patch.Row.Id).ToList();
            int persisted = 0;
            foreach (BackfillPatch[] chunk in ordered.Chunk(MetadataBackfillRules.PersistBatch))
            {
                ct.ThrowIfCancellationRequested();
                updated += await ApplyBackfillBatchAsync(profile, chunk, ct).ConfigureAwait(false);
                persisted += chunk.Length;
                progress?.Report(new RemoteImportProgress(persisted, ordered.Count, "补全写入"));
            }
        }

        progress?.Report(new RemoteImportProgress(rows.Count, rows.Count, $"补全完成：更新 {updated} 首"));
        return new RemoteBackfillResult(
            rows.Count,
            updated,
            skipped,
            failed,
            Environment.TickCount64 - started);
    }

    private static async Task<IReadOnlyList<ImportSong>> LoadWebDavAsync(
        ConnectionProfile profile,
        IProgress<RemoteImportProgress>? progress,
        CancellationToken ct)
    {
        using var client = new WebDavClient(profile);
        var test = await client.TestAsync(ct).ConfigureAwait(false);
        if (!test.Ok) throw new IOException($"WebDAV 连接失败：{test.Message}");

        progress?.Report(new RemoteImportProgress(0, 0, "正在列目录"));
        var files = await client.ListAllAsync(profile.BasePath, ct).ConfigureAwait(false);
        var images = files
            .Where(f => !f.IsDirectory && RemoteSourceRules.IsImageSidecar(f.Name))
            .GroupBy(f => RemoteSourceRules.SidecarKey(f.Path))
            .ToDictionary(g => g.Key, g => g.First());
        var lyrics = files
            .Where(f => !f.IsDirectory && RemoteSourceRules.IsLyricsSidecar(f.Name))
            .GroupBy(f => RemoteSourceRules.SidecarKey(f.Path))
            .ToDictionary(g => g.Key, g => g.First());

        var songs = new List<ImportSong>();
        foreach (var file in files.Where(f => !f.IsDirectory && RemoteSourceRules.IsAudioFile(f.Name)))
        {
            string key = RemoteSourceRules.SidecarKey(file.Path);
            var image = images.GetValueOrDefault(key);
            var lyric = lyrics.GetValueOrDefault(key);
            songs.Add(new ImportSong(
                RemoteId: file.Path,
                Title: RemoteSourceRules.TitleFromFileName(file.Name),
                Artist: "",
                Album: "",
                DurationSeconds: 0,
                StreamUrl: client.BuildStreamUrl(file.Path),
                CoverUrl: image is null ? null : client.BuildStreamUrl(image.Path),
                RemoteCoverPath: image?.Path,
                SizeBytes: file.Size,
                BitrateKbps: 0,
                LyricsUrl: lyric is null ? null : client.BuildStreamUrl(lyric.Path),
                RemoteLyricsPath: lyric?.Path,
                LyricsPath: null));
        }
        return songs;
    }

    private static async Task<IReadOnlyList<ImportSong>> LoadSmbAsync(
        ConnectionProfile profile,
        IProgress<RemoteImportProgress>? progress,
        CancellationToken ct)
    {
        using var client = new SmbNativeClient();
        var test = await client.TestAsync(profile, ct).ConfigureAwait(false);
        if (!test.Ok) throw new IOException($"SMB 连接失败：{test.Message}");

        progress?.Report(new RemoteImportProgress(0, 0, "正在扫描共享目录"));
        var files = await client.ListAllAsync(profile, progress, ct).ConfigureAwait(false);
        var images = files
            .Where(f => !f.IsDirectory && RemoteSourceRules.IsImageSidecar(f.Name))
            .GroupBy(f => RemoteSourceRules.SidecarKey(f.Path))
            .ToDictionary(g => g.Key, g => g.First());
        var lyrics = files
            .Where(f => !f.IsDirectory && RemoteSourceRules.IsLyricsSidecar(f.Name))
            .GroupBy(f => RemoteSourceRules.SidecarKey(f.Path))
            .ToDictionary(g => g.Key, g => g.First());

        var songs = new List<ImportSong>();
        foreach (var file in files.Where(f => !f.IsDirectory && RemoteSourceRules.IsAudioFile(f.Name)))
        {
            string key = RemoteSourceRules.SidecarKey(file.Path);
            var image = images.GetValueOrDefault(key);
            var lyric = lyrics.GetValueOrDefault(key);
            songs.Add(new ImportSong(
                RemoteId: file.Path,
                Title: RemoteSourceRules.TitleFromFileName(file.Name),
                Artist: "",
                Album: "",
                DurationSeconds: 0,
                StreamUrl: SmbNativeClient.StreamUrl(profile, file.Path),
                CoverUrl: image is null ? null : SmbNativeClient.StreamUrl(profile, image.Path),
                RemoteCoverPath: image?.Path,
                SizeBytes: file.Size,
                BitrateKbps: 0,
                LyricsUrl: lyric is null ? null : SmbNativeClient.StreamUrl(profile, lyric.Path),
                RemoteLyricsPath: lyric?.Path,
                LyricsPath: null));
        }
        return songs;
    }

    private async Task<IReadOnlyList<ImportSong>> LoadNavidromeAsync(
        ConnectionProfile profile,
        IProgress<RemoteImportProgress>? progress,
        CancellationToken ct)
    {
        using var client = new SubsonicClient(profile);
        var ping = await client.PingAsync(ct).ConfigureAwait(false);
        if (!ping.Ok) throw new IOException($"Navidrome 连接失败：{ping.Message}");

        progress?.Report(new RemoteImportProgress(0, 0, "正在读取专辑"));
        var tracks = await client.GetAllTracksAsync(
            new Progress<(int Albums, int Tracks)>(p =>
                progress?.Report(new RemoteImportProgress(0, 0, $"已读 {p.Albums} 张专辑 / {p.Tracks} 首"))),
            ct).ConfigureAwait(false);

        string cacheKey = $"{profile.Id}|{profile.Protocol}|{profile.Host}|{profile.BasePath}";
        var lyricsPaths = new Dictionary<string, string?>(StringComparer.Ordinal);
        using var gate = new SemaphoreSlim(4, 4);
        int done = 0;
        var lyricTasks = tracks.Select(async track =>
        {
            await gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                string? text = await client.LyricsAsync(track.RemoteId, ct).ConfigureAwait(false);
                string? path = text is null
                    ? null
                    : await lyrics.SaveTextAsync(cacheKey, track.RemoteId, text, ct).ConfigureAwait(false);
                lock (lyricsPaths) lyricsPaths[track.RemoteId] = path;
                int count = Interlocked.Increment(ref done);
                if (count % 20 == 0)
                    progress?.Report(new RemoteImportProgress(count, tracks.Count, "读取歌词"));
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                lock (lyricsPaths) lyricsPaths[track.RemoteId] = null;
            }
            finally
            {
                gate.Release();
            }
        }).ToArray();
        await Task.WhenAll(lyricTasks).ConfigureAwait(false);

        return tracks.Select(t => new ImportSong(
            RemoteId: t.RemoteId,
            Title: t.Title,
            Artist: t.Artist,
            Album: t.Album,
            DurationSeconds: t.DurationSeconds,
            StreamUrl: t.StreamUrl,
            CoverUrl: t.CoverArtUrl,
            RemoteCoverPath: null,
            SizeBytes: t.SizeBytes,
            BitrateKbps: t.BitrateKbps,
            LyricsUrl: null,
            RemoteLyricsPath: null,
            LyricsPath: lyricsPaths.GetValueOrDefault(t.RemoteId))).ToList();
    }

    /// <summary>
    /// 封面 URL 不能直接交给 XAML：WebDAV 带 Basic Auth，Navidrome 带 token。
    /// 先统一落成本地图片；失败时保留 URL 供下次导入重试，不阻断整次导入。
    /// </summary>
    private async Task<IReadOnlyList<ImportSong>> CacheCoversAsync(
        ConnectionProfile profile,
        IReadOnlyList<ImportSong> songs,
        IProgress<RemoteImportProgress>? progress,
        CancellationToken ct)
    {
        var urls = songs
            .Select(s => s.CoverUrl)
            .Where(u => !string.IsNullOrWhiteSpace(u))
            .Cast<string>()
            .Distinct(StringComparer.Ordinal)
            .ToList();
        if (urls.Count == 0) return songs;

        string cacheKey = $"{profile.Id}|{profile.Protocol}|{profile.Host}|{profile.BasePath}";
        var localByUrl = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int i = 0; i < urls.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report(new RemoteImportProgress(i, urls.Count, "缓存封面"));
            try
            {
                string? local = await artwork.GetLocalPathAsync(cacheKey, urls[i], ct).ConfigureAwait(false);
                if (local is not null) localByUrl[urls[i]] = local;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                // 封面失败不影响音频导入；保留原 URL，下次导入再试。
            }
        }
        progress?.Report(new RemoteImportProgress(urls.Count, urls.Count, "封面缓存完成"));

        return songs.Select(song =>
        {
            string? url = song.CoverUrl;
            string? local;
            if (url is null || !localByUrl.TryGetValue(url, out local) || local is null)
                return song;
            return song with { CoverUrl = local };
        }).ToList();
    }

    /// <summary>WebDAV 侧车歌词落本地，LyricsPath 只保存本地路径；失败保留旧歌词。</summary>
    private async Task<IReadOnlyList<ImportSong>> CacheLyricsAsync(
        ConnectionProfile profile,
        IReadOnlyList<ImportSong> songs,
        IProgress<RemoteImportProgress>? progress,
        CancellationToken ct)
    {
        var items = songs
            .Where(s => !string.IsNullOrWhiteSpace(s.LyricsUrl) && !string.IsNullOrWhiteSpace(s.RemoteLyricsPath))
            .Select(s => (Song: s, Url: s.LyricsUrl!, RemotePath: s.RemoteLyricsPath!))
            .ToList();
        if (items.Count == 0) return songs;

        string cacheKey = $"{profile.Id}|{profile.Protocol}|{profile.Host}|{profile.BasePath}";
        var localByKey = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int i = 0; i < items.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report(new RemoteImportProgress(i, items.Count, "缓存歌词"));
            string key = items[i].RemotePath;
            try
            {
                string? local = await lyrics.GetLocalPathAsync(
                    cacheKey, items[i].Url, items[i].RemotePath, ct).ConfigureAwait(false);
                if (local is not null) localByKey[key] = local;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                // 歌词失败不阻断音频导入；保留旧 LyricsPath。
            }
        }
        progress?.Report(new RemoteImportProgress(items.Count, items.Count, "歌词缓存完成"));

        return songs.Select(song =>
        {
            string? remotePath = song.RemoteLyricsPath;
            string? local;
            if (remotePath is null || !localByKey.TryGetValue(remotePath, out local) || local is null)
                return song;
            return song with { LyricsPath = local };
        }).ToList();
    }

    /// <summary>
    /// Range 三级取头/尾解标签：
    ///   1) 头 256KB（<see cref="MetadataBackfillRules.TagHeadBytes"/>）+ LooksLikeAudio 预检；
    ///   2) 解不出且容器易带大标签头（flac/ape/wav/aiff/dsf/wv）→ 头 2MB；
    ///   3) 仍无真值且 moov 常在尾部（m4a/mp4/m4b）、文件大小已知 → 尾 min(8MB, size)；
    /// 返回 NotAudio=true 表示文件不像音频（跳过，不回落整首）；Tags 为 null 或不可用时调用方回落整首缓存。
    /// </summary>
    private async Task<RangeFetchResult> FetchTagsWithRangesAsync(Song song, CancellationToken ct)
    {
        try
        {
            string extensionHint = string.IsNullOrWhiteSpace(song.RemoteId) ? song.FilePath : song.RemoteId;
            byte[]? head = await _rangeReader
                .ReadRangeAsync(song, 0, MetadataBackfillRules.TagHeadBytes, ct)
                .ConfigureAwait(false);
            if (head is null) return new RangeFetchResult(NotAudio: false, Tags: null);
            if (!MetadataBackfillRules.LooksLikeAudio(head))
                return new RangeFetchResult(NotAudio: true, Tags: null);

            AudioTagSnapshot? tags = RemoteTagExtractor.TryParse(head, extensionHint);
            if (MetadataBackfillRules.HasUseful(tags))
                return new RangeFetchResult(NotAudio: false, Tags: tags);

            bool largeTagContainer =
                MetadataBackfillRules.MayHaveLargeTagHeader(extensionHint) ||
                MetadataBackfillRules.MayHaveLargeTagHeader(song.FilePath);
            if (largeTagContainer)
            {
                byte[]? large = await _rangeReader
                    .ReadRangeAsync(song, 0, MetadataBackfillRules.TagHeadLargeBytes, ct)
                    .ConfigureAwait(false);
                if (large is not null && MetadataBackfillRules.LooksLikeAudio(large))
                {
                    tags = RemoteTagExtractor.TryParse(large, extensionHint) ?? tags;
                    if (MetadataBackfillRules.HasUseful(tags))
                        return new RangeFetchResult(NotAudio: false, Tags: tags);
                }
            }

            bool moovAtTail =
                MetadataBackfillRules.MayHaveMoovAtTail(extensionHint) ||
                MetadataBackfillRules.MayHaveMoovAtTail(song.FilePath);
            if (moovAtTail)
            {
                long tail = MetadataBackfillRules.TailBytes(song.FileSizeBytes);
                if (tail > 0)
                {
                    int length = (int)Math.Min(tail, int.MaxValue);
                    byte[]? tailBytes = await _rangeReader
                        .ReadRangeAsync(song, song.FileSizeBytes - tail, length, ct)
                        .ConfigureAwait(false);
                    if (tailBytes is not null)
                    {
                        AudioTagSnapshot? mp4 = RemoteTagExtractor.TryParseMp4(tailBytes);
                        if (MetadataBackfillRules.HasUseful(mp4))
                            return new RangeFetchResult(NotAudio: false, Tags: mp4);
                    }
                }
            }

            return new RangeFetchResult(NotAudio: false, Tags: tags);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return new RangeFetchResult(NotAudio: false, Tags: null);
        }
    }

    private readonly record struct RangeFetchResult(bool NotAudio, AudioTagSnapshot? Tags);

    /// <summary>
    /// 选出「还缺元数据」的骨架行：条件是 Core <see cref="MetadataBackfillRules.NeedsBackfill"/> 的 SQL 版本
    /// （<c>Duration &lt;= 0 OR ArtistId = 0</c>；NULL 用 COALESCE 兜住）。
    /// 旧实现只筛 <c>Duration &lt;= 0</c>，缺歌手/专辑但有时长的行永远不会被回填。
    /// </summary>
    private List<BackfillRow> LoadMissingMetadata(ConnectionProfile profile)
    {
        int source = (int)(profile.Protocol == ProtocolType.SMB ? SongSource.SMB : SongSource.WebDAV);
        using var connection = db.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT s.Id, s.Title, s.FilePath, s.FileSize, s.RemoteId, s.Source,
                   COALESCE(s.Duration, 0), COALESCE(s.ArtistId, 0), COALESCE(s.AlbumId, 0),
                   COALESCE(ar.Name, ''),
                   COALESCE(NULLIF(al.Title, ''), al.Name, ''),
                   COALESCE(s.Bitrate, 0), COALESCE(s.Year, 0),
                   COALESCE(s.TrackNumber, 0), COALESCE(s.Genre, '')
            FROM Songs s
            LEFT JOIN Artists ar ON ar.Id = s.ArtistId
            LEFT JOIN Albums al ON al.Id = s.AlbumId
            WHERE s.Source = $source
              AND (COALESCE(s.Duration, 0) <= 0 OR COALESCE(s.ArtistId, 0) = 0)
            ORDER BY s.Id
            """;
        cmd.Parameters.AddWithValue("$source", source);
        using var reader = cmd.ExecuteReader();
        var rows = new List<BackfillRow>();
        while (reader.Read())
        {
            rows.Add(new BackfillRow(
                Id: reader.GetInt32(0),
                Title: reader.IsDBNull(1) ? "" : reader.GetString(1),
                FilePath: reader.IsDBNull(2) ? "" : reader.GetString(2),
                FileSize: reader.IsDBNull(3) ? 0 : reader.GetInt64(3),
                RemoteId: reader.IsDBNull(4) ? null : reader.GetString(4),
                Source: (SongSource)(reader.IsDBNull(5) ? 0 : reader.GetInt32(5)),
                Duration: reader.GetInt32(6),
                ArtistId: reader.GetInt32(7),
                AlbumId: reader.GetInt32(8),
                ArtistName: reader.GetString(9),
                AlbumName: reader.GetString(10),
                Bitrate: reader.GetInt32(11),
                Year: reader.GetInt32(12),
                TrackNumber: reader.GetInt32(13),
                Genre: reader.GetString(14)));
        }
        return rows;
    }

    /// <summary>
    /// 落一批（最多 <see cref="MetadataBackfillRules.PersistBatch"/> 行）：一个事务内复用艺人/专辑、
    /// 合并后的标题/时长/年份/音轨/码率/流派写回；值来自 <see cref="MetadataBackfillRules.Merge"/>，
    /// 占位词不会顶掉真值（数值列仅 >0 才覆盖由 Merge 保证）。
    /// </summary>
    private async Task<int> ApplyBackfillBatchAsync(
        ConnectionProfile profile,
        IReadOnlyList<BackfillPatch> patches,
        CancellationToken ct)
    {
        await db.EnsureInitializedAsync(ct).ConfigureAwait(false);
        using var connection = db.Open();
        using var transaction = connection.BeginTransaction();
        var artists = new Dictionary<string, int>(StringComparer.Ordinal);
        var albums = new Dictionary<string, int>(StringComparer.Ordinal);
        var touchedAlbums = new HashSet<int>();
        int updated = 0;

        foreach (BackfillPatch patch in patches)
        {
            ct.ThrowIfCancellationRequested();
            AudioTagSnapshot merged = patch.Merged;
            int artistId = patch.Row.ArtistId;
            string artist = (merged.Artist ?? "").Trim();
            if (artist.Length > 0)
                artistId = EnsureArtist(connection, transaction, artist, artists);
            int albumId = patch.Row.AlbumId;
            string album = (merged.Album ?? "").Trim();
            if (album.Length > 0 && artistId > 0)
            {
                albumId = EnsureAlbum(connection, transaction, album, artist, artistId, null, albums);
                if (albumId > 0) touchedAlbums.Add(albumId);
            }
            int duration = merged.DurationMs > 0
                ? (int)Math.Round(merged.DurationMs / 1000.0)
                : patch.Row.Duration;
            if (artistId <= 0 && albumId <= 0 && duration <= 0) continue;

            using var cmd = connection.CreateCommand();
            cmd.Transaction = transaction;
            cmd.CommandText = """
                UPDATE Songs SET
                    Title = COALESCE(NULLIF($title, ''), Title),
                    Duration = $duration,
                    ArtistId = $artistId,
                    AlbumId = $albumId,
                    Year = CASE WHEN $year > 0 THEN $year ELSE Year END,
                    TrackNumber = CASE WHEN $track > 0 THEN $track ELSE TrackNumber END,
                    Bitrate = CASE WHEN $bitrate > 0 THEN $bitrate ELSE Bitrate END,
                    Genre = COALESCE($genre, Genre)
                WHERE Id = $id
                  AND (COALESCE(Duration, 0) <= 0 OR COALESCE(ArtistId, 0) = 0)
                """;
            cmd.Parameters.AddWithValue("$title", (merged.Title ?? "").Trim());
            cmd.Parameters.AddWithValue("$duration", duration);
            cmd.Parameters.AddWithValue("$artistId", artistId);
            cmd.Parameters.AddWithValue("$albumId", albumId);
            cmd.Parameters.AddWithValue("$year", merged.Year);
            cmd.Parameters.AddWithValue("$track", merged.TrackNumber);
            cmd.Parameters.AddWithValue("$bitrate", merged.BitrateKbps);
            cmd.Parameters.AddWithValue(
                "$genre", string.IsNullOrWhiteSpace(merged.Genre) ? DBNull.Value : merged.Genre.Trim());
            cmd.Parameters.AddWithValue("$id", patch.Row.Id);
            updated += cmd.ExecuteNonQuery();

            if (artistId > 0)
            {
                using var link = connection.CreateCommand();
                link.Transaction = transaction;
                link.CommandText = """
                    INSERT INTO SongArtists (SongId, ArtistId)
                    SELECT $sid, $aid
                    WHERE NOT EXISTS (SELECT 1 FROM SongArtists WHERE SongId=$sid AND ArtistId=$aid)
                    """;
                link.Parameters.AddWithValue("$sid", patch.Row.Id);
                link.Parameters.AddWithValue("$aid", artistId);
                link.ExecuteNonQuery();
            }
        }

        foreach (int albumId in touchedAlbums)
            RefreshAlbumCount(connection, transaction, albumId);
        transaction.Commit();
        return updated;
    }

    private async Task<RemoteImportResult> UpsertAsync(
        ConnectionProfile profile,
        IReadOnlyList<ImportSong> songs,
        IProgress<RemoteImportProgress>? progress,
        CancellationToken ct)
    {
        await db.EnsureInitializedAsync(ct).ConfigureAwait(false);
        using var connection = db.Open();
        using var transaction = connection.BeginTransaction();
        var artistIds = new Dictionary<string, int>(StringComparer.Ordinal);
        var albumIds = new Dictionary<string, int>(StringComparer.Ordinal);
        var touchedAlbums = new HashSet<int>();
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        int inserted = 0, updated = 0;

        foreach (var song in songs)
        {
            ct.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(song.Title)) continue;
            int artistId = EnsureArtist(connection, transaction, song.Artist, artistIds);
            int albumId = EnsureAlbum(connection, transaction, song.Album, song.Artist, artistId,
                song.CoverUrl, albumIds);
            if (albumId > 0) touchedAlbums.Add(albumId);

            int? existing = FindExisting(connection, transaction, profile, song.RemoteId, song.StreamUrl);
            if (existing is null)
            {
                InsertSong(connection, transaction, profile, song, artistId, albumId, now);
                inserted++;
            }
            else
            {
                UpdateSong(connection, transaction, profile, song, artistId, albumId, existing.Value, now);
                updated++;
            }

            int done = inserted + updated;
            if (done % 20 == 0 || done == songs.Count)
                progress?.Report(new RemoteImportProgress(done, songs.Count, "导入中"));
        }

        foreach (int albumId in touchedAlbums)
            RefreshAlbumCount(connection, transaction, albumId);
        transaction.Commit();
        progress?.Report(new RemoteImportProgress(inserted + updated, songs.Count, "导入完成"));
        return new RemoteImportResult(songs.Count, inserted, updated, 0);
    }

    private static int? FindExisting(
        SqliteConnection connection,
        SqliteTransaction transaction,
        ConnectionProfile profile,
        string remoteId,
        string streamUrl)
    {
        int source = (int)(profile.Protocol == ProtocolType.SMB ? SongSource.SMB : SongSource.WebDAV);
        using var byRemote = connection.CreateCommand();
        byRemote.Transaction = transaction;
        byRemote.CommandText = """
            SELECT Id FROM Songs
            WHERE Source=$source AND Protocol=$protocol AND RemoteId=$remoteId
            ORDER BY Id LIMIT 1
            """;
        byRemote.Parameters.AddWithValue("$source", source);
        byRemote.Parameters.AddWithValue("$protocol", (int)profile.Protocol);
        byRemote.Parameters.AddWithValue("$remoteId", remoteId);
        object? id = byRemote.ExecuteScalar();
        if (id is not null and not DBNull) return Convert.ToInt32(id);

        using var byPath = connection.CreateCommand();
        byPath.Transaction = transaction;
        byPath.CommandText = "SELECT Id FROM Songs WHERE FilePath=$path LIMIT 1";
        byPath.Parameters.AddWithValue("$path", streamUrl);
        id = byPath.ExecuteScalar();
        return id is null or DBNull ? null : Convert.ToInt32(id);
    }

    private static void InsertSong(
        SqliteConnection connection,
        SqliteTransaction transaction,
        ConnectionProfile profile,
        ImportSong song,
        int artistId,
        int albumId,
        long now)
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
                 0, 0, NULL, $added, $modified, $cover,
                 $lyrics, $source, $protocol, $remoteId, 0, $remoteCover)
            """;
        BindSong(cmd, profile, song, artistId, albumId, now);
        cmd.ExecuteNonQuery();
    }

    private static void UpdateSong(
        SqliteConnection connection,
        SqliteTransaction transaction,
        ConnectionProfile profile,
        ImportSong song,
        int artistId,
        int albumId,
        int id,
        long now)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = """
            UPDATE Songs SET
                Title=$title, ArtistId=$artistId, AlbumId=$albumId, Duration=$duration,
                FilePath=$path, FileSize=$size, Bitrate=$bitrate, DateModified=$modified,
                CoverArtPath=$cover, LyricsPath=COALESCE($lyrics, LyricsPath),
                Source=$source, Protocol=$protocol,
                RemoteId=$remoteId, RemoteCoverPath=$remoteCover
            WHERE Id=$id
            """;
        cmd.Parameters.AddWithValue("$id", id);
        BindSong(cmd, profile, song, artistId, albumId, now, includeAdded: false);
        cmd.ExecuteNonQuery();
    }

    private static void BindSong(
        SqliteCommand cmd,
        ConnectionProfile profile,
        ImportSong song,
        int artistId,
        int albumId,
        long now,
        bool includeAdded = true)
    {
        cmd.Parameters.AddWithValue("$title", song.Title);
        cmd.Parameters.AddWithValue("$artistId", artistId);
        cmd.Parameters.AddWithValue("$albumId", albumId);
        cmd.Parameters.AddWithValue("$duration", song.DurationSeconds);
        cmd.Parameters.AddWithValue("$path", song.StreamUrl);
        cmd.Parameters.AddWithValue("$size", song.SizeBytes);
        cmd.Parameters.AddWithValue("$bitrate", song.BitrateKbps);
        if (includeAdded) cmd.Parameters.AddWithValue("$added", now);
        cmd.Parameters.AddWithValue("$modified", now);
        cmd.Parameters.AddWithValue("$cover", (object?)song.CoverUrl ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$lyrics", (object?)song.LyricsPath ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$source", (int)(profile.Protocol == ProtocolType.SMB ? SongSource.SMB : SongSource.WebDAV));
        cmd.Parameters.AddWithValue("$protocol", (int)profile.Protocol);
        cmd.Parameters.AddWithValue("$remoteId", song.RemoteId);
        cmd.Parameters.AddWithValue("$remoteCover", (object?)song.RemoteCoverPath ?? DBNull.Value);
    }

    private static int EnsureArtist(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string name,
        Dictionary<string, int> cache)
    {
        string key = name.Trim();
        if (key.Length == 0) return 0;
        if (cache.TryGetValue(key, out int cached)) return cached;

        using var find = connection.CreateCommand();
        find.Transaction = transaction;
        find.CommandText = "SELECT Id FROM Artists WHERE Name=$name ORDER BY Id LIMIT 1";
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
            using var last = connection.CreateCommand();
            last.Transaction = transaction;
            last.CommandText = "SELECT last_insert_rowid()";
            id = Convert.ToInt32(last.ExecuteScalar());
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
        string key = title.Trim();
        if (key.Length == 0) return 0;
        string cacheKey = $"{artistId}\u001f{key}";
        if (cache.TryGetValue(cacheKey, out int cached)) return cached;

        using var find = connection.CreateCommand();
        find.Transaction = transaction;
        find.CommandText = """
            SELECT Id FROM Albums
            WHERE COALESCE(Title, '')=$title AND COALESCE(ArtistId, 0)=$artistId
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
            insert.Parameters.AddWithValue("$artist", artist);
            insert.Parameters.AddWithValue("$artistId", artistId);
            insert.Parameters.AddWithValue("$cover", (object?)coverUrl ?? DBNull.Value);
            insert.ExecuteNonQuery();
            using var last = connection.CreateCommand();
            last.Transaction = transaction;
            last.CommandText = "SELECT last_insert_rowid()";
            id = Convert.ToInt32(last.ExecuteScalar());
        }
        else if (!string.IsNullOrWhiteSpace(coverUrl))
        {
            using var cover = connection.CreateCommand();
            cover.Transaction = transaction;
            cover.CommandText = "UPDATE Albums SET CoverArtPath=$cover WHERE Id=$id";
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
            UPDATE Albums SET SongCount=(
                SELECT COUNT(*) FROM Songs WHERE AlbumId=$id
            ) WHERE Id=$id
            """;
        cmd.Parameters.AddWithValue("$id", albumId);
        cmd.ExecuteNonQuery();
    }

    /// <summary>
    /// 生产标签读取（整首缓存回落路径）：已由 <see cref="RemoteTrackCache"/> 落到本地，用 TagLib 读成 Core 快照。
    /// 正常回填优先走 Range；只有 Range 不可用/三级窗口都失败才走这里。
    /// </summary>
    private static Task<AudioTagSnapshot?> ReadTagSnapshotAsync(string filePath, CancellationToken ct)
        => Task.Run(() =>
        {
            using TagLib.File audio = TagLib.File.Create(filePath, TagLib.ReadStyle.PictureLazy);
            return (AudioTagSnapshot?)RemoteTagExtractor.ToSnapshot(audio);
        }, ct);

    private sealed record BackfillRow(
        int Id,
        string Title,
        string FilePath,
        long FileSize,
        string? RemoteId,
        SongSource Source,
        int Duration,
        int ArtistId,
        int AlbumId,
        string ArtistName,
        string AlbumName,
        int Bitrate,
        int Year,
        int TrackNumber,
        string Genre);

    private sealed record BackfillPatch(
        BackfillRow Row,
        AudioTagSnapshot Merged);

    private sealed record ImportSong(
        string RemoteId,
        string Title,
        string Artist,
        string Album,
        int DurationSeconds,
        string StreamUrl,
        string? CoverUrl,
        string? RemoteCoverPath,
        long SizeBytes,
        int BitrateKbps,
        string? LyricsUrl,
        string? RemoteLyricsPath,
        string? LyricsPath);
}
