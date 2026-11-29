namespace CatClawMusic.Core.Abstractions;

/// <summary>
/// 可编辑标签字段集合，逐项对齐 Android <c>lyrico/write/TagEditor.kt</c> 的 <c>EditableTags</c>。
/// 只收「用户真的会改」的字段：码率/采样率/时长由文件决定，不给编辑入口。
/// </summary>
public sealed record EditableTags
{
    public string Title { get; init; } = "";
    public string Artist { get; init; } = "";
    public string Album { get; init; } = "";
    public string AlbumArtist { get; init; } = "";
    public string Genre { get; init; } = "";

    /// <summary>发行日期/年份；字符串以兼容 <c>2026</c> 与 <c>2026-09-24</c> 两种写法。</summary>
    public string Date { get; init; } = "";

    public string TrackNumber { get; init; } = "";
    public string DiscNumber { get; init; } = "";
    public string Composer { get; init; } = "";
    public string Lyricist { get; init; } = "";
    public string Comment { get; init; } = "";

    public bool IsEmpty => this == new EditableTags();
}

public enum TagEditOutcome
{
    Success,
    Skipped,
    Failed,
}

/// <summary>标签写入结论；<see cref="Changed"/> 是实际变化的字段 key（TITLE/ARTIST/…）。</summary>
public sealed record TagEditResult(TagEditOutcome Outcome, string Message, IReadOnlyList<string> Changed)
{
    public bool Ok => Outcome == TagEditOutcome.Success;

    public static TagEditResult Success(string message, IReadOnlyList<string>? changed = null)
        => new(TagEditOutcome.Success, message, changed ?? Array.Empty<string>());

    public static TagEditResult Skipped(string reason)
        => new(TagEditOutcome.Skipped, reason, Array.Empty<string>());

    public static TagEditResult Failed(string message)
        => new(TagEditOutcome.Failed, message, Array.Empty<string>());
}

public sealed record TagReadResult(bool Ok, EditableTags Tags, string Message)
{
    public static TagReadResult Success(EditableTags tags) => new(true, tags, "");
    public static TagReadResult Failed(string message) => new(false, new EditableTags(), message);
}

/// <summary>
/// 音频文件标签的读写抽象。实现放 Data（TagLibSharp）；
/// 批量改标签、歌词格式转换、歌曲工具页共用。
/// 实现负责吞掉可预期异常并返回失败结果（不向 UI 抛）。
/// </summary>
public interface ITagEditor
{
    Task<TagReadResult> ReadAsync(string filePath, CancellationToken ct = default);

    /// <summary>
    /// 写入标签：实现内部先读当前值、只写有变化的字段并回读校验
    /// （对齐 Android TagEditor.write 的 diff + read-back）。
    /// <paramref name="onlyFillMissing"/> 为 true 时只补空字段，不覆盖已有值。
    /// </summary>
    Task<TagEditResult> WriteAsync(
        string filePath, EditableTags edited, bool onlyFillMissing = false, CancellationToken ct = default);

    Task<string?> ReadEmbeddedLyricsAsync(string filePath, CancellationToken ct = default);

    /// <summary>把歌词文本写进内嵌标签并回读校验；安全写入（临时副本 + 原子替换）。</summary>
    Task<TagEditResult> WriteEmbeddedLyricsAsync(string filePath, string lyricsText, CancellationToken ct = default);

    Task<bool> HasEmbeddedPictureAsync(string filePath, CancellationToken ct = default);
}
