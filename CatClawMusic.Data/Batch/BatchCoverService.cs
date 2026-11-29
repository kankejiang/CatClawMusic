using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Batch;
using CatClawMusic.Data.Db;
using CatClawMusic.Data.Plugins;

namespace CatClawMusic.Data.Batch;

/// <summary>批量「匹配封面」执行器接口（BatchFileService 只依赖它，测试可注入假实现）。</summary>
public interface IBatchCoverMatcher
{
    Task<BatchItemResult> MatchAsync(
        BatchItemRequest item,
        BatchOptions options,
        CancellationToken ct = default);
}

/// <summary>
/// 批量「匹配封面」，逐条对齐 Android <c>BatchProcessors.MatchCoverProcessor</c> +
/// <c>CoverWriter</c>：
/// <list type="number">
/// <item>未开「覆盖」且已有内嵌封面 → Skipped「已有内嵌封面」（不做任何网络请求）；</item>
/// <item>从封面源取最高分候选 → 下载（15s/2MB/http(s)）→ 按图片头识别格式；</item>
/// <item>写入内嵌 Front Cover 并回读校验；WAV/AIFF 等写不进的容器、或写入/回读失败，
///   回落为应用内封面（<c>&lt;covers&gt;/song-&lt;id&gt;-&lt;ticks&gt;.&lt;ext&gt;</c>）并回写
///   <c>Songs.CoverArtPath</c>；</item>
/// <item>Windows 没有 Android 的全局封面版本号机制，应用内封面用「带时间戳的新文件名」代替
///   bump：DB 路径一变，界面图片缓存自然失效。</item>
/// </list>
/// 远程曲目 / 不可写路径返回 Skipped（能力边界，不是错误）。
/// </summary>
public sealed class BatchCoverService : IBatchCoverMatcher
{
    private readonly CatClawDatabase _db;
    private readonly IAppPaths _paths;
    private readonly ITagEditor _tags;
    private readonly ICoverSource _coverSource;
    private readonly ICoverDownloader _downloader;
    private readonly IEmbeddedCoverWriter _writer;

    /// <summary>应用内封面文件名前缀（与 Android <c>song-&lt;id&gt;</c> 约定一致，便于人工定位）。</summary>
    public const string AppCoverPrefix = "song-";

    public BatchCoverService(
        CatClawDatabase db,
        IAppPaths paths,
        ITagEditor tags,
        ICoverSource coverSource,
        ICoverDownloader downloader,
        IEmbeddedCoverWriter writer)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _paths = paths ?? throw new ArgumentNullException(nameof(paths));
        _tags = tags ?? throw new ArgumentNullException(nameof(tags));
        _coverSource = coverSource ?? throw new ArgumentNullException(nameof(coverSource));
        _downloader = downloader ?? throw new ArgumentNullException(nameof(downloader));
        _writer = writer ?? throw new ArgumentNullException(nameof(writer));
    }

    public async Task<BatchItemResult> MatchAsync(
        BatchItemRequest item,
        BatchOptions options,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(options);

        if (IsUnwritablePath(item.FilePath)) return Skipped(item, "远程曲目不支持写封面");

        if (!options.Overwrite)
        {
            bool hasEmbedded = await HasEmbeddedPictureAsync(item.FilePath, ct).ConfigureAwait(false);
            if (hasEmbedded) return Skipped(item, "已有内嵌封面");
        }

        var target = new LyricsSearchTarget(
            item.Title,
            item.Artist,
            item.Album,
            item.DurationSeconds > 0 ? item.DurationSeconds * 1000L : 0L);
        IReadOnlyList<CoverCandidate> candidates = await _coverSource.SearchAsync(target, ct).ConfigureAwait(false);
        CoverCandidate? best = candidates.Count > 0 ? candidates[0] : null;
        if (best is null) return Failed(item, "没找到匹配封面");

        byte[]? bytes = await _downloader.DownloadAsync(best.Url, ct).ConfigureAwait(false);
        if (bytes is null || bytes.Length == 0) return Failed(item, "封面下载失败");
        string? mime = CoverCandidateRules.ImageMime(bytes);
        if (mime is null) return Failed(item, "下载内容不是图片");

        CoverEmbedResult embedded = await _writer
            .WriteAsync(item.FilePath, bytes, mime, ct)
            .ConfigureAwait(false);
        int kilobytes = Math.Max(1, bytes.Length / 1024);

        // 不论内嵌是否成功都在应用内落一份并回写 DB：Windows 各封面位只读 Songs.CoverArtPath，
        // 没有 Android 的封面版本号机制；DB 路径直接指向新图是让界面立刻换图的唯一可靠方式。
        string? appCover = TryWriteAppCover(item.SongId, bytes, mime);
        if (appCover is not null)
        {
            if (!BatchSongSync.UpdateCoverPath(_db, item.SongId, appCover))
                return Failed(item, "封面已写入但曲库路径更新失败");
            return embedded.Outcome == CoverEmbedOutcome.Success
                ? Success(item, $"来自 {best.SourceName}（内嵌封面，{kilobytes} KB）")
                : Success(item, $"来自 {best.SourceName}，应用内封面（{kilobytes} KB）");
        }

        // 应用内封面落盘失败：内嵌成功仍算成功；两者都失败才报失败。
        if (embedded.Outcome == CoverEmbedOutcome.Success)
            return Success(item, $"来自 {best.SourceName}（内嵌封面，{kilobytes} KB）");
        return Failed(item, string.IsNullOrWhiteSpace(embedded.Message) ? "封面写入失败" : embedded.Message);
    }

    /// <summary>把图片写成应用内封面；返回落盘绝对路径，失败返回 null。</summary>
    private string? TryWriteAppCover(int songId, byte[] bytes, string mime)
    {
        if (songId <= 0) return null;
        try
        {
            string directory = _paths.CoversDirectory;
            Directory.CreateDirectory(directory);
            string extension = "." + CoverCandidateRules.ExtensionForMime(mime);
            long stamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

            // 同一首歌只留一张：旧路径（含其它扩展名）先清掉，避免目录里堆历史封面。
            foreach (string existing in Directory.EnumerateFiles(directory, AppCoverPrefix + songId + "*"))
            {
                try
                {
                    File.Delete(existing);
                }
                catch (Exception)
                {
                    // 删不掉不影响新图写入
                }
            }

            string target = Path.Combine(directory, $"{AppCoverPrefix}{songId}-{stamp}{extension}");
            string temp = target + ".tmp";
            File.WriteAllBytes(temp, bytes);
            File.Move(temp, target, overwrite: true);
            return target;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private async Task<bool> HasEmbeddedPictureAsync(string filePath, CancellationToken ct)
    {
        try
        {
            return await _tags.HasEmbeddedPictureAsync(filePath, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // 读不到就当没有内嵌封面：让后续写入路径去尝试并给出真实失败原因。
            return false;
        }
    }

    private static bool IsUnwritablePath(string path) =>
        string.IsNullOrWhiteSpace(path) ||
        path.StartsWith("http", StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith("smb", StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith(@"\\", StringComparison.Ordinal);

    private static BatchItemResult Skipped(BatchItemRequest item, string reason)
        => new(item.SongId, item.Title, BatchItemOutcome.Skipped, reason);

    private static BatchItemResult Failed(BatchItemRequest item, string message)
        => new(item.SongId, item.Title, BatchItemOutcome.Failed, message);

    private static BatchItemResult Success(BatchItemRequest item, string message)
        => new(item.SongId, item.Title, BatchItemOutcome.Success, message);
}
