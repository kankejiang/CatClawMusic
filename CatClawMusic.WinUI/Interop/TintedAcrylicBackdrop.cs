using Microsoft.UI.Composition;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace CatClawMusic.WinUI.Interop;

/// <summary>
/// 可调 Tint / 透明度的桌面亚克力背景。
/// 默认 DesktopAcrylicBackdrop 的浅色 Tint 太重，壁纸颜色几乎被盖住；
/// 这里自己控制，让"桌面透进来"更明显，同时保留模糊（毛玻璃）。
/// </summary>
internal sealed class TintedAcrylicBackdrop : SystemBackdrop
{
    private DesktopAcrylicController? _controller;

    protected override void OnTargetConnected(
        ICompositionSupportsSystemBackdrop connectedTarget, XamlRoot xamlRoot)
    {
        base.OnTargetConnected(connectedTarget, xamlRoot);

        _controller = new DesktopAcrylicController();
        ApplyTheme(light: true);
        _controller.AddSystemBackdropTarget(connectedTarget);
    }

    protected override void OnTargetDisconnected(ICompositionSupportsSystemBackdrop disconnectedTarget)
    {
        base.OnTargetDisconnected(disconnectedTarget);
        _controller?.Dispose();
        _controller = null;
    }

    /// <summary>空闲浅色：更透的白亚克力；播放深色：更暗更实。</summary>
    public void ApplyTheme(bool light)
    {
        if (_controller is null) return;
        if (light)
        {
            _controller.TintColor = Windows.UI.Color.FromArgb(0xFF, 0xEE, 0xF3, 0xFA);
            _controller.TintOpacity = 0.20f;
            _controller.LuminosityOpacity = 0.50f;
            _controller.FallbackColor = Windows.UI.Color.FromArgb(0xB3, 0xFF, 0xFF, 0xFF);
        }
        else
        {
            _controller.TintColor = Windows.UI.Color.FromArgb(0xFF, 0x14, 0x18, 0x22);
            _controller.TintOpacity = 0.55f;
            _controller.LuminosityOpacity = 0.35f;
            _controller.FallbackColor = Windows.UI.Color.FromArgb(0xE0, 0x14, 0x18, 0x22);
        }

        // Tint 属性在已连接 target 后更新 Configuration 才会稳定生效。
        _controller.SetSystemBackdropConfiguration(new SystemBackdropConfiguration
        {
            IsInputActive = true,
            Theme = light ? SystemBackdropTheme.Light : SystemBackdropTheme.Dark,
        });
    }
}
