using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Batch;
using CatClawMusic.Core.Lyrics;
using CatClawMusic.Data.Db;
using CatClawMusic.Data.Library;
using CatClawMusic.Data.Plugins;
using LyricsDocument = CatClawMusic.Core.Lyrics.Lyrics;

namespace CatClawMusic.Data.Batch;

/// <summary>
/// 批量操作执行器，逐项对齐 Android <c>lyrico/batch/BatchProcessors.kt</c> + <c>BatchRunner.kt</c>：
///   - 串行处理（并发写同一文件会带来半写状态）；
///   - 单个条目失败不打断整批；
///   - 已存在内容且未开「覆盖」时返回 Skipped；
///   - 远程/不可写文件返回 Skipped 而非 Failed（能力边界，不是错误）。
/// 已移植：重命名文件、批量改标签、歌词格式转换、匹配歌词（LRCLIB）、匹配封面、匹配元数据；
/// ReplayGain 与 Android 一样明确跳过。
/// </summary>
public sealed class BatchFileService : IBatchFileService
{
    private readonly CatClawDatabase _db;
    private readonly ITagEditor _tags;
    private readonly ILyricsSearchService _lyricsSearch;
    private readonly IBatchCoverMatcher? _coverMatcher;
    private readonly IBatchMetadataMatcher? _metadataMatcher;
    private readonly ILyricsSettingsStore? _lyricsSettings;
    private readonly ITagSyncService _tagSync;

    /// <summary>
    /// 兼容构造（无在线源）：匹配封面/元数据返回 Skipped，歌词规则用默认值。
    /// 生产由 DI 选择带 <see cref="ILyricsSettingsStore"/>/<see cref="ITagSyncService"/> 的构造（注册后自动升级）。
    /// </summary>
    public BatchFileService(CatClawDatabase db, ITagEditor tags, ILyricsSearchService lyricsSearch)
        : this(db, tags, lyricsSearch, coverMatcher: null, metadataMatcher: null, lyricsSettings: null)
    {
    }

    /// <summary>测试/自定义源：直接注入两个匹配执行器（歌词规则用默认值）。</summary>
    public BatchFileService(
        CatClawDatabase db,
        ITagEditor tags,
        ILyricsSearchService lyricsSearch,
        IBatchCoverMatcher? coverMatcher,
        IBatchMetadataMatcher? metadataMatcher)
        : this(db, tags, lyricsSearch, coverMatcher, metadataMatcher, lyricsSettings: null)
    {
    }

    /// <summary>测试/自定义源 + 歌词规则设置。</summary>
    public BatchFileService(
        CatClawDatabase db,
        ITagEditor tags,
        ILyricsSearchService lyricsSearch,
        IBatchCoverMatcher? coverMatcher,
        IBatchMetadataMatcher? metadataMatcher,
        ILyricsSettingsStore? lyricsSettings)
        : this(db, tags, lyricsSearch, coverMatcher, metadataMatcher, lyricsSettings, tagSync: null)
    {
    }

    /// <summary>测试/自定义源 + 歌词规则设置 + 曲库同步（不传则内部用默认 <see cref="TagSyncService"/>）。</summary>
    public BatchFileService(
        CatClawDatabase db,
        ITagEditor tags,
        ILyricsSearchService lyricsSearch,
        IBatchCoverMatcher? coverMatcher,
        IBatchMetadataMatcher? metadataMatcher,
        ILyricsSettingsStore? lyricsSettings,
        ITagSyncService? tagSync)
    {
        _db = db;
        _tags = tags;
        _lyricsSearch = lyricsSearch;
        _coverMatcher = coverMatcher;
        _metadataMatcher = metadataMatcher;
        _lyricsSettings = lyricsSettings;
        _tagSync = tagSync ?? new TagSyncService(db);
    }

    /// <summary>
    /// 生产构造：内部装配插件封面/元数据源（插件优先、网易云兜底封面）、HTTP 下载与内嵌封面写入。
    /// 参数全部是 CompositionRoot 已注册的服务，因此 DI 无需额外改注册即可选中这个构造。
    /// </summary>
    public BatchFileService(
        CatClawDatabase db,
        ITagEditor tags,
        ILyricsSearchService lyricsSearch,
        IPluginRuntime pluginRuntime,
        INeteaseService netease,
        IAppPaths paths)
        : this(db, tags, lyricsSearch, coverMatcher: null, metadataMatcher: null, lyricsSettings: null)
    {
        var search = new PluginCoverSearchService(pluginRuntime, netease);
        _coverMatcher = new BatchCoverService(
            db,
            paths,
            tags,
            search,
            new HttpCoverDownloader(),
            new TagLibEmbeddedCoverWriter());
        _metadataMatcher = new BatchMetadataService(tags, search, _tagSync);
    }

    /// <summary>
    /// 生产构造（歌词规则版）：多一个 <see cref="ILyricsSettingsStore"/>，
    /// lead 在 CompositionRoot 注册该单例后 DI 会自动改选这个构造；
    /// 未注册时仍回落到上一个构造（默认规则），应用不会因缺注册而启动失败。
    /// </summary>
    public BatchFileService(
        CatClawDatabase db,
        ITagEditor tags,
        ILyricsSearchService lyricsSearch,
        IPluginRuntime pluginRuntime,
        INeteaseService netease,
        IAppPaths paths,
        ILyricsSettingsStore lyricsSettings)
        : this(db, tags, lyricsSearch, coverMatcher: null, metadataMatcher: null, lyricsSettings: lyricsSettings)
    {
        var search = new PluginCoverSearchService(pluginRuntime, netease);
        _coverMatcher = new BatchCoverService(
            db,
            paths,
            tags,
            search,
            new HttpCoverDownloader(),
            new TagLibEmbeddedCoverWriter());
        _metadataMatcher = new BatchMetadataService(tags, search, _tagSync);
    }

    /// <summary>
    /// 生产构造（歌词规则 + 曲库同步版）：lead 在 CompositionRoot 注册
    /// <see cref="ILyricsSettingsStore"/> 与 <see cref="ITagSyncService"/> 后 DI 选这个；
    /// 两者都未注册时逐级回落到上面的构造，应用不会启动失败。
    /// </summary>
    public BatchFileService(
        CatClawDatabase db,
        ITagEditor tags,
        ILyricsSearchService lyricsSearch,
        IPluginRuntime pluginRuntime,
        INeteaseService netease,
        IAppPaths paths,
        ILyricsSettingsStore lyricsSettings,
        ITagSyncService tagSync)
        : this(
            db,
            tags,
            lyricsSearch,
            coverMatcher: null,
            metadataMatcher: null,
            lyricsSettings: lyricsSettings,
            tagSync: tagSync)
    {
        var search = new PluginCoverSearchService(pluginRuntime, netease);
        _coverMatcher = new BatchCoverService(
            db,
            paths,
            tags,
            search,
            new HttpCoverDownloader(),
            new TagLibEmbeddedCoverWriter());
        _metadataMatcher = new BatchMetadataService(tags, search, _tagSync);
    }

    public async Task<IReadOnlyList<BatchItemResult>> RunAsync(
        BatchOperationKind operation,
        IReadOnlyList<BatchItemRequest> requests,
        BatchOptions options,
        IProgress<BatchProgress>? progress = null,
        CancellationToken ct = default)
    {
        var results = new List<BatchItemResult>(requests.Count);
        for (int i = 0; i < requests.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            BatchItemRequest item = requests[i];
            progress?.Report(new BatchProgress(i, requests.Count, item.Title));
            BatchItemResult result;
            try
            {
                result = operation switch
                {
                    BatchOperationKind.RenameFiles => RenameOne(item, options),
                    BatchOperationKind.EditTags => await EditTagsOneAsync(item, options, ct).ConfigureAwait(false),
                    BatchOperationKind.LyricsFormat => await LyricsFormatOneAsync(item, options, ct).ConfigureAwait(false),
                    BatchOperationKind.MatchLyrics => await MatchLyricsOneAsync(item, options, ct).ConfigureAwait(false),
                    BatchOperationKind.MatchCover => _coverMatcher is null
                        ? Skipped(item, "在线封面源未接入")
                        : await _coverMatcher.MatchAsync(item, options, ct).ConfigureAwait(false),
                    BatchOperationKind.MatchMetadata => _metadataMatcher is null
                        ? Skipped(item, "在线元数据源未接入")
                        : await _metadataMatcher.MatchAsync(item, options, ct).ConfigureAwait(false),
                    BatchOperationKind.ReplayGain
                        => Skipped(item, "未移植 ReplayGain 分析（需要 ffmpeg + ebur128）"),
                    _ => Skipped(item, "未知操作"),
                };
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                // 兜底：一首歌炸掉不能带崩整批（与 Android BatchRunner 的 catch Throwable 一致）
                result = Failed(item, $"{ex.GetType().Name}: {ex.Message}");
            }
            results.Add(result);
        }
        progress?.Report(new BatchProgress(requests.Count, requests.Count, "完成"));
        return results;
    }

    // ─────────────────────────── 1. 简单结果构造 ───────────────────────────

    private static BatchItemResult Skipped(BatchItemRequest item, string reason)
        => new(item.SongId, item.Title, BatchItemOutcome.Skipped, reason);

    private static BatchItemResult Failed(BatchItemRequest item, string message)
        => new(item.SongId, item.Title, BatchItemOutcome.Failed, message);

    private static BatchItemResult Success(BatchItemRequest item, string message)
        => new(item.SongId, item.Title, BatchItemOutcome.Success, message);

    // ─────────────────────────── 2. 重命名文件 ───────────────────────────

    private BatchItemResult RenameOne(BatchItemRequest item, BatchOptions options)
    {
        if (IsUnwritablePath(item.FilePath))
            return Skipped(item, "远程曲目不支持重命名");
        try
        {
            var source = new FileInfo(item.FilePath);
            if (!source.Exists) return Failed(item, "文件不存在");

            string baseName = BatchPlaceholders.SanitizeFileName(
                BatchPlaceholders.Expand(options.RenamePattern, item));
            if (baseName.Length == 0) return Failed(item, "模板生成空文件名");

            string targetPath = Path.Combine(source.DirectoryName ?? "", baseName + source.Extension);
            if (string.Equals(targetPath, source.FullName, StringComparison.OrdinalIgnoreCase))
                return Skipped(item, "文件名已符合模板");
            if (File.Exists(targetPath))
            {
                if (!options.Overwrite) return Failed(item, $"目标已存在：{Path.GetFileName(targetPath)}");
                File.Delete(targetPath);
            }

            File.Move(source.FullName, targetPath);
            UpdateSongFilePath(item.SongId, targetPath);
            return Success(item, $"→ {Path.GetFileName(targetPath)}");
        }
        catch (Exception ex)
        {
            return Failed(item, ex.Message);
        }
    }

    // ─────────────────────────── 3. 批量改标签 ───────────────────────────

    private async Task<BatchItemResult> EditTagsOneAsync(
        BatchItemRequest item, BatchOptions options, CancellationToken ct)
    {
        if (IsUnwritablePath(item.FilePath)) return Skipped(item, "远程曲目不支持写标签");
        if (options.SetFields.Count == 0 && options.ClearFields.Count == 0)
            return Failed(item, "没有要改的字段");

        TagReadResult read = await _tags.ReadAsync(item.FilePath, ct).ConfigureAwait(false);
        if (!read.Ok) return Failed(item, read.Message);

        EditableTags edited = BatchTagEdits.Apply(read.Tags, options, item);
        TagEditResult write = await _tags.WriteAsync(item.FilePath, edited, options.OnlyFillMissing, ct)
            .ConfigureAwait(false);
        switch (write.Outcome)
        {
            case TagEditOutcome.Skipped:
                return Skipped(item, write.Message);
            case TagEditOutcome.Failed:
                return Failed(item, write.Message);
        }

        await _tagSync.SyncAsync(item.SongId, edited, ct).ConfigureAwait(false);
        return Success(item, write.Message);
    }

    // ─────────────────────────── 4. 歌词格式转换 ───────────────────────────

    private async Task<BatchItemResult> LyricsFormatOneAsync(
        BatchItemRequest item, BatchOptions options, CancellationToken ct)
    {
        if (IsUnwritablePath(item.FilePath)) return Skipped(item, "远程曲目不支持写盘");

        (LyricsDocument? lyrics, string source) = await LoadCurrentLyricsAsync(item, ct).ConfigureAwait(false);
        if (lyrics is null) return Skipped(item, "没有内嵌或侧车歌词");
        if (lyrics.Lines.Count == 0) return Failed(item, "已有歌词无法解析");

        // 写回前先套用户清洗规则（与写词/预览同一函数 LyricsRuleEngine.ApplyTo）。
        LyricsDocument cleaned = await ApplyLyricsRulesAsync(lyrics, ct).ConfigureAwait(false);
        string text = LyricsEncoder.Encode(cleaned, options.LyricsFormat);
        if (string.IsNullOrWhiteSpace(text)) return Failed(item, "转换结果为空");

        string? existing = await _tags.ReadEmbeddedLyricsAsync(item.FilePath, ct).ConfigureAwait(false);
        if (string.Equals(existing?.Trim(), text.Trim(), StringComparison.Ordinal))
            return Skipped(item, "已是目标格式");

        TagEditResult written = await _tags.WriteEmbeddedLyricsAsync(item.FilePath, text, ct).ConfigureAwait(false);
        if (written.Outcome == TagEditOutcome.Failed) return Failed(item, written.Message);

        // 同步侧车与 DB 缓存：播放页优先读侧车/内嵌，两条路都要看到新格式。
        SyncLyricsSidecar(item.SongId, text);
        UpsertLyricsContent(item.SongId, text);
        return Success(item, $"转为 {LyricsFormatCatalog.Label(options.LyricsFormat)}（来自{source}）");
    }

    private async Task<(LyricsDocument? Lyrics, string Source)> LoadCurrentLyricsAsync(
        BatchItemRequest item, CancellationToken ct)
    {
        string? embedded = await _tags.ReadEmbeddedLyricsAsync(item.FilePath, ct).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(embedded))
        {
            LyricsDocument? parsed = LyricsEncoding.ParseContent(embedded);
            if (parsed is not null) return (parsed, "内嵌歌词");
        }

        foreach (string candidate in LyricsFileLocator.Candidates(item.FilePath))
        {
            if (!File.Exists(candidate)) continue;
            try
            {
                byte[] bytes = await File.ReadAllBytesAsync(candidate, ct).ConfigureAwait(false);
                if (LyricsFileLocator.IsBinaryLyrics(candidate))
                {
                    string ext = Path.GetExtension(candidate).ToLowerInvariant();
                    LyricsDocument? binary = ext == ".krc" ? KrcParser.Parse(bytes) : KrcParser.ParseQrc(bytes);
                    if (binary is not null) return (binary, "侧车歌词");
                    continue;
                }
                string? text = LyricsEncoding.Decode(bytes);
                LyricsDocument? parsed = LyricsEncoding.ParseContent(text);
                if (parsed is not null) return (parsed, "侧车歌词");
            }
            catch (IOException)
            {
                // 侧车读失败继续试下一个候选
            }
        }

        string? dbContent = LoadLyricsContent(item.SongId);
        if (!string.IsNullOrWhiteSpace(dbContent))
        {
            LyricsDocument? parsed = LyricsEncoding.ParseContent(dbContent);
            if (parsed is not null) return (parsed, "曲库缓存");
        }
        return (null, "");
    }

    // ─────────────────────────── 5. 匹配歌词（LRCLIB） ───────────────────────────

    private async Task<BatchItemResult> MatchLyricsOneAsync(
        BatchItemRequest item, BatchOptions options, CancellationToken ct)
    {
        if (IsUnwritablePath(item.FilePath)) return Skipped(item, "远程曲目不支持写盘");

        if (!options.Overwrite)
        {
            string? existing = await _tags.ReadEmbeddedLyricsAsync(item.FilePath, ct).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(existing)) return Skipped(item, "已有内嵌歌词");
        }

        var target = new LyricsSearchTarget(
            item.Title,
            item.Artist,
            item.Album,
            item.DurationSeconds > 0 ? item.DurationSeconds * 1000L : 0L);
        LyricsSearchCandidate? candidate = await _lyricsSearch.AutoMatchAsync(target, ct).ConfigureAwait(false);
        if (candidate is null || !candidate.HasContent)
        {
            string reason = _lyricsSearch.LastError ?? "";
            return Failed(item, string.IsNullOrWhiteSpace(reason)
                ? "没找到匹配歌词"
                : $"没找到匹配歌词（{reason}）");
        }

        LyricsDocument? parsed = LyricsEncoding.ParseContent(candidate.LyricsText);
        if (parsed is null) return Failed(item, "候选无法解析成歌词");
        // 与「歌词格式转换」走同一个规则入口：预览/写回不一致是 Android 修过的坑。
        LyricsDocument cleaned = await ApplyLyricsRulesAsync(parsed, ct).ConfigureAwait(false);
        string text = LyricsEncoder.Encode(cleaned, options.LyricsFormat);
        if (string.IsNullOrWhiteSpace(text)) return Failed(item, "转换结果为空");

        TagEditResult written = await _tags.WriteEmbeddedLyricsAsync(item.FilePath, text, ct).ConfigureAwait(false);
        if (written.Outcome == TagEditOutcome.Failed) return Failed(item, written.Message);

        SyncLyricsSidecar(item.SongId, text);
        UpsertLyricsContent(item.SongId, text);
        return Success(item, $"来自 {candidate.SourceName}（{LyricsFormatCatalog.Label(options.LyricsFormat)}）");
    }

    /// <summary>
    /// 把用户的歌词规则设置套到解析结果上（字符映射 → 艺人拆分 → 清洗）。
    /// 「歌词格式转换」与「匹配歌词」都走这里，保证同一个函数、同一份设置；
    /// 设置未注册/读失败时原样返回，不让设置问题中断整批。
    /// </summary>
    private async Task<LyricsDocument> ApplyLyricsRulesAsync(LyricsDocument lyrics, CancellationToken ct)
    {
        if (_lyricsSettings is null) return lyrics;
        try
        {
            LyricsSettings settings = await _lyricsSettings.GetAsync(ct).ConfigureAwait(false);
            return LyricsRuleEngine.ApplyTo(lyrics, settings);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return lyrics;
        }
    }

    // ─────────────────────────── 曲库同步 ───────────────────────────

    private void UpdateSongFilePath(int songId, string path)
    {
        Execute(SqlUpdateFilePath, cmd =>
        {
            cmd.Parameters.AddWithValue("$path", path);
            cmd.Parameters.AddWithValue("$now", NowSeconds());
            cmd.Parameters.AddWithValue("$id", songId);
        });
    }

    private void SyncLyricsSidecar(int songId, string text)
    {
        try
        {
            string? path = LoadLyricsPath(songId);
            if (string.IsNullOrWhiteSpace(path)) return;
            string extension = Path.GetExtension(path).ToLowerInvariant();
            // 侧车是二进制格式时不覆盖，改写同名 .lrc 并更新曲库路径。
            if (extension is not (".lrc" or ".ttml" or ".xml"))
            {
                path = Path.ChangeExtension(path, ".lrc");
                UpdateSongLyricsPath(songId, path);
            }
            string? directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            File.WriteAllText(path, text);
        }
        catch
        {
            // 侧车写失败不阻断内嵌写入；DB 缓存仍然可用。
        }
    }

    private void UpdateSongLyricsPath(int songId, string path)
    {
        Execute("UPDATE Songs SET LyricsPath = $path, DateModified = $now WHERE Id = $id", cmd =>
        {
            cmd.Parameters.AddWithValue("$path", path);
            cmd.Parameters.AddWithValue("$now", NowSeconds());
            cmd.Parameters.AddWithValue("$id", songId);
        });
    }

    private void UpsertLyricsContent(int songId, string content)
    {
        Execute("""
            INSERT INTO Lyrics(SongId, LrcPath, Content) VALUES($id, NULL, $content)
            ON CONFLICT(SongId) DO UPDATE SET Content = $content
            """, cmd =>
        {
            cmd.Parameters.AddWithValue("$id", songId);
            cmd.Parameters.AddWithValue("$content", content);
        });
    }

    private string? LoadLyricsPath(int songId)
    {
        try
        {
            _db.EnsureInitializedAsync().GetAwaiter().GetResult();
            using var connection = _db.Open();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = "SELECT LyricsPath FROM Songs WHERE Id = $id";
            cmd.Parameters.AddWithValue("$id", songId);
            object? value = cmd.ExecuteScalar();
            return value is null or DBNull ? null : Convert.ToString(value);
        }
        catch
        {
            return null;
        }
    }

    private string? LoadLyricsContent(int songId)
    {
        try
        {
            _db.EnsureInitializedAsync().GetAwaiter().GetResult();
            using var connection = _db.Open();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = "SELECT Content FROM Lyrics WHERE SongId = $id";
            cmd.Parameters.AddWithValue("$id", songId);
            object? value = cmd.ExecuteScalar();
            return value is null or DBNull ? null : Convert.ToString(value);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>执行一条写语句；失败静默（文件已写好，曲库下次扫描会修正）。</summary>
    private void Execute(string sql, Action<Microsoft.Data.Sqlite.SqliteCommand> bind)
    {
        try
        {
            _db.EnsureInitializedAsync().GetAwaiter().GetResult();
            using var connection = _db.Open();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = sql;
            bind(cmd);
            cmd.ExecuteNonQuery();
        }
        catch
        {
            // 曲库同步失败不阻断文件侧操作。
        }
    }

    private const string SqlUpdateFilePath =
        "UPDATE Songs SET FilePath = $path, DateModified = $now WHERE Id = $id";

    private static bool IsUnwritablePath(string path)
        => string.IsNullOrWhiteSpace(path) ||
           path.StartsWith("http", StringComparison.OrdinalIgnoreCase) ||
           path.StartsWith("smb", StringComparison.OrdinalIgnoreCase) ||
           path.StartsWith(@"\\", StringComparison.Ordinal);

    private static long NowSeconds() => DateTimeOffset.UtcNow.ToUnixTimeSeconds();
}
