namespace CatClawMusic.Core.Abstractions;

/// <summary>曲库同步结果。失败不抛异常，调用方（写盘路径）据此只记日志、不回滚文件写入。</summary>
public sealed record TagSyncResult(bool Ok, bool Changed, string Message)
{
    public static TagSyncResult Success(bool changed, string message) => new(true, changed, message);

    public static TagSyncResult Skipped(string reason) => new(false, false, reason);

    public static TagSyncResult Failed(string message) => new(false, false, message);
}

/// <summary>
/// 标签写盘成功后，把 <see cref="EditableTags"/> 同步回曲库（Songs 行 + 艺人/专辑复用）。
/// 逐项对齐 Android <c>lyrico/write/TagSyncService.kt</c>：
/// 列表/搜索读的是数据库，不回写的话用户改完标题回到列表仍是旧值，必须重新扫描才更新。
///
/// 实现负责吞掉可预期异常并返回失败结果（不向调用方抛）；调用方按需记诊断日志。
/// </summary>
public interface ITagSyncService
{
    /// <summary>
    /// 把标签同步到指定歌曲。远程曲目 / 歌曲不存在 / 同步异常都返回 <c>Ok=false</c>，不抛。
    /// </summary>
    Task<TagSyncResult> SyncAsync(int songId, EditableTags tags, CancellationToken ct = default);
}
