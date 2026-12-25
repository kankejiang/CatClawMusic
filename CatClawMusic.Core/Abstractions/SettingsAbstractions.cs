using CatClawMusic.Core.Settings;

namespace CatClawMusic.Core.Abstractions;

/// <summary>设置读取/保存。实现放 Data（JSON 文件）；ViewModel 只见接口。</summary>
public interface ISettingsStore
{
    Task<AppSettings> LoadAsync(CancellationToken ct = default);
    Task SaveAsync(AppSettings settings, CancellationToken ct = default);
}

/// <summary>
/// 主窗口上次关闭时的尺寸。<see cref="Load"/> 与 <see cref="Save"/> 都是同步的：
/// 窗口构造时要立刻拿到已有尺寸（异步读会先按默认尺寸显示再跳一下），
/// 关闭时也要在进程退出前写完。
/// </summary>
public interface IWindowStateStore
{
    WindowPlacement? Load();
    void Save(WindowPlacement placement);
}
