using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Batch;
using CatClawMusic.Core.Lyrics;
using CatClawMusic.Data.Db;
using CatClawMusic.Data.Library;
using CatClawMusic.Data.Plugins;

namespace CatClawMusic.Data.Batch;

/// <summary>批量「匹配元数据」执行器接口（BatchFileService 只依赖它，测试可注入假实现）。</summary>
public interface IBatchMetadataMatcher
{
    Task<BatchItemResult> MatchAsync(
        BatchItemRequest item,
        BatchOptions options,
        CancellationToken ct = default);
}

/// <summary>
/// 批量「匹配元数据」，逐条对齐 Android <c>BatchProcessors.MatchMetadataProcessor</c>：
/// <list type="number">
/// <item>用插件 <c>search</c> 命中，经 <see cref="LyricoSongMatcher.PickBest"/> 挑最优（标题/艺人/时长三级）；</item>
/// <item>读当前标签，按 <see cref="BatchMetadataMerge"/> 三条规则合并（候选空保持原值 /
///   onlyFillMissing 且原值非空保持原值 / 否则用候选）；</item>
/// <item>只回写 title/artist/album；其余字段保持原值；</item>
/// <item>无变化 → Skipped「元数据已完整」；写成功 → Success「补全 TITLE, ARTIST」并同步曲库行。</item>
/// </list>
/// 远程曲目/不可写路径 Skipped；命中不到/读写失败 Failed。
/// </summary>
public sealed class BatchMetadataService : IBatchMetadataMatcher
{
    private readonly ITagEditor _tags;
    private readonly IPluginSongSearch _songSearch;
    private readonly ITagSyncService _tagSync;

    /// <summary>旧签名保留（测试/调用方只给数据库）：内部用默认 <see cref="TagSyncService"/>。</summary>
    public BatchMetadataService(ITagEditor tags, IPluginSongSearch songSearch, CatClawDatabase db)
        : this(tags, songSearch, new TagSyncService(db))
    {
    }

    public BatchMetadataService(ITagEditor tags, IPluginSongSearch songSearch, ITagSyncService tagSync)
    {
        _tags = tags ?? throw new ArgumentNullException(nameof(tags));
        _songSearch = songSearch ?? throw new ArgumentNullException(nameof(songSearch));
        _tagSync = tagSync ?? throw new ArgumentNullException(nameof(tagSync));
    }

    public async Task<BatchItemResult> MatchAsync(
        BatchItemRequest item,
        BatchOptions options,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(options);

        if (IsUnwritablePath(item.FilePath)) return Skipped(item, "远程曲目不支持写标签");

        var target = new LyricsSearchTarget(
            item.Title,
            item.Artist,
            item.Album,
            item.DurationSeconds > 0 ? item.DurationSeconds * 1000L : 0L);
        IReadOnlyList<LyricoSongHit> hits = await _songSearch.SearchAsync(target, ct).ConfigureAwait(false);
        LyricoSongHit? best = LyricoSongMatcher.PickBest(target, hits);
        if (best is null) return Failed(item, "没找到匹配的元数据");

        TagReadResult read = await _tags.ReadAsync(item.FilePath, ct).ConfigureAwait(false);
        if (!read.Ok) return Failed(item, read.Message);

        var candidate = new EditableTags
        {
            Title = best.Title,
            Artist = best.Artist,
            Album = best.Album,
        };
        EditableTags merged = BatchMetadataMerge.Merge(read.Tags, candidate, options.OnlyFillMissing);
        IReadOnlyList<string> changed = BatchMetadataMerge.ChangedFields(read.Tags, merged);
        if (changed.Count == 0) return Skipped(item, BatchMetadataMerge.CompleteMessage);

        TagEditResult write = await _tags
            .WriteAsync(item.FilePath, merged, onlyFillMissing: false, ct)
            .ConfigureAwait(false);
        switch (write.Outcome)
        {
            case TagEditOutcome.Failed:
                return Failed(item, write.Message);
            case TagEditOutcome.Skipped:
                return Skipped(item, write.Message);
        }

        await _tagSync.SyncAsync(item.SongId, merged, ct).ConfigureAwait(false);
        return Success(item, "补全 " + string.Join(", ", changed));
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
