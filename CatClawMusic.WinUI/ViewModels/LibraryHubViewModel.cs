using CatClawMusic.Core.Abstractions;

namespace CatClawMusic.WinUI.ViewModels;

/// <summary>
/// 资料库枢纽页 VM。与音乐库列表共享同一套曲库状态与扫描/播放逻辑，
/// 仅作为页面身份承接 Android LibraryScreen 的入口导航。
/// </summary>
public sealed class LibraryHubViewModel : LibraryViewModel
{
    public LibraryHubViewModel(
        ILibraryRepository library,
        IPlaybackService playback,
        INavigationService navigation,
        IFavoriteRepository favorites,
        IHistoryRepository history,
        IPlaylistRepository playlists,
        IMusicScanService scanner,
        ISettingsStore settings)
        : base(library, playback, navigation, favorites, history, playlists, scanner, settings)
    {
    }
}
