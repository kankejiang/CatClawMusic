using CatClawMusic.Core.Abstractions;
using CatClawMusic.WinUI.Views;

namespace CatClawMusic.WinUI.Services;

/// <summary>桌面歌词窗口生命周期；VM 只调接口，窗口创建/关闭留在 WinUI 层。</summary>
public sealed class DesktopLyricsService : IDesktopLyricsService
{
    private DesktopLyricsWindow? _window;

    public bool IsVisible => _window is not null;

    public void SetEnabled(bool enabled)
    {
        if (enabled) Show();
        else Hide();
    }

    public void Show()
    {
        if (_window is null)
        {
            _window = new DesktopLyricsWindow();
            _window.Closed += (_, _) => _window = null;
        }
        _window.Activate();
    }

    public void Hide()
    {
        var window = _window;
        _window = null;
        window?.Close();
    }

    public void Toggle()
    {
        if (IsVisible) Hide();
        else Show();
    }
}
