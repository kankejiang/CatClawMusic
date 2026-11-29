namespace CatClawMusic.Core.Abstractions;

/// <summary>桌面歌词窗口的控制入口。窗口本身属于 WinUI，VM 只通过这个接口开关。</summary>
public interface IDesktopLyricsService
{
    bool IsVisible { get; }

    /// <summary>按用户设置打开/关闭；关闭时保留窗口实例，下次直接恢复。</summary>
    void SetEnabled(bool enabled);
    void Show();
    void Hide();
    void Toggle();
}
