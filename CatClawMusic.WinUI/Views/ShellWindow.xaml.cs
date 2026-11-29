using CatClawMusic.Core.Abstractions;
using CatClawMusic.WinUI.Services;
using CatClawMusic.WinUI.ViewModels;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Navigation;
using Windows.Graphics;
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
        ContentFrame.Margin = immersive ? new Thickness(0) : new Thickness(8, 6, 12, 6);
    }

    private void OnRootLoaded(object sender, RoutedEventArgs e)
    {
        RootGrid.Loaded -= OnRootLoaded;
        App.Trace("ShellWindow loaded, attaching frame");
        if (App.GetService<INavigationService>() is NavigationService navigation)
            navigation.Attach(ContentFrame);
        ViewModel.Start();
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
