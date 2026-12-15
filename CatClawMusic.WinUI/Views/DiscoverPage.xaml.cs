using CatClawMusic.Core.Abstractions;
using CatClawMusic.WinUI.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Navigation;

namespace CatClawMusic.WinUI.Views;

/// <summary>Android 发现页横屏舞台：每日推荐主卡 + 四入口 + 歌曲/专辑/艺人推荐货架。</summary>
public sealed partial class DiscoverPage : Page
{
    public DiscoverViewModel ViewModel { get; }

    public DiscoverPage()
    {
        ViewModel = App.GetService<DiscoverViewModel>();
        InitializeComponent();
        SearchList.ItemsSource = ViewModel.SearchResults;
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        await ViewModel.RefreshAsync();
        UpdateSearchEmpty();
    }

    /// <summary>供 Shell 标题栏全局搜索调用：填入关键词并聚焦搜索框。</summary>
    public void FocusSearch(string query)
    {
        SearchBox.Text = query;
        SearchBox.Focus(FocusState.Programmatic);
    }
    private void OnSearchLoaded(object sender, RoutedEventArgs e)
        => SearchBox.Focus(FocusState.Programmatic);

    private void OnSearchTextChanged(object sender, TextChangedEventArgs e)
    {
        ViewModel.SetQuery(SearchBox.Text);
        UpdateSearchEmpty();
    }

    private void UpdateSearchEmpty()
    {
        if (SearchEmpty is null || SearchList is null) return;
        bool empty = ViewModel.Query.Trim().Length > 0
                     && ViewModel.SearchResults.Count == 0
                     && !ViewModel.HasSearchAlbums
                     && !ViewModel.HasSearchArtists
                     && !ViewModel.HasSearchOnline
                     && !ViewModel.HasSearchOnlinePlaylists
                     && !ViewModel.SearchOnlineLoading;
        SearchEmpty.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnSearchKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != Windows.System.VirtualKey.Escape) return;
        e.Handled = true;
        OnCloseSearch(sender, e);
    }
    private void OnCloseSearch(object sender, RoutedEventArgs e)
    {
        ViewModel.RememberSearch(ViewModel.Query);
        ViewModel.CloseSearchCommand.Execute(null);
        SearchBox.Text = "";
        UpdateSearchEmpty();
    }

    private void OnOnlinePlaylistClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is OnlineSearchPlaylistRow row) ViewModel.OpenOnlinePlaylist(row);
    }

    private async void OnOnlineResultClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is OnlineSearchRow row) await ViewModel.PlayOnlineAsync(row);
    }

    private void OnSearchResultClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is SongRow row)
        {
            ViewModel.RememberSearch(ViewModel.Query);
            ViewModel.PlaySongCommand.Execute(row);
        }
    }

    /// <summary>点历史词条：回填搜索框并立即搜索。</summary>
    private void OnHistoryClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not string query) return;
        ViewModel.UseSearchHistoryCommand.Execute(query);
        SearchBox.Text = query;
        SearchBox.SelectionStart = query.Length;
        SearchBox.Focus(FocusState.Programmatic);
        UpdateSearchEmpty();
    }

    private void OnHeroPlay(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is SongRow row)
            ViewModel.PlaySongCommand.Execute(row);
        else
            ViewModel.PlayHeroCommand.Execute(null);
    }

    private async void OnRefresh(object sender, RoutedEventArgs e)
        => await ViewModel.RefreshAsync();

    private void OnSongClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is SongRow row)
            ViewModel.PlaySongCommand.Execute(row);
    }

    private void OnAlbumClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is AlbumRow row)
        {
            if (ViewModel.SearchOpen) ViewModel.RememberSearch(ViewModel.Query);
            ViewModel.OpenAlbumCommand.Execute(row);
        }
    }

    private void OnArtistClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is ArtistRow row)
        {
            if (ViewModel.SearchOpen) ViewModel.RememberSearch(ViewModel.Query);
            ViewModel.OpenArtistCommand.Execute(row);
        }
    }

    private void OnOpenSongs(object sender, RoutedEventArgs e)
        => ViewModel.OpenSongsCommand.Execute(null);

    private void OnOpenAlbums(object sender, RoutedEventArgs e)
        => ViewModel.OpenAlbumsCommand.Execute(null);

    private void OnOpenArtists(object sender, RoutedEventArgs e)
        => ViewModel.OpenArtistsCommand.Execute(null);
    private void OnOpenAssistant(object sender, RoutedEventArgs e)
        => ViewModel.OpenAssistantCommand.Execute(null);

    private void OnOpenCurrentRail(object sender, RoutedEventArgs e)
    {
        switch (ViewModel.RailTab)
        {
            case 0: ViewModel.OpenSongsCommand.Execute(null); break;
            case 1: ViewModel.OpenAlbumsCommand.Execute(null); break;
            default: ViewModel.OpenArtistsCommand.Execute(null); break;
        }
    }
}
