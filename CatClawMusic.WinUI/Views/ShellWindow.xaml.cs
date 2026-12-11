using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Theme;
using CatClawMusic.WinUI.Services;
using CatClawMusic.WinUI.ViewModels;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Navigation;
using Windows.Graphics;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Streams;
using Windows.UI;
using WinRT.Interop;

namespace CatClawMusic.WinUI.Views;

public sealed partial class ShellWindow : Window
{
    public ShellViewModel ViewModel { get; }

    private bool _immersive;
    private IntPtr _hwnd;
    private Interop.TintedAcrylicBackdrop? _acrylic;
    private bool _remoteSession;
    private double? _coverHue;

    public ShellWindow()
    {
        ViewModel = App.GetService<ShellViewModel>();
        InitializeComponent();
        RootGrid.DataContext = ViewModel;

        Title = "CatClaw Music";
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);

        var appWindow = AppWindow;
        // 屏幕可能比设计尺寸小：在显示器工作区内自适应，避免右侧被裁掉。
        var workArea = DisplayArea.GetFromWindowId(appWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        int width = Math.Clamp(workArea.Width - 120, 960, 1500);
        int height = Math.Clamp(workArea.Height - 120, 640, 940);
        appWindow.Move(new PointInt32(
            workArea.X + (workArea.Width - width) / 2,
            workArea.Y + (workArea.Height - height) / 2));
        appWindow.Resize(new SizeInt32(width, height));
        if (appWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.SetBorderAndTitleBar(true, false);
        }
        appWindow.TitleBar.ButtonBackgroundColor = Colors.Transparent;
        appWindow.TitleBar.ButtonInactiveBackgroundColor = Colors.Transparent;

        IntPtr hwnd = WindowNative.GetWindowHandle(this);
        _hwnd = hwnd;
        Interop.DwmEffects.RoundCorners(hwnd);
        Interop.DwmEffects.NoBorder(hwnd);
        if (Environment.GetEnvironmentVariable("CATCLAW_ALLOW_CAPTURE") != "1")
        {
            Interop.DwmEffects.ExcludeFromCapture(hwnd);
        }
        Effects.SkiaGlassLayer.SetCaptureWindow(hwnd);
        // 真·透视桌面。远程会话（RDP）里 DWM 的亚克力/云母材质会被降级成实色，
        // 所以要分两条路：本地用桌面亚克力模糊；远程用纯 alpha 透明 + 中等白霜。
        _remoteSession = Interop.DwmEffects.IsRemoteSession();
        if (_remoteSession)
        {
            Interop.DwmEffects.SetSystemBackdrop(hwnd, Interop.SystemBackdropKind.None);
            // 液态玻璃改为应用内 Skia 渲染，窗口不再需要整窗 alpha；保留不透明以获得清晰边缘。
        }
        else
        {
            try
            {
                _acrylic = new Interop.TintedAcrylicBackdrop();
                SystemBackdrop = _acrylic;
            }
            catch
            {
                // 老系统不支持时退回 DWM 的 Mica，至少还有壁纸着色。
                Interop.DwmEffects.SetSystemBackdrop(hwnd, Interop.SystemBackdropKind.Mica);
            }
        }

        RootGrid.Loaded += OnRootLoaded;
        ContentFrame.Navigated += OnContentFrameNavigated;
    }

    /// <summary>
    /// 播放页/全屏歌词是大画面，隐藏底部迷你播放条和左侧导航，
    /// 把整个窗口让给页面；这是 Android 横屏 PlayingScreen 的整屏形状。
    /// </summary>
    private void OnContentFrameNavigated(object sender, NavigationEventArgs e)
    {
        bool immersive = e.SourcePageType == typeof(NowPlayingPage)
            || e.SourcePageType == typeof(FullLyricsPage);
        MiniPlayerBar.Visibility = immersive ? Visibility.Collapsed : Visibility.Visible;
        MiniPlayerRow.Height = immersive ? new GridLength(0) : new GridLength(84);
        NavRail.Visibility = immersive ? Visibility.Collapsed : Visibility.Visible;
        NavColumn.Width = immersive ? new GridLength(0) : new GridLength(92);
        _immersive = immersive;
        ApplyShellTheme();

        // 整屏页面自己带背景，玻璃托板让位；其余页面浮在液态玻璃背板上。
        ContentSheet.Margin = immersive ? new Thickness(0) : new Thickness(10, 8, 14, 8);
        ContentSheet.CornerRadius = immersive ? new CornerRadius(0) : new CornerRadius(26);
        ContentSheet.BorderThickness = immersive ? new Thickness(0) : new Thickness(1);
        // 非沉浸页的背景由 XAML 里的液态玻璃画刷负责；沉浸页让位。
        if (immersive) ContentSheet.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Colors.Transparent);
    }

    private void OnRootLoaded(object sender, RoutedEventArgs e)
    {
        RootGrid.Loaded -= OnRootLoaded;
        App.Trace("ShellWindow loaded, attaching frame");
        if (App.GetService<INavigationService>() is NavigationService navigation)
            navigation.Attach(ContentFrame);
        ViewModel.Start();
        UpdateGlassBackdrop();
        ViewModel.PropertyChanged += OnShellViewModelPropertyChanged;
        ApplyShellTheme();

        // 布局变化后重算玻璃面板位置
        RootGrid.SizeChanged += (_, _) => UpdateGlassPanels();
        ContentSheet.SizeChanged += (_, _) => UpdateGlassPanels();
        NavRail.SizeChanged += (_, _) => UpdateGlassPanels();
        MiniPlayerBar.SizeChanged += (_, _) => UpdateGlassPanels();
        DispatcherQueue.TryEnqueue(UpdateGlassPanels);
    }

    private void OnShellViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        // State 是整体替换，PropertyChanged 传空串表示所有属性都变了。
        if (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName == nameof(ShellViewModel.State))
        {
            UpdateGlassBackdrop();
        }
    }

    /// <summary>把「有没有歌 / 当前封面」喂给液态玻璃：无歌白珍珠，有歌按封面主色着色。</summary>
    private void UpdateGlassBackdrop()
    {
        ShellUiState state = ViewModel.State;
        _ = RefreshCoverTintAsync(state.HasSong, state.CoverPath);
    }

    private async Task RefreshCoverTintAsync(bool hasSong, string? coverPath)
    {
        double? hue = null;
        if (hasSong)
        {
            if (!string.IsNullOrWhiteSpace(coverPath))
            {
                try { hue = await LoadCoverHueAsync(coverPath); }
                catch { hue = 330.0; }
            }
            else
            {
                hue = 330.0;
            }
        }

        _coverHue = hue;
        ApplyShellTheme();
    }

    private static readonly Dictionary<string, double> HueCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>解码小封面并让 Core 的莫奈取色算主色相。</summary>
    private static async Task<double> LoadCoverHueAsync(string path)
    {
        if (HueCache.TryGetValue(path, out double cached)) return cached;

        StorageFile file = await StorageFile.GetFileFromPathAsync(path);
        using IRandomAccessStream stream = await file.OpenAsync(FileAccessMode.Read);
        BitmapDecoder decoder = await BitmapDecoder.CreateAsync(stream);
        using SoftwareBitmap bitmap = await decoder.GetSoftwareBitmapAsync(
            BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied);

        int count = bitmap.PixelWidth * bitmap.PixelHeight;
        var buffer = new Windows.Storage.Streams.Buffer((uint)(count * 4));
        bitmap.CopyToBuffer(buffer);
        var reader = DataReader.FromBuffer(buffer);
        byte[] bytes = new byte[buffer.Length];
        reader.ReadBytes(bytes);

        int step = Math.Max(1, (int)Math.Sqrt(count / 4096.0));
        int samples = (count + step - 1) / step;
        var pixels = new uint[samples];
        int n = 0;
        for (int i = 0; i < count; i += step)
        {
            int o = i * 4;
            pixels[n++] = ((uint)bytes[o + 3] << 24) | ((uint)bytes[o + 2] << 16)
                          | ((uint)bytes[o + 1] << 8) | bytes[o];
        }

        double hue = MonetPalette.DominantHue(pixels);
        if (HueCache.Count > 32) HueCache.Clear();
        HueCache[path] = hue;
        return hue;
    }

    /// <summary>把当前可见的玻璃面板矩形交给 Skia 玻璃层。</summary>
    private void UpdateGlassPanels()
    {
        var panels = new List<Effects.SkiaGlassLayer.PanelSpec>
        {
            // 导航栏 / 内容托板 / 迷你播放条
        };
        AddGlassPanel(panels, AppTitleBar, 0);
        AddGlassPanel(panels, NavRail, 20);
        AddGlassPanel(panels, ContentSheet, 26);
        AddGlassPanel(panels, MiniPlayerBar, 16);
        GlassLayer.UpdatePanels(panels);
    }

    private void AddGlassPanel(List<Effects.SkiaGlassLayer.PanelSpec> panels, FrameworkElement element, double radius)
    {
        if (element.Visibility != Visibility.Visible || element.ActualWidth <= 1 || element.ActualHeight <= 1) return;
        var point = element.TransformToVisual(RootGrid).TransformPoint(new Windows.Foundation.Point(0, 0));
        panels.Add(new Effects.SkiaGlassLayer.PanelSpec(
            point.X, point.Y, element.ActualWidth, element.ActualHeight, radius));
    }

    /// <summary>
    /// 双主题液态玻璃：空闲 = 浅色（白玻璃 + 深色文字，能透出桌面），
    /// 播放中 / 沉浸式播放页 = 深色（封面主色着色玻璃 + 白色文字）。
    /// 直接改共享 Brush 实例，页面里的 {StaticResource} 会立刻跟着变。
    /// </summary>
    private void ApplyGlassTint(double? hue)
    {
        _coverHue = hue;
        ApplyShellTheme();
    }

    private void ApplyShellTheme()
    {
        double? hue = _coverHue;
        bool dark = _immersive || hue.HasValue;
        RootGrid.RequestedTheme = dark ? ElementTheme.Dark : ElementTheme.Light;
        _acrylic?.ApplyTheme(light: !dark);
        if (_hwnd != IntPtr.Zero) Interop.DwmEffects.UseDarkMode(_hwnd, dark);
        GlassLayer.SetTheme(dark, hue);
        UpdateGlassPanels();

        if (dark)
        {
            SetBrush("TextPrimaryBrush", Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF));
            SetBrush("TextSecondaryBrush", Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF));
            SetBrush("TextTertiaryBrush", Color.FromArgb(0x99, 0xFF, 0xFF, 0xFF));
            SetBrush("AccentBrush", Color.FromArgb(0xFF, 0x8F, 0xA3, 0xCC));
            SetBrush("LineBrush", Color.FromArgb(0x2B, 0xFF, 0xFF, 0xFF));
            SetGradient("ContentSheetBrush", hue is double h
                ? new[] { Tint(h, 0.42, 0.135, 0.42), Tint(h, 0.36, 0.085, 0.36) }
                : new[] { Color.FromArgb(0x80, 0x12, 0x18, 0x26), Color.FromArgb(0x6E, 0x0E, 0x14, 0x20) });
            SetBrush("GlassRailBrush", hue is double rh
                ? Tint(rh, 0.46, 0.16, 0.20)
                : Color.FromArgb(0x3D, 0x10, 0x15, 0x1F));
            SetBrush("GlassPanelBrush", hue is double ph
                ? Tint(ph, 0.42, 0.14, 0.26)
                : Color.FromArgb(0x4D, 0x10, 0x15, 0x1F));
            SetGradient("TitleBarBrush", new[]
            {
                Color.FromArgb(0x4D, 0x0B, 0x0F, 0x16),
                Color.FromArgb(0x0D, 0x0B, 0x0F, 0x16),
            });
        }
        else
        {
            SetBrush("TextPrimaryBrush", Color.FromArgb(0xFF, 0x1B, 0x22, 0x30));
            SetBrush("TextSecondaryBrush", Color.FromArgb(0xFF, 0x3E, 0x4A, 0x5C));
            SetBrush("TextTertiaryBrush", Color.FromArgb(0xFF, 0x6B, 0x76, 0x88));
            SetBrush("AccentBrush", Color.FromArgb(0xFF, 0x45, 0x68, 0x8F));
            SetBrush("LineBrush", Color.FromArgb(0x26, 0x00, 0x00, 0x00));
            SetGradient("ContentSheetBrush", new[]
            {
                Color.FromArgb(0x73, 0xFF, 0xFF, 0xFF),
                Color.FromArgb(0x73, 0xFF, 0xFF, 0xFF),
            });
            SetBrush("GlassRailBrush", Color.FromArgb(0x66, 0xFF, 0xFF, 0xFF));
            SetBrush("GlassPanelBrush", Color.FromArgb(0x59, 0xFF, 0xFF, 0xFF));
            SetGradient("TitleBarBrush", new[]
            {
                Color.FromArgb(0x73, 0xFF, 0xFF, 0xFF),
                Color.FromArgb(0x73, 0xFF, 0xFF, 0xFF),
            });
        }
    }

    private static void SetBrush(string key, Color color)
    {
        if (Application.Current.Resources[key] is SolidColorBrush brush) brush.Color = color;
    }

    private static void SetGradient(string key, Color[] colors)
    {
        if (Application.Current.Resources[key] is not LinearGradientBrush brush) return;
        for (int i = 0; i < colors.Length && i < brush.GradientStops.Count; i++)
        {
            brush.GradientStops[i].Color = colors[i];
        }
    }

    private static Color Tint(double hue, double sat, double light, double alpha)
    {
        (byte r, byte g, byte b) = MonetPalette.HslRgb(hue, light, sat);
        return Color.FromArgb((byte)Math.Round(Math.Clamp(alpha, 0, 1) * 255), r, g, b);
    }


    private void OnMinimize(object sender, RoutedEventArgs e)
    {
        if (AppWindow.Presenter is OverlappedPresenter presenter) presenter.Minimize();
    }

    private void OnMaximize(object sender, RoutedEventArgs e)
    {
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            if (presenter.State == OverlappedPresenterState.Maximized) presenter.Restore();
            else presenter.Maximize();
        }
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();

    private void OnOpenNowPlayingTapped(object sender, TappedRoutedEventArgs e)
        => ViewModel.OpenNowPlayingCommand.Execute(null);
}
