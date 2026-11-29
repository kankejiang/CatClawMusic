using CatClawMusic.WinUI.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace CatClawMusic.WinUI.Views;

public sealed partial class LibraryPage : Page
{
    public LibraryViewModel ViewModel { get; }

    public LibraryPage()
    {
        ViewModel = App.GetService<LibraryViewModel>();
        InitializeComponent();
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        if (e.Parameter is LibraryTab tab) ViewModel.ShowTab(tab);
        sortChangedReady = true;
        await ViewModel.RefreshAsync();
    }

    private void OnBack(object sender, RoutedEventArgs e)
    {
        if (Frame.CanGoBack) Frame.GoBack();
    }

    private void OnShowSongs(object sender, RoutedEventArgs e) => ViewModel.ShowTab(LibraryTab.Songs);

    private void OnShowAlbums(object sender, RoutedEventArgs e) => ViewModel.ShowTab(LibraryTab.Albums);

    private void OnShowArtists(object sender, RoutedEventArgs e) => ViewModel.ShowTab(LibraryTab.Artists);

    private void OnShowFavorites(object sender, RoutedEventArgs e) => ViewModel.ShowTab(LibraryTab.Favorites);

    private void OnShowRecent(object sender, RoutedEventArgs e) => ViewModel.ShowTab(LibraryTab.Recent);

    private void OnSearchTextChanged(object sender, TextChangedEventArgs e)
        => ViewModel.SetQuery(SearchBox.Text);

    private void OnSortChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sortChangedReady && SortBox.SelectedItem is ComboBoxItem { Tag: string tag })
            ViewModel.SetSortTag(tag);
    }

    private bool sortChangedReady;

    private void OnSongClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is SongRow row) ViewModel.PlaySong(row);
    }

    private void OnAlbumClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is AlbumRow row) ViewModel.OpenAlbum(row);
    }

    private void OnArtistClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is ArtistRow row) ViewModel.OpenArtist(row);
    }

    private async void OnFavoriteClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not SongRow row) return;
        await ViewModel.ToggleFavoriteAsync(row.Id);
    }

    private void OnAddToPlaylistClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.DataContext is not SongRow row) return;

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
                item.Click += async (_, _) => await ViewModel.AddSongToPlaylistAsync(row.Id, playlistId);
                flyout.Items.Add(item);
            }
        }
        flyout.ShowAt(button);
    }
}
