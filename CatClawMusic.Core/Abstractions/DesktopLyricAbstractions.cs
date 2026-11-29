using CatClawMusic.Core.Lyrics;

namespace CatClawMusic.Core.Abstractions;

/// <summary>
/// 桌面歌词设置的读写（AppSettings 里桌面歌词字段的强类型视图）。
/// 语义与 <see cref="ILyricsSettingsStore"/> 一致：内存缓存、保存立即生效（无需重启）、
/// 读取时经 <see cref="DesktopLyricSettings.Normalize"/> 钳位、坏配置回退默认。
/// <see cref="DesktopLyricSettings"/> 本身即快照，无需额外 Snapshot 类型。
/// </summary>
public interface IDesktopLyricSettingsStore
{
    /// <summary>读取当前桌面歌词设置（已 Normalize：字号/透明度/位置/颜色/行模式都在合法范围）。</summary>
    Task<DesktopLyricSettings> GetAsync(CancellationToken ct = default);

    /// <summary>整份保存（写入前先 Normalize）并落盘；完成后内存缓存立即生效，UI 下次读取即新值。</summary>
    Task SaveAsync(DesktopLyricSettings settings, CancellationToken ct = default);

    /// <summary>恢复默认设置（AppSettings 默认值，字号沿用旧默认 30）并落盘。</summary>
    Task ResetAsync(CancellationToken ct = default);

    /// <summary>保存/重置成功后触发（可能在任意线程，UI 需自行切线程）。</summary>
    event EventHandler<DesktopLyricSettings>? Changed;
}
