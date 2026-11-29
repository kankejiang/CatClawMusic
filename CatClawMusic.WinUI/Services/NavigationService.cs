using CatClawMusic.Core.Abstractions;
using CatClawMusic.WinUI.Views;
using Microsoft.UI.Xaml.Controls;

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
        _frame.Navigate(pageType, parameter);
    }

    public void GoBack()
    {
        if (_frame?.CanGoBack == true) _frame.GoBack();
    }
}
