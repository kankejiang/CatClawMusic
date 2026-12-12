using CatClawMusic.Core.Abstractions;
using CatClawMusic.WinUI.Services;
using CatClawMusic.WinUI.ViewModels;
using Microsoft.UI;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Navigation;
using Windows.Graphics;
using Windows.System;
using Windows.UI;
using WinRT.Interop;

namespace CatClawMusic.WinUI.Views;

public sealed partial class ShellWindow : Window
{
    public ShellViewModel ViewModel { get; }

    private bool _hideChrome;
    private bool _darkPage;
    private bool _manualDark;
    private string? _pendingSearchQuery;
    private IntPtr _hwnd;

    public ShellWindow()
    {
        ViewModel = App.GetService<ShellViewModel>();
        InitializeComponent();
        RootGrid.DataContext = ViewModel;

        Title = "CatClaw Music";
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);

        var appWindow = AppWindow;
        // 默认窗口比例 21:9（电影宽屏），并在显示器工作区内自适应，避免超出屏幕。
        var workArea = DisplayArea.GetFromWindowId(appWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        const double aspect = 21.0 / 9.0;
        int maxWidth = Math.Max(960, workArea.Width - 120);
        int maxHeight = Math.Max(412, workArea.Height - 120);
        int width = Math.Min(maxWidth, 1680);
        int height = (int)Math.Round(width / aspect);
        if (height > maxHeight)
        {
            height = maxHeight;
            width = (int)Math.Round(height * aspect);
        }
        width = Math.Clamp(width, 960, maxWidth);
        height = Math.Clamp(height, 412, maxHeight);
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
        ApplyWindowBackdrop();

        RootGrid.Loaded += OnRootLoaded;
        ContentFrame.Navigated += OnContentFrameNavigated;
        ContentFrame.ContentTransitions = new TransitionCollection
        {
            new NavigationThemeTransition(),
        };
    }

    /// <summary>
    /// 窗口底板按官方文档：优先 Mica（Win11 推荐的基础层材质），不支持时退到桌面亚克力，
    /// 都不支持则退回纯色。侧栏/播放条的玻璃感由 AcrylicBrush（in-app acrylic）负责。
    /// </summary>
    private void ApplyWindowBackdrop()
    {
        try
        {
            if (MicaController.IsSupported())
            {
                SystemBackdrop = new MicaBackdrop { Kind = MicaKind.Base };
                App.Trace("Backdrop: Mica");
            }
            else if (DesktopAcrylicController.IsSupported())
            {
                SystemBackdrop = new DesktopAcrylicBackdrop();
                App.Trace("Backdrop: DesktopAcrylic (mica unsupported)");
            }
            else
            {
                SystemBackdrop = null;
                App.Trace("Backdrop: none (materials unsupported)");
            }
        }
        catch (Exception ex)
        {
            SystemBackdrop = null;
            App.Trace($"Backdrop: fallback to solid ({ex.Message})");
        }
    }

    private void OnRootLoaded(object sender, RoutedEventArgs e)
    {
        RootGrid.Loaded -= OnRootLoaded;
        App.Trace("ShellWindow loaded, attaching frame");
        if (App.GetService<INavigationService>() is NavigationService navigation)
            navigation.Attach(ContentFrame);
        ViewModel.Start();
        ApplyShellTheme();
        UpdateNavSelection(ContentFrame.Content?.GetType() ?? typeof(DiscoverPage));
    }

    /// <summary>
    /// 播放页/全屏歌词暂时保持整屏（页面仍是旧设计），隐藏侧边栏与播放条；
    /// 其余页面使用新的桌面外壳（侧边栏 + 内容卡 + 全局播放条）。
    /// </summary>
    private void OnContentFrameNavigated(object sender, NavigationEventArgs e)
    {
        _hideChrome = e.SourcePageType == typeof(NowPlayingPage)
            || e.SourcePageType == typeof(FullLyricsPage);
        _darkPage = e.SourcePageType == typeof(FullLyricsPage);

        Sidebar.Visibility = _hideChrome ? Visibility.Collapsed : Visibility.Visible;
        SidebarColumn.Width = _hideChrome ? new GridLength(0) : new GridLength(252);
        PlayerBar.Visibility = _hideChrome ? Visibility.Collapsed : Visibility.Visible;
        PlayerRow.Height = _hideChrome ? new GridLength(0) : new GridLength(84);
        ContentHost.Margin = _hideChrome ? new Thickness(0) : new Thickness(0);
        ContentHost.CornerRadius = _hideChrome ? new CornerRadius(0) : new CornerRadius(16);
        ContentHost.BorderThickness = _hideChrome ? new Thickness(0) : new Thickness(1);

        UpdateNavSelection(e.SourcePageType);
        ApplyShellTheme();

        // 标题栏全局搜索：导航到发现页后自动打开搜索并填入关键词。
        App.Trace($"Search pending: {_pendingSearchQuery ?? "(none)"} content={ContentFrame.Content?.GetType().Name ?? "null"}");
        if (_pendingSearchQuery is { Length: > 0 } query && ContentFrame.Content is DiscoverPage discover)
        {
            discover.ViewModel.SetQuery(query);
            if (!discover.ViewModel.SearchOpen) discover.ViewModel.ToggleSearchCommand.Execute(null);
            discover.FocusSearch(query);
            _pendingSearchQuery = null;
            App.Trace($"Search applied: {query} open={discover.ViewModel.SearchOpen}");
        }
    }

    private void OnPlayerPlayPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        PlayerPlayScale.ScaleX = 1.06;
        PlayerPlayScale.ScaleY = 1.06;
    }

    private void OnPlayerPlayPointerExited(object sender, PointerRoutedEventArgs e)
    {
        PlayerPlayScale.ScaleX = 1;
        PlayerPlayScale.ScaleY = 1;
    }

    private void OnPlayerCoverPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        PlayerCoverScale.ScaleX = 1.06;
        PlayerCoverScale.ScaleY = 1.06;
    }

    private void OnPlayerCoverPointerExited(object sender, PointerRoutedEventArgs e)
    {
        PlayerCoverScale.ScaleX = 1;
        PlayerCoverScale.ScaleY = 1;
    }
    private void OnPlayerSeekPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        ViewModel.SeekTo(PlayerSeek.Value);
    }

    private void OnSearchAccelerator(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        GlobalSearchBox.Focus(FocusState.Programmatic);
    }

    private void OnSearchBoxTapped(object sender, TappedRoutedEventArgs e)
        => GlobalSearchBox.Focus(FocusState.Programmatic);

    private void OnGlobalSearchKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape)
        {
            GlobalSearchBox.Text = "";
            e.Handled = true;
            return;
        }
        if (e.Key != VirtualKey.Enter) return;
        string query = GlobalSearchBox.Text.Trim();
        if (query.Length == 0) return;
        e.Handled = true;
        _pendingSearchQuery = query;
        GlobalSearchBox.Text = "";
        ViewModel.OpenDiscoverCommand.Execute(null);
    }

    private void UpdateNavSelection(Type pageType)
    {
        App.Trace($"Nav selection: {pageType.Name}");
        ToggleButton[] navs =
        [
            NavNowPlaying, NavQueue, NavFullLyrics, NavDiscover, NavPlaylists,
            NavLibrary, NavStatistics, NavOnline, NavDownloads, NavRemote,
            NavTools, NavBatch, NavAssistant, NavSettings,
        ];
        foreach (ToggleButton nav in navs)
        {
            nav.IsChecked = false;
        }

        ToggleButton? selected = pageType switch
        {
            _ when pageType == typeof(NowPlayingPage) => NavNowPlaying,
            _ when pageType == typeof(QueuePage) => NavQueue,
            _ when pageType == typeof(FullLyricsPage) => NavFullLyrics,
            _ when pageType == typeof(DiscoverPage) => NavDiscover,
            _ when pageType == typeof(PlaylistPage) || pageType == typeof(PlaylistDetailPage) => NavPlaylists,
            _ when pageType == typeof(LibraryHubPage) || pageType == typeof(LibraryPage)
                || pageType == typeof(LibraryDetailPage) || pageType == typeof(SongDetailPage) => NavLibrary,
            _ when pageType == typeof(StatsPage) => NavStatistics,
            _ when pageType == typeof(NeteasePage) => NavOnline,
            _ when pageType == typeof(DownloadsPage) => NavDownloads,
            _ when pageType == typeof(RemotePage) => NavRemote,
            _ when pageType == typeof(SongToolsPage) => NavTools,
            _ when pageType == typeof(BatchPage) => NavBatch,
            _ when pageType == typeof(AssistantPage) => NavAssistant,
            _ when pageType == typeof(SettingsPage) || pageType == typeof(SettingsSectionPage) => NavSettings,
            _ => null,
        };
        if (selected is not null) selected.IsChecked = true;

        // 自定义模板的 Checked 视觉状态在程序化切换时不会稳定回滚，这里直接驱动背景，
        // 保证任意时刻只有一个导航项高亮（主题切换时共享画刷颜色会自动跟随）。
        Brush activeBrush = (Brush)Application.Current.Resources["AppAccentWeakBrush"];
        Brush idleBrush = new SolidColorBrush(Colors.Transparent);
        foreach (ToggleButton nav in navs)
        {
            nav.Background = nav == selected ? activeBrush : idleBrush;
        }
    }

    private void OnToggleTheme(object sender, RoutedEventArgs e)
    {
        _manualDark = !_manualDark;
        ApplyShellTheme();
    }

    /// <summary>
    /// 浅色为默认；全屏歌词或手动切换时进入深色。同时更新新设计令牌与旧页面仍在使用的基础画刷。
    /// </summary>
    private void ApplyShellTheme()
    {
        bool dark = _manualDark || _darkPage;
        AppTitleBar.Background = dark
            ? new SolidColorBrush(Color.FromArgb(0xE6, 0x0B, 0x0C, 0x10))
            : new SolidColorBrush(Colors.Transparent);
        RootGrid.RequestedTheme = dark ? ElementTheme.Dark : ElementTheme.Light;
        if (_hwnd != IntPtr.Zero) Interop.DwmEffects.UseDarkMode(_hwnd, dark);

        // 新设计令牌
        SetBrush("AppTextPrimaryBrush", dark ? Color.FromArgb(0xFF, 0xF2, 0xF5, 0xFA) : Color.FromArgb(0xFF, 0x14, 0x1A, 0x26));
        SetBrush("AppTextSecondaryBrush", dark ? Color.FromArgb(0xFF, 0xB3, 0xBC, 0xCD) : Color.FromArgb(0xFF, 0x4D, 0x58, 0x70));
        SetBrush("AppTextTertiaryBrush", dark ? Color.FromArgb(0xFF, 0x7F, 0x8A, 0x9F) : Color.FromArgb(0xFF, 0x7C, 0x87, 0x9D));
        SetBrush("AppAccentBrush", dark ? Color.FromArgb(0xFF, 0x7C, 0x8B, 0xFF) : Color.FromArgb(0xFF, 0x5B, 0x6C, 0xFF));
        SetBrush("AppAccentStrongBrush", dark ? Color.FromArgb(0xFF, 0x6A, 0x7B, 0xFF) : Color.FromArgb(0xFF, 0x44, 0x53, 0xE0));
        SetBrush("AppAccentWeakBrush", dark ? Color.FromArgb(0x2E, 0x7C, 0x8B, 0xFF) : Color.FromArgb(0x1F, 0x5B, 0x6C, 0xFF));
        SetBrush("AppSurfaceBrush", dark ? Color.FromArgb(0xB8, 0x1A, 0x1F, 0x2A) : Color.FromArgb(0xE8, 0xFF, 0xFF, 0xFF));
        SetBrush("AppSurfaceSolidBrush", dark ? Color.FromArgb(0xFF, 0x17, 0x1C, 0x26) : Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF));
        SetBrush("AppSurfaceHoverBrush", dark ? Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0xF5, 0xFF, 0xFF, 0xFF));
        SetBrush("AppSurfaceSunkenBrush", dark ? Color.FromArgb(0x38, 0x00, 0x00, 0x00) : Color.FromArgb(0x0A, 0x00, 0x00, 0x00));
        // 亚克力画刷不能改 Color，改 Tint 四元组（文档：自定义 Tint 后需自己跟随主题）。
        SetAcrylic("AppSidebarBrush", dark ? Color.FromArgb(0xFF, 0x1A, 0x1F, 0x2A) : Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF),
            tintOpacity: dark ? 0.55 : 0.28, luminosityOpacity: dark ? 0.35 : 0.78,
            fallback: dark ? Color.FromArgb(0xFF, 0x12, 0x16, 0x1D) : Color.FromArgb(0xFF, 0xF3, 0xF5, 0xF9));
        SetAcrylic("AppPlayerBarBrush", dark ? Color.FromArgb(0xFF, 0x1A, 0x1F, 0x2A) : Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF),
            tintOpacity: dark ? 0.60 : 0.35, luminosityOpacity: dark ? 0.40 : 0.85,
            fallback: dark ? Color.FromArgb(0xFF, 0x12, 0x16, 0x1D) : Color.FromArgb(0xFF, 0xF5, 0xF7, 0xFB));
        SetBrush("AppBorderBrush", dark ? Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x1A, 0x00, 0x00, 0x00));
        SetBrush("AppBorderStrongBrush", dark ? Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x2E, 0x00, 0x00, 0x00));
        SetBrush("AppDividerBrush", dark ? Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x12, 0x00, 0x00, 0x00));
        SetBrush("AppHoverOverlayBrush", dark ? Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x0F, 0x00, 0x00, 0x00));
        SetBrush("AppCoverFallbackBrush", dark ? Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x1A, 0x00, 0x00, 0x00));
        SetBrush("AppLyricsCardBrush", dark ? Color.FromArgb(0x8C, 0x1A, 0x1F, 0x2A) : Color.FromArgb(0x8C, 0xFF, 0xFF, 0xFF));
        SetGradient("AppNowPlayingBackgroundBrush", new[]
        {
            dark ? Color.FromArgb(0x8C, 0x12, 0x16, 0x1F) : Color.FromArgb(0x8C, 0xFF, 0xFF, 0xFF),
            dark ? Color.FromArgb(0x73, 0x16, 0x1A, 0x26) : Color.FromArgb(0x73, 0xFF, 0xFF, 0xFF),
            dark ? Color.FromArgb(0x66, 0x1A, 0x1F, 0x2C) : Color.FromArgb(0x66, 0xFF, 0xFF, 0xFF),
        });
        SetBrush("AppDialogBrush", dark ? Color.FromArgb(0xF2, 0x1A, 0x1F, 0x2A) : Color.FromArgb(0xF7, 0xFF, 0xFF, 0xFF));

}

    private static void SetBrush(string key, Color color)
    {
        if (Application.Current.Resources.TryGetValue(key, out object? value) && value is SolidColorBrush brush)
        {
            brush.Color = color;
        }
    }

    private static void SetAcrylic(
        string key,
        Color tintColor,
        double tintOpacity,
        double luminosityOpacity,
        Color fallback)
    {
        if (Application.Current.Resources.TryGetValue(key, out object? value) && value is AcrylicBrush brush)
        {
            brush.TintColor = tintColor;
            brush.TintOpacity = tintOpacity;
            brush.TintLuminosityOpacity = luminosityOpacity;
            brush.FallbackColor = fallback;
        }
    }

    private static void SetGradient(string key, Color[] colors)
    {
        if (Application.Current.Resources.TryGetValue(key, out object? value)
            && value is LinearGradientBrush brush)
        {
            for (int i = 0; i < colors.Length && i < brush.GradientStops.Count; i++)
            {
                brush.GradientStops[i].Color = colors[i];
            }
        }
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
