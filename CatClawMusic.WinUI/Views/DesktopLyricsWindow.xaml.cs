using System.Globalization;
using System.Runtime.InteropServices;
using CatClawMusic.Core.Lyrics;
using CatClawMusic.WinUI.ViewModels;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Windows.UI;
using WinRT.Interop;

namespace CatClawMusic.WinUI.Views;

/// <summary>
/// 桌面歌词悬浮窗。渲染数据（当前行/下一行/进度/样式）全部来自
/// <see cref="DesktopLyricPresenter"/>，这里只负责 WinUI 侧的画笔、定位、拖动与点击穿透。
/// </summary>
public sealed partial class DesktopLyricsWindow : Window
{
    // 点击穿透用的扩展样式位（Win32）。
    private const int GwlExStyle = -20;
    private const int WsExTransparent = 0x00000020;
    private const int WsExNoActivate = 0x08000000;
    private const int WsExLayered = 0x00080000;

    private const int WindowHeight = 150;

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    private bool _clickThroughApplied;
    private double _appliedRatio = double.NaN;
    private bool _hasAppliedStyle;
    private double _appliedFontSize;
    private string _appliedTextColor = "";
    private string _appliedHighlightColor = "";
    private double _appliedOpacity;
    private bool _appliedTopmost;
    private bool _appliedLightTheme;

    private bool _dragging;
    private double _dragStartTopInWork;
    private double _dragStartPointerInWork;

    public DesktopLyricsWindow()
    {
        ViewModel = App.GetService<DesktopLyricsWindowViewModel>();
        InitializeComponent();

        Title = "桌面歌词";
        ExtendsContentIntoTitleBar = true;
        SystemBackdrop = new DesktopAcrylicBackdrop();
        ConfigurePresenter();

        Root.Loaded += OnRootLoaded;
        ViewModel.PropertyChanged += OnViewModelPropertyChanged;
        Closed += OnClosed;
    }

    public DesktopLyricsWindowViewModel ViewModel { get; }

    private void OnRootLoaded(object sender, RoutedEventArgs e)
    {
        Root.Loaded -= OnRootLoaded;

        // 等首次设置读完，再按 PosYRatio 定位（否则会先闪一下默认位置）。
        _ = InitializeAsync();
    }

    private async Task InitializeAsync()
    {
        await ViewModel.InitializeAsync();
        ApplyAll(ViewModel.State, forcePlacement: true);
    }

    private void OnClosed(object sender, WindowEventArgs args)
    {
        ViewModel.PropertyChanged -= OnViewModelPropertyChanged;
    }

    private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DesktopLyricsWindowViewModel.State))
            ApplyAll(ViewModel.State, forcePlacement: false);
    }

    // ---------------- 应用状态 ----------------

    private void ApplyAll(DesktopLyricsUiState state, bool forcePlacement)
    {
        ApplyStyles(state);
        ApplyWindowMode(state);
        ApplyPlacement(state, forcePlacement);
    }

    private void ApplyStyles(DesktopLyricsUiState state)
    {
        // 单双行/锁定提示跟着状态走，赋值零成本，放在样式缓存之前每次都做。
        NextLine.Visibility = state.ShowNextLine ? Visibility.Visible : Visibility.Collapsed;
        LockHint.Visibility = state.ClickThrough ? Visibility.Visible : Visibility.Collapsed;

        // 播放快照 16~33ms 一条：样式没变就不要重建画刷（否则每帧都在分配 SolidColorBrush）。
        bool lightTheme = IsLightTheme();
        bool unchanged = _hasAppliedStyle
                         && _appliedLightTheme == lightTheme
                         && Math.Abs(state.FontSize - _appliedFontSize) < 0.01
                         && Math.Abs(state.BackgroundOpacity - _appliedOpacity) < 0.001
                         && string.Equals(state.TextColor, _appliedTextColor, StringComparison.Ordinal)
                         && string.Equals(state.HighlightColor, _appliedHighlightColor, StringComparison.Ordinal);
        if (unchanged) return;

        // 主题联动：浅色主题下若用户仍用默认白色歌词，自动换成深色文字 + 浅色底，避免看不清。
        string textColor = state.TextColor;
        string highlightColor = state.HighlightColor;
        if (lightTheme)
        {
            if (string.Equals(textColor, DesktopLyricSettings.DefaultTextColor, StringComparison.OrdinalIgnoreCase))
                textColor = "#B3141A26";
            if (string.Equals(highlightColor, DesktopLyricSettings.DefaultHighlightColor, StringComparison.OrdinalIgnoreCase))
                highlightColor = "#FF3B4CC0";
        }

        CurrentLine.FontSize = Math.Clamp(state.FontSize, DesktopLyricSettings.MinFontSize, DesktopLyricSettings.MaxFontSize);
        CurrentLine.Foreground = new SolidColorBrush(ParseColor(highlightColor, 0xFF));

        NextLine.FontSize = Math.Max(11, state.FontSize * 0.5);
        NextLine.Foreground = new SolidColorBrush(ParseColor(textColor, 0xFF));

        double opacity = Math.Clamp(state.BackgroundOpacity, 0, 1);
        // 窗口自身控件（标题、播放按钮、图标）跟随主题，避免浅色底上白字不可见。
        var chromeBrush = new SolidColorBrush(lightTheme ? Color.FromArgb(0xB3, 0x14, 0x1A, 0x26) : Colors.White);
        TitleText.Foreground = new SolidColorBrush(lightTheme ? Color.FromArgb(0x99, 0x14, 0x1A, 0x26) : Colors.White);
        CloseIcon.Foreground = chromeBrush;
        PrevIcon.Foreground = chromeBrush;
        NextIcon.Foreground = chromeBrush;
        PlayButton.Background = new SolidColorBrush(lightTheme ? Color.FromArgb(0x1F, 0x14, 0x1A, 0x26) : Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF));
        PlayIcon.Foreground = new SolidColorBrush(lightTheme ? Color.FromArgb(0xFF, 0x14, 0x1A, 0x26) : Colors.White);
        Root.Background = new SolidColorBrush(lightTheme
            ? Color.FromArgb((byte)Math.Round(opacity * 255), 0xF7, 0xF9, 0xFC)
            : Color.FromArgb((byte)Math.Round(opacity * 255), 0x0B, 0x0D, 0x18));

        _hasAppliedStyle = true;
        _appliedLightTheme = lightTheme;
        _appliedFontSize = state.FontSize;
        _appliedTextColor = state.TextColor;
        _appliedHighlightColor = state.HighlightColor;
        _appliedOpacity = state.BackgroundOpacity;
    }

    /// <summary>从应用级令牌反推当前 Shell 主题：主文本色偏暗即浅色主题。</summary>
    private static bool IsLightTheme()
    {
        if (Application.Current?.Resources.TryGetValue("AppTextPrimaryBrush", out object? value) == true
            && value is SolidColorBrush brush)
        {
            return brush.Color.R < 128;
        }
        return false;
    }

    private void ApplyWindowMode(DesktopLyricsUiState state)
    {
        if (!_hasAppliedStyle || _appliedTopmost != state.Topmost)
        {
            try
            {
                if (AppWindow.Presenter is OverlappedPresenter presenter)
                    presenter.IsAlwaysOnTop = state.Topmost;
                _appliedTopmost = state.Topmost;
            }
            catch
            {
                // 置顶设置失败不影响窗口本身。
            }
        }

        ApplyClickThrough(state.ClickThrough);
    }

    /// <summary>
    /// 锁定：扩展样式加 WS_EX_TRANSPARENT | WS_EX_NOACTIVATE（+LAYERED），
    /// 鼠标事件直接穿透到桌面、窗口也不会被激活；解锁时清掉这两位。
    /// 任何 Win32 失败都静默降级（窗口仍可拖动/点击）。
    /// </summary>
    private void ApplyClickThrough(bool enabled)
    {
        if (_clickThroughApplied == enabled) return;

        try
        {
            IntPtr hwnd = WindowNative.GetWindowHandle(this);
            long style = GetWindowLongPtr(hwnd, GwlExStyle).ToInt64();
            long updated = enabled
                ? style | WsExTransparent | WsExNoActivate | WsExLayered
                : style & ~(WsExTransparent | WsExNoActivate);
            SetWindowLongPtr(hwnd, GwlExStyle, new IntPtr(updated));
            _clickThroughApplied = enabled;
        }
        catch
        {
            // 句柄未就绪/系统不允许：锁定退化为「不可拖动」，不影响显示。
        }
    }

    private void ApplyPlacement(DesktopLyricsUiState state, bool force)
    {
        if (_dragging) return;
        if (!force && Math.Abs(state.PosYRatio - _appliedRatio) < 0.0005) return;

        try
        {
            RectInt32 work = WorkArea();
            int width = Math.Max(320, Math.Min(760, work.Width - 80));

            double ratio = DesktopLyricGeometry.ClampRatio(state.PosYRatio);
            double topInWork = DesktopLyricGeometry.TopOffsetPixels(ratio, work.Height);
            topInWork = DesktopLyricGeometry.ClampTopOffset(topInWork, work.Height, WindowHeight);

            int x = work.X + (work.Width - width) / 2;
            int y = work.Y + (int)Math.Round(topInWork);
            AppWindow.MoveAndResize(new RectInt32(x, y, width, WindowHeight));
            _appliedRatio = state.PosYRatio;
        }
        catch
        {
            // 定位失败保持当前位置。
        }
    }

    // ---------------- 拖动 ----------------

    private void OnDragBarPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (ViewModel.State.ClickThrough) return;   // 锁定态正常收不到事件，这里是双保险

        RectInt32 work = WorkArea();
        _dragStartTopInWork = AppWindow.Position.Y - work.Y;
        _dragStartPointerInWork = PointerInWorkY(e);
        _dragging = DragBar.CapturePointer(e.Pointer);
        e.Handled = true;
    }

    private void OnDragBarPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_dragging) return;

        try
        {
            RectInt32 work = WorkArea();
            double targetInWork = DesktopLyricGeometry.TopFromDrag(
                _dragStartTopInWork,
                _dragStartPointerInWork,
                PointerInWorkY(e),
                work.Height,
                WindowHeight);

            AppWindow.Move(new PointInt32(
                AppWindow.Position.X,
                work.Y + (int)Math.Round(targetInWork)));
        }
        catch
        {
            // 单帧定位失败忽略，下一次 PointerMoved 会继续。
        }
    }

    private async void OnDragBarPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_dragging) return;
        _dragging = false;
        DragBar.ReleasePointerCapture(e.Pointer);

        try
        {
            RectInt32 work = WorkArea();
            double ratio = DesktopLyricGeometry.RatioFromDrag(
                _dragStartTopInWork,
                _dragStartPointerInWork,
                PointerInWorkY(e),
                work.Height,
                WindowHeight);
            await ViewModel.SavePositionRatioAsync(ratio);
        }
        catch
        {
            // 换算/保存失败：窗口停在当前位置，下次拖动再试。
        }
    }

    private void OnDragBarPointerCanceled(object sender, PointerRoutedEventArgs e)
    {
        _dragging = false;
        DragBar.ReleasePointerCapture(e.Pointer);
    }

    /// <summary>指针在工作区坐标系里的 Y（窗口顶 + 元素内偏移，两者相加与屏幕坐标一致）。</summary>
    private double PointerInWorkY(PointerRoutedEventArgs e)
    {
        double local = e.GetCurrentPoint(Root).Position.Y;
        RectInt32 work = WorkArea();
        return AppWindow.Position.Y + local - work.Y;
    }

    private RectInt32 WorkArea()
    {
        DisplayArea area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary);
        return area.WorkArea;
    }

    private void ConfigurePresenter()
    {
        if (AppWindow.Presenter is not OverlappedPresenter presenter) return;
        presenter.SetBorderAndTitleBar(false, false);
        presenter.IsResizable = false;
        presenter.IsMaximizable = false;
        presenter.IsMinimizable = false;
        presenter.IsAlwaysOnTop = true;
    }

    private async void OnCloseClick(object sender, RoutedEventArgs e)
    {
        try
        {
            await ViewModel.CloseWindowCommand.ExecuteAsync(null);
        }
        finally
        {
            Close();
        }
    }

    /// <summary>#AARRGGBB / #RRGGBB → Color；解析失败退回白色。</summary>
    private static Color ParseColor(string? hex, byte fallbackAlpha)
    {
        string value = (hex ?? "").Trim();
        if (value.StartsWith('#')) value = value[1..];

        if (value.Length == 8 &&
            uint.TryParse(value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint argb))
        {
            return Color.FromArgb(
                (byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb);
        }

        if (value.Length == 6 &&
            uint.TryParse(value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint rgb))
        {
            return Color.FromArgb(fallbackAlpha, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
        }

        return Colors.White;
    }
}
