using CatClawMusic.WinUI.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace CatClawMusic.WinUI.Views;

/// <summary>Android LibraryScreen 横屏资料库枢纽：左栏统计/入口，右栏资料库/工具/最近添加。</summary>
public sealed partial class LibraryHubPage : Page
{
    public LibraryHubViewModel ViewModel { get; }

    public LibraryHubPage()
    {
        ViewModel = App.GetService<LibraryHubViewModel>();
        InitializeComponent();
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        await ViewModel.RefreshAsync();
    }

    private void OnOpenSongs(object sender, RoutedEventArgs e) => ViewModel.OpenList(LibraryTab.Songs);
    private void OnOpenAlbums(object sender, RoutedEventArgs e) => ViewModel.OpenList(LibraryTab.Albums);
    private void OnOpenArtists(object sender, RoutedEventArgs e) => ViewModel.OpenList(LibraryTab.Artists);
    private void OnOpenFavorites(object sender, RoutedEventArgs e) => ViewModel.OpenList(LibraryTab.Favorites);
    private void OnOpenRecent(object sender, RoutedEventArgs e) => ViewModel.OpenList(LibraryTab.Recent);
    private void OnOpenStats(object sender, RoutedEventArgs e) => ViewModel.OpenStats();
    private void OnOpenRemote(object sender, RoutedEventArgs e) => ViewModel.OpenRemote();
    private void OnOpenNetease(object sender, RoutedEventArgs e) => ViewModel.OpenNetease();
    private void OnOpenDownloads(object sender, RoutedEventArgs e) => ViewModel.OpenDownloads();
    private void OnOpenBatch(object sender, RoutedEventArgs e) => ViewModel.OpenBatch();

    private async void OnScan(object sender, RoutedEventArgs e) => await ViewModel.ScanAsync();

    private void OnRecentSongClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is SongRow row)
            ViewModel.PlaySongById(row.Id);
    }
}
