using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Lyrics;
using CatClawMusic.Core.Models;
using CatClawMusic.Data.Db;
using CatClawMusic.Data.Library;
using CatClawMusic.Data.Lyrics;

namespace CatClawMusic.Data.SongTools;

/// <summary>
/// 标签写入/歌词侧车/内嵌歌词/封面落盘；对齐 Android MetadataEditScreen、LyricsMatchScreen、CoverMatchScreen。
/// 歌词写回（<see cref="ApplyLyricsTextAsync"/>）会先套用户的歌词规则设置
/// （<see cref="LyricsRuleEngine.ApplyTo"/>），与批量匹配/转格式共用同一函数。
/// 标签写盘成功后通过 <see cref="ITagSyncService"/> 同步曲库行，列表/播放页无需重新扫描即可看到新值。
/// </summary>
public sealed class SongFileToolsService : ISongFileTools
{
    private readonly ILibraryRepository _library;
    private readonly IAppPaths _paths;
    private readonly CatClawDatabase _db;
    private readonly ITagEditor _tags;
    private readonly ILyricsSettingsStore? _lyricsSettings;
    private readonly ITagSyncService _tagSync;

    public SongFileToolsService(ILibraryRepository library, IAppPaths paths, CatClawDatabase db, ITagEditor tags)
        : this(library, paths, db, tags, lyricsSettings: null, tagSync: null)
    {
    }

    /// <summary>带歌词规则设置的构造：CompositionRoot 注册 <see cref="ILyricsSettingsStore"/> 后 DI 自动选用。</summary>
    public SongFileToolsService(
        ILibraryRepository library,
        IAppPaths paths,
        CatClawDatabase db,
        ITagEditor tags,
        ILyricsSettingsStore? lyricsSettings)
        : this(library, paths, db, tags, lyricsSettings, tagSync: null)
    {
    }

    /// <summary>
    /// 带曲库同步的构造：CompositionRoot 注册 <see cref="ITagSyncService"/> 后 DI 自动选用；
    /// 未注册时内部仍会构造默认实现，保证标签写盘后曲库行立刻同步（本任务修的 bug 不依赖注册顺序）。
    /// </summary>
    public SongFileToolsService(
        ILibraryRepository library,
        IAppPaths paths,
        CatClawDatabase db,
        ITagEditor tags,
        ILyricsSettingsStore? lyricsSettings,
        ITagSyncService? tagSync)
    {
        _library = library;
        _paths = paths;
        _db = db;
        _tags = tags;
        _lyricsSettings = lyricsSettings;
        _tagSync = tagSync ?? new TagSyncService(db);
    }

    public async Task<SongFileToolResult> WriteTagsAsync(
        int songId, SongTagEdit edit, string? coverSourcePath, CancellationToken ct = default)
    {
        Song? song = await _library.GetSongAsync(songId, ct).ConfigureAwait(false);
        if (song is null) return new(false, "歌曲不存在");
        if (song.IsRemote) return new(false, "远程曲目不支持写标签");
        try
        {
            var tags = new EditableTags
            {
                Title = edit.Title.Trim(),
                Artist = edit.Artist.Trim(),
                Album = edit.Album.Trim(),
                Genre = edit.Genre.Trim(),
                Date = edit.Year > 0 ? edit.Year.ToString() : "",
                TrackNumber = edit.TrackNumber > 0 ? edit.TrackNumber.ToString() : "",
            };
            TagEditResult written = await _tags.WriteAsync(song.FilePath, tags, onlyFillMissing: false, ct)
                .ConfigureAwait(false);
            if (written.Outcome == TagEditOutcome.Failed) return new(false, written.Message);

            string? cover = coverSourcePath;
            if (!string.IsNullOrWhiteSpace(coverSourcePath) && File.Exists(coverSourcePath))
            {
                Directory.CreateDirectory(_paths.CoversDirectory);
                cover = Path.Combine(_paths.CoversDirectory, $"song-{songId}.jpg");
                File.Copy(coverSourcePath, cover, true);
            }
            else
            {
                cover = null;
            }
            UpdatePaths(songId, cover, null);
            // 文件已写成功；同步曲库行（失败只记诊断，不回滚文件写入）。
            await _tagSync.SyncAsync(songId, tags, ct).ConfigureAwait(false);
            return new(true, written.Outcome == TagEditOutcome.Skipped ? "标签已是最新" : "标签已写入");
        }
        catch (Exception ex)
        {
            return new(false, ex.Message);
        }
    }

    public async Task<SongFileToolResult> ApplyLyricsAsync(int songId, string sourcePath, CancellationToken ct = default)
    {
        Song? song = await _library.GetSongAsync(songId, ct).ConfigureAwait(false);
        if (song is null) return new(false, "歌曲不存在");
        if (song.IsRemote) return new(false, "远程曲目请用在线歌词源");
        if (!File.Exists(sourcePath)) return new(false, "歌词文件不存在");
        try
        {
            // 侧车歌词同样先套用户规则（与 ApplyLyricsTextAsync/批量共用同一函数），
            // 不再直接复制源文件，避免「预览干净、写盘脏」的不一致。
            string source = await File.ReadAllTextAsync(sourcePath, ct).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(source)) return new(false, "歌词文件为空");
            string text = await ApplyLyricsRulesAsync(source, ct).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(text)) return new(false, "歌词文件为空");
            string target = Path.ChangeExtension(song.FilePath, ".lrc");
            await File.WriteAllTextAsync(target, text, ct).ConfigureAwait(false);
            UpdatePaths(songId, null, target);
            return new(true, $"已写入 {Path.GetFileName(target)}");
        }
        catch (Exception ex)
        {
            return new(false, ex.Message);
        }
    }

    public async Task<SongFileToolResult> ApplyEmbeddedLyricsAsync(
        int songId, string sourcePath, CancellationToken ct = default)
    {
        Song? song = await _library.GetSongAsync(songId, ct).ConfigureAwait(false);
        if (song is null) return new(false, "歌曲不存在");
        if (song.IsRemote) return new(false, "远程曲目不支持写入内嵌标签");
        if (!File.Exists(sourcePath)) return new(false, "歌词文件不存在");
        try
        {
            string text = await File.ReadAllTextAsync(sourcePath, ct).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(text)) return new(false, "歌词文件为空");
            text = await ApplyLyricsRulesAsync(text, ct).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(text)) return new(false, "歌词文件为空");
            TagEditResult written = await _tags.WriteEmbeddedLyricsAsync(song.FilePath, text, ct)
                .ConfigureAwait(false);
            if (written.Outcome == TagEditOutcome.Failed) return new(false, written.Message);

            UpsertLyricsContent(songId, text);
            UpdatePaths(songId, null, null);
            return new(true, "内嵌歌词已写入");
        }
        catch (Exception ex)
        {
            return new(false, ex.Message);
        }
    }

    public async Task<SongFileToolResult> ApplyLyricsTextAsync(
        int songId, string lyricsText, bool embedded, CancellationToken ct = default)
    {
        Song? song = await _library.GetSongAsync(songId, ct).ConfigureAwait(false);
        if (song is null) return new(false, "歌曲不存在");
        if (song.IsRemote) return new(false, "远程曲目不支持写盘");
        if (string.IsNullOrWhiteSpace(lyricsText)) return new(false, "歌词内容为空");
        try
        {
            string text = await ApplyLyricsRulesAsync(lyricsText, ct).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(text)) return new(false, "歌词内容为空");
            if (embedded)
            {
                TagEditResult written = await _tags.WriteEmbeddedLyricsAsync(song.FilePath, text, ct)
                    .ConfigureAwait(false);
                if (written.Outcome == TagEditOutcome.Failed) return new(false, written.Message);
                UpsertLyricsContent(songId, text);
                return new(true, "内嵌歌词已写入");
            }

            string target = Path.ChangeExtension(song.FilePath, ".lrc");
            await File.WriteAllTextAsync(target, text, ct).ConfigureAwait(false);
            UpdatePaths(songId, null, target);
            return new(true, $"已写入 {Path.GetFileName(target)}");
        }
        catch (Exception ex)
        {
            return new(false, ex.Message);
        }
    }

    /// <summary>
    /// 先按用户歌词规则设置清洗/字符映射/艺人拆分，再编码回文本。
    /// 与批量「匹配歌词 / 格式转换」共用 <see cref="LyricsRuleEngine.ApplyTo"/>（Android 教训：预览与写回不能两套规则）。
    /// 两种情况保留原文本：未注册设置 / 不是可解析歌词；规则无变化时 <c>ApplyTo</c> 返回同一引用，也直接写原文，
    /// 避免默认设置下把用户的非 Plain 文本重编码造成格式漂移。
    /// </summary>
    private async Task<string> ApplyLyricsRulesAsync(string lyricsText, CancellationToken ct)
    {
        if (_lyricsSettings is null) return lyricsText;
        LyricsSettings settings;
        try
        {
            settings = await _lyricsSettings.GetAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return lyricsText;
        }

        return LyricsRulesText.Apply(lyricsText, settings, LyricsExportFormat.Plain);
    }

    public async Task<string?> ReadEmbeddedLyricsAsync(int songId, CancellationToken ct = default)
    {
        Song? song = await _library.GetSongAsync(songId, ct).ConfigureAwait(false);
        if (song is null || song.IsRemote) return null;
        return await _tags.ReadEmbeddedLyricsAsync(song.FilePath, ct).ConfigureAwait(false);
    }

    public async Task<SongFileToolResult> ApplyCoverAsync(int songId, string sourcePath, CancellationToken ct = default)
    {
        Song? song = await _library.GetSongAsync(songId, ct).ConfigureAwait(false);
        if (song is null) return new(false, "歌曲不存在");
        if (!File.Exists(sourcePath)) return new(false, "图片文件不存在");
        try
        {
            Directory.CreateDirectory(_paths.CoversDirectory);
            string ext = Path.GetExtension(sourcePath).ToLowerInvariant();
            if (ext is not ".jpg" and not ".jpeg" and not ".png" and not ".webp") ext = ".jpg";
            string target = Path.Combine(_paths.CoversDirectory, $"song-{songId}{ext}");
            File.Copy(sourcePath, target, true);
            UpdatePaths(songId, target, null);
            return new(true, "封面已更新");
        }
        catch (Exception ex)
        {
            return new(false, ex.Message);
        }
    }

    private void UpdatePaths(int songId, string? cover, string? lyrics)
    {
        try
        {
            _db.EnsureInitializedAsync().GetAwaiter().GetResult();
            using var connection = _db.Open();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = "UPDATE Songs SET CoverArtPath=COALESCE($cover,CoverArtPath), LyricsPath=COALESCE($lyrics,LyricsPath), DateModified=$now WHERE Id=$id";
            cmd.Parameters.AddWithValue("$cover", cover);
            cmd.Parameters.AddWithValue("$lyrics", lyrics);
            cmd.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            cmd.Parameters.AddWithValue("$id", songId);
            cmd.ExecuteNonQuery();
        }
        catch
        {
            // 展示层会重新扫描；更新失败不阻断写盘。
        }
    }

    /// <summary>内嵌歌词写盘后同步曲库缓存，播放页在无侧车时走 Lyrics 表。</summary>
    private void UpsertLyricsContent(int songId, string content)
    {
        try
        {
            _db.EnsureInitializedAsync().GetAwaiter().GetResult();
            using var connection = _db.Open();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                INSERT INTO Lyrics(SongId, LrcPath, Content) VALUES($id, NULL, $content)
                ON CONFLICT(SongId) DO UPDATE SET Content = $content
                """;
            cmd.Parameters.AddWithValue("$id", songId);
            cmd.Parameters.AddWithValue("$content", content);
            cmd.ExecuteNonQuery();
        }
        catch
        {
            // 缓存同步失败不阻断写盘。
        }
    }
}
