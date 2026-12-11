using Microsoft.UI.Composition;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace CatClawMusic.WinUI.Interop;

/// <summary>
/// 官方推荐做法的「薄亚克力」窗口底板（DesktopAcrylicController + SystemBackdropConfiguration）：
/// 默认 DesktopAcrylicBackdrop 的浅色 Tint 很重、几乎看不到后方内容，这里改用 Thin 变体 +
/// 很低的 TintOpacity / LuminosityOpacity，让桌面/后方窗口真正透进来，同时保留模糊。
/// 主题随应用动态深浅切换（播放中/沉浸页变深色）。
/// </summary>
internal sealed class ThinAcrylicBackdrop : SystemBackdrop
{
    private DesktopAcrylicController? _controller;

    protected override void OnTargetConnected(
        ICompositionSupportsSystemBackdrop connectedTarget, XamlRoot xamlRoot)
    {
        base.OnTargetConnected(connectedTarget, xamlRoot);
        _controller = new DesktopAcrylicController();
        ApplyTheme(dark: false);
        _controller.AddSystemBackdropTarget(connectedTarget);
    }

    /// <summary>
    /// 自定义 controller 自己维护 SystemBackdropConfiguration；忽略框架默认配置变化回调，
    /// 避免 WinUI 在主题切换/激活时对已分离的 target 重放默认配置导致 ArgumentException。
    /// </summary>
    protected override void OnDefaultSystemBackdropConfigurationChanged(
        ICompositionSupportsSystemBackdrop target, XamlRoot xamlRoot)
    {
    }

    protected override void OnTargetDisconnected(ICompositionSupportsSystemBackdrop disconnectedTarget)
    {
        base.OnTargetDisconnected(disconnectedTarget);
        _controller?.Dispose();
        _controller = null;
    }

    /// <summary>浅色：几乎全透明只留一点白霜；深色：保留一层暗色以提高白字可读性。</summary>
    public void ApplyTheme(bool dark)
    {
        if (_controller is null) return;

        if (dark)
        {
            _controller.TintColor = Color.FromArgb(0xFF, 0x10, 0x14, 0x1C);
            _controller.TintOpacity = 0.18f;
            _controller.LuminosityOpacity = 0.30f;
            _controller.FallbackColor = Color.FromArgb(0xCC, 0x10, 0x14, 0x1C);
        }
        else
        {
            _controller.TintColor = Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF);
            _controller.TintOpacity = 0.10f;
            _controller.LuminosityOpacity = 0.36f;
            _controller.FallbackColor = Color.FromArgb(0xB3, 0xFF, 0xFF, 0xFF);
        }

        // 自定义 Tint 后主题不会自动更新，必须显式重设 Configuration（官方文档要求）。
        _controller.SetSystemBackdropConfiguration(new SystemBackdropConfiguration
        {
            IsInputActive = true,
            Theme = dark ? SystemBackdropTheme.Dark : SystemBackdropTheme.Light,
        });
    }
}
