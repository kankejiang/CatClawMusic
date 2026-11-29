using CatClawMusic.Core.Abstractions;
using CatClawMusic.WinUI.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace CatClawMusic.WinUI.Views;

public sealed partial class LibraryDetailPage : Page
{
    public LibraryDetailViewModel ViewModel { get; }

    public LibraryDetailPage()
    {
        ViewModel = App.GetService<LibraryDetailViewModel>();
        InitializeComponent();
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        if (e.Parameter is LibraryDetailTarget target)
            await ViewModel.LoadAsync(target);
    }

    private void OnShowSongs(object sender, RoutedEventArgs e) => ViewModel.ShowTab(LibraryDetailTab.Songs);

    private void OnShowAlbums(object sender, RoutedEventArgs e) => ViewModel.ShowTab(LibraryDetailTab.Albums);

    private void OnSongClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is SongRow row) ViewModel.PlaySong(row);
    }

    private void OnAlbumClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is AlbumRow row) ViewModel.OpenAlbum(row);
    }

    private async void OnOpenArtist(object sender, RoutedEventArgs e)
        => await ViewModel.OpenCurrentArtistAsync();

    private async void OnFavoriteClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not SongRow row) return;
        await ViewModel.ToggleFavoriteAsync(row.Id);
    }

    private void OnAddAllToPlaylist(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement target) return;
        ShowPlaylistMenu(target, playlistId => ViewModel.AddAllToPlaylistAsync(playlistId));
    }

    private void OnAddSongToPlaylist(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement target || target.DataContext is not SongRow row) return;
        ShowPlaylistMenu(target, playlistId => ViewModel.AddSongToPlaylistAsync(row.Id, playlistId));
    }

    private void ShowPlaylistMenu(FrameworkElement target, Func<int, Task> add)
    {
        var flyout = new MenuFlyout();
        var playlists = ViewModel.State.Playlists;
        if (playlists.Count == 0)
        {
            flyout.Items.Add(new MenuFlyoutItem
            {
                Text = "还没有歌单，先去「歌单」页新建",
                IsEnabled = false,
            });
        }
        else
        {
            foreach (var playlist in playlists)
            {
                var item = new MenuFlyoutItem
                {
                    Text = $"{playlist.Name}  ·  {playlist.SongCount} 首",
                };
                int playlistId = playlist.Id;
                item.Click += async (_, _) => await add(playlistId);
                flyout.Items.Add(item);
            }
        }
        flyout.ShowAt(target);
    }
}
