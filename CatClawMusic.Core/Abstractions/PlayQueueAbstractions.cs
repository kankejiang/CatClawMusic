using CatClawMusic.Core.Models;
using CatClawMusic.Core.Playback;

namespace CatClawMusic.Core.Abstractions;

/// <summary>
/// 播放队列持久化（对齐 Android 用 MediaSession/队列快照恢复的行为）：把「队列 + 当前索引 + 播放模式」
/// 编码进应用设置，桌面重启后可恢复队列；**不保存播放进度**（下一轮由启动壳决定是否暂停态恢复）。
///
/// 实现约束（Data 层）：
/// - 保存时读当前 AppSettings → 只改队列快照字段 → 写回，不覆盖其它设置；
/// - 上限 500 首 / 256KB，超限截断（保留靠前歌曲并夹紧索引）；
/// - 坏数据/空串解码失败返回 null，绝不抛；
/// - 队列变化采用 2 秒防抖（连续切换只落最后一次），<see cref="FlushAsync"/> 可强制立即落盘。
/// </summary>
public interface IPlayQueuePersistenceService
{
    /// <summary>
    /// 请求保存队列快照（防抖，立即返回；实际写入稍后由后台完成）。
    /// 空队列等价于清空快照。
    /// </summary>
    Task SaveAsync(
        IReadOnlyList<Song> queue,
        int currentIndex,
        PlayMode mode,
        CancellationToken ct = default);

    /// <summary>
    /// 读取并解码快照；没有快照/空串/坏数据/解码为空 都返回 null。
    /// 返回的索引已夹紧到 0..Count-1，播放模式非法时回落到 <see cref="PlayMode.ListRepeat"/>。
    /// </summary>
    Task<PlayQueue.PlayQueueSnapshot?> LoadAsync(CancellationToken ct = default);

    /// <summary>清空快照（只改队列快照字段，其它设置保留），并取消尚未落盘的防抖写入。</summary>
    Task ClearAsync(CancellationToken ct = default);

    /// <summary>立即落盘尚未写入的最新快照（测试/应用退出前调用）；没有待写内容时直接返回。</summary>
    Task FlushAsync(CancellationToken ct = default);
}
