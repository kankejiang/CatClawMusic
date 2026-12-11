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
using Windows.UI;
using WinRT.Interop;

namespace CatClawMusic.WinUI.Views;

public sealed partial class ShellWindow : Window
{
    public ShellViewModel ViewModel { get; }

    public ShellWindow()
    {
        ViewModel = App.GetService<ShellViewModel>();
        InitializeComponent();
        RootGrid.DataContext = ViewModel;

        Title = "CatClaw Music";
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);

        var appWindow = AppWindow;
        appWindow.Resize(new SizeInt32(1500, 940));
        if (appWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.SetBorderAndTitleBar(true, false);
        }
        appWindow.TitleBar.ButtonBackgroundColor = Colors.Transparent;
        appWindow.TitleBar.ButtonInactiveBackgroundColor = Colors.Transparent;

        IntPtr hwnd = WindowNative.GetWindowHandle(this);
        Interop.DwmEffects.UseDarkMode(hwnd, true);
        Interop.DwmEffects.RoundCorners(hwnd);
        Interop.DwmEffects.NoBorder(hwnd);
        Interop.DwmEffects.SetSystemBackdrop(hwnd, Interop.SystemBackdropKind.Mica);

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

        // 整屏页面自己带背景，玻璃托板让位；其余页面浮在液态玻璃背板上。
        ContentSheet.Margin = immersive ? new Thickness(0) : new Thickness(10, 8, 14, 8);
        ContentSheet.CornerRadius = immersive ? new CornerRadius(0) : new CornerRadius(26);
        ContentSheet.BorderThickness = immersive ? new Thickness(0) : new Thickness(1);
        ContentSheet.Background = immersive
            ? new Microsoft.UI.Xaml.Media.SolidColorBrush(Colors.Transparent)
            : (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["ContentSheetBrush"];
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
        Backdrop.CoverHueChanged += ApplyGlassTint;
        ApplyGlassTint(Backdrop.CoverHue);
    }

    private void OnShellViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        // State 是整体替换，PropertyChanged 传空串表示所有属性都变了。
        if (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName == nameof(ShellViewModel.State))
        {
            UpdateGlassBackdrop();
        }
    }

    /// <summary>把「有没有歌 / 当前封面」喂给液态玻璃背景：无歌白珍珠，有歌封面着色。</summary>
    private void UpdateGlassBackdrop()
    {
        ShellUiState state = ViewModel.State;
        Backdrop.SetPlayback(state.HasSong, state.CoverPath);
    }

    /// <summary>
    /// 全局着色：内容托板 + 导航栏 + 面板玻璃都跟着封面主色轻微偏色，
    /// 空闲时回到白珍珠体系的中性深色玻璃。
    /// </summary>
    private void ApplyGlassTint(double? hue)
    {
        if (Application.Current.Resources["ContentSheetBrush"] is LinearGradientBrush sheet
            && sheet.GradientStops.Count >= 2)
        {
            if (hue is double h)
            {
                sheet.GradientStops[0].Color = Tint(h, 0.42, 0.135, 0.72);
                sheet.GradientStops[1].Color = Tint(h, 0.36, 0.085, 0.66);
            }
            else
            {
                sheet.GradientStops[0].Color = Color.FromArgb(0xE0, 0x10, 0x16, 0x22);
                sheet.GradientStops[1].Color = Color.FromArgb(0xD6, 0x0E, 0x12, 0x1C);
            }
        }

        if (Application.Current.Resources["GlassRailBrush"] is SolidColorBrush rail)
        {
            rail.Color = hue is double h
                ? Tint(h, 0.46, 0.16, 0.55)
                : Color.FromArgb(0x8C, 0x10, 0x15, 0x1F);
        }

        if (Application.Current.Resources["GlassPanelBrush"] is SolidColorBrush panel)
        {
            panel.Color = hue is double h
                ? Tint(h, 0.42, 0.14, 0.62)
                : Color.FromArgb(0x9E, 0x10, 0x15, 0x1F);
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
