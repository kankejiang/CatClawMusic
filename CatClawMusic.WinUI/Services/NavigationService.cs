using CatClawMusic.Core.Abstractions;
using CatClawMusic.WinUI.Views;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;

namespace CatClawMusic.WinUI.Services;

/// <summary>路由 → 页面；页面从组合根取自己的 ViewModel。Frame 由 ShellWindow 注入。</summary>
public sealed class NavigationService : INavigationService
{
    private Frame? _frame;

    public bool CanGoBack => _frame?.CanGoBack == true;

    public void Attach(Frame frame) => _frame = frame;

    public void Navigate(AppRoute route, object? parameter = null)
    {
        if (_frame is null) return;
        Type pageType = route switch
        {
            AppRoute.Library => typeof(LibraryHubPage),
            AppRoute.LibraryList => typeof(LibraryPage),
            AppRoute.Discover => typeof(DiscoverPage),
            AppRoute.SongDetail => typeof(SongDetailPage),
            AppRoute.Downloads => typeof(DownloadsPage),
            AppRoute.Batch => typeof(BatchPage),
            AppRoute.SongTools => typeof(SongToolsPage),
            AppRoute.AlbumDetail or AppRoute.ArtistDetail => typeof(LibraryDetailPage),
            AppRoute.Playlists => typeof(PlaylistPage),
            AppRoute.PlaylistDetail => typeof(PlaylistDetailPage),
            AppRoute.NowPlaying => typeof(NowPlayingPage),
            AppRoute.FullLyrics => typeof(FullLyricsPage),
            AppRoute.Queue => typeof(QueuePage),
            AppRoute.Settings => typeof(SettingsPage),
            AppRoute.SettingsSection => typeof(SettingsSectionPage),
            AppRoute.Backup => typeof(BackupPage),
            AppRoute.Statistics => typeof(StatsPage),
            AppRoute.Remote => typeof(RemotePage),
            AppRoute.Online => typeof(NeteasePage),
            AppRoute.Assistant => typeof(AssistantPage),
            _ => typeof(LibraryPage),
        };
        try
        {
            _frame.Navigate(pageType, parameter, TransitionFor(route));
        }
        catch (Exception ex)
        {
            App.Trace($"Navigate {pageType.Name} failed: {ex}");
            throw;
        }
    }

    /// <summary>
    /// 对齐 Android PageTransitions：二级页面从右推入、返回时向左退出；
    /// 一级页面（发现/库/歌单/设置…）用 drill-in，避免每次切换都横向大位移。
    /// </summary>
    private static NavigationTransitionInfo TransitionFor(AppRoute route)
    {
        bool pushPage = route is AppRoute.NowPlaying
            or AppRoute.FullLyrics
            or AppRoute.Queue
            or AppRoute.SongDetail
            or AppRoute.SongTools
            or AppRoute.AlbumDetail
            or AppRoute.ArtistDetail
            or AppRoute.PlaylistDetail
            or AppRoute.SettingsSection
            or AppRoute.Backup
            or AppRoute.Remote
            or AppRoute.Downloads
            or AppRoute.Batch
            or AppRoute.Online
            or AppRoute.Assistant
            or AppRoute.Statistics;
        return pushPage
            ? new SlideNavigationTransitionInfo { Effect = SlideNavigationTransitionEffect.FromRight }
            : new DrillInNavigationTransitionInfo();
    }

    public void GoBack()
    {
        if (_frame?.CanGoBack == true)
        {
            _frame.GoBack(new SlideNavigationTransitionInfo { Effect = SlideNavigationTransitionEffect.FromLeft });
        }
    }
}
