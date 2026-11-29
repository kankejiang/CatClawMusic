using CatClawMusic.Core.Lyrics;

namespace CatClawMusic.Core.Abstractions;

/// <summary>批量操作类型，逐项对齐 Android <c>lyrico/batch/BatchModels.kt</c> 的 7 个 processor。</summary>
public enum BatchOperationKind
{
    MatchLyrics,
    MatchCover,
    MatchMetadata,
    EditTags,
    LyricsFormat,
    RenameFiles,

    /// <summary>需要 ReplayGain 扫描（ffmpeg + ebur128），桌面端与 Android 一样明确跳过而非静默失败。</summary>
    ReplayGain,
}

/// <summary>操作 key（持久化用）与中文标签。</summary>
public static class BatchOperations
{
    public static string Key(BatchOperationKind operation) => operation switch
    {
        BatchOperationKind.MatchLyrics => "matchLyrics",
        BatchOperationKind.MatchCover => "matchCover",
        BatchOperationKind.MatchMetadata => "matchMetadata",
        BatchOperationKind.EditTags => "editTags",
        BatchOperationKind.LyricsFormat => "lyricsFormat",
        BatchOperationKind.RenameFiles => "renameFiles",
        BatchOperationKind.ReplayGain => "replayGain",
        _ => "renameFiles",
    };

    public static string Label(BatchOperationKind operation) => operation switch
    {
        BatchOperationKind.MatchLyrics => "匹配歌词",
        BatchOperationKind.MatchCover => "匹配封面",
        BatchOperationKind.MatchMetadata => "匹配元数据",
        BatchOperationKind.EditTags => "批量改标签",
        BatchOperationKind.LyricsFormat => "歌词格式转换",
        BatchOperationKind.RenameFiles => "重命名文件",
        BatchOperationKind.ReplayGain => "ReplayGain",
        _ => "重命名文件",
    };

    public static bool TryParse(string? key, out BatchOperationKind operation)
    {
        foreach (BatchOperationKind candidate in Enum.GetValues<BatchOperationKind>())
        {
            if (Key(candidate).Equals(key?.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                operation = candidate;
                return true;
            }
        }
        operation = BatchOperationKind.RenameFiles;
        return false;
    }
}

public enum BatchItemOutcome
{
    Success,
    Skipped,
    Failed,
}

/// <summary>一条待处理曲目（曲库行快照）。</summary>
public sealed record BatchItemRequest(
    int SongId,
    string Title,
    string Artist,
    string Album,
    int TrackNumber,
    int Year,
    string FilePath,
    int DurationSeconds = 0);

public sealed record BatchItemResult(
    int SongId,
    string SongTitle,
    BatchItemOutcome Outcome,
    string Message);

public sealed record BatchProgress(int Done, int Total, string CurrentTitle);

/// <summary>
/// 批量任务参数。对齐 Android <c>BatchOptions</c>：7 种操作参数差异太大，
/// 统一放一个选项对象，各处理器只读自己关心的字段。
/// </summary>
public sealed record BatchOptions
{
    /// <summary>已有歌词/封面时是否覆盖。</summary>
    public bool Overwrite { get; init; }

    /// <summary>目标歌词格式（歌词格式转换 / 匹配歌词写回时使用）。</summary>
    public LyricsExportFormat LyricsFormat { get; init; } = LyricsExportFormat.Plain;

    /// <summary>重命名模板，占位符：{artist} {title} {album} {track} {year}。</summary>
    public string RenamePattern { get; init; } = "{artist} - {title}";

    /// <summary>批量改标签：要设置的字段（key → value，value 支持占位符）。</summary>
    public IReadOnlyDictionary<string, string> SetFields { get; init; } = new Dictionary<string, string>();

    /// <summary>批量改标签：要清空的字段（key 同 <see cref="SetFields"/>）。</summary>
    public IReadOnlyList<string> ClearFields { get; init; } = Array.Empty<string>();

    /// <summary>匹配元数据时只补空字段（默认 true，避免覆盖用户已整理的信息）。</summary>
    public bool OnlyFillMissing { get; init; } = true;
}

public interface IBatchFileService
{
    /// <summary>
    /// 执行一批操作。实现串行处理（与 Android BatchRunner 一致：并发写同一文件会带来半写状态）。
    /// 单个条目失败不打断整批；远程/不可写文件返回 Skipped 而非 Failed。
    /// </summary>
    Task<IReadOnlyList<BatchItemResult>> RunAsync(
        BatchOperationKind operation,
        IReadOnlyList<BatchItemRequest> requests,
        BatchOptions options,
        IProgress<BatchProgress>? progress = null,
        CancellationToken ct = default);
}
