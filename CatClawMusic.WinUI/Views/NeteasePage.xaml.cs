using CatClawMusic.WinUI.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace CatClawMusic.WinUI.Views;

public sealed partial class NeteasePage : Page
{
    private bool _ready;

    public NeteaseViewModel ViewModel { get; }

    public NeteasePage()
    {
        ViewModel = App.GetService<NeteaseViewModel>();
        InitializeComponent();
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        await ViewModel.LoadAsync();
        SelectTab(0);
        // 从全局搜索的「在线歌单」跳进来：参数是歌单 id，加载完顺手打开并切到搜索结果。
        if (e.Parameter is string playlistId && playlistId.Length > 0)
        {
            await ViewModel.OpenPlaylistAsync(playlistId);
            SelectTab(1);
        }
        _ready = true;
    }

    /// <summary>Android HubTabsBar：0 推荐 / 1 搜索 / 2 歌单 / 3 我的。</summary>
    private void SelectTab(int index)
    {
        TabRecommend.IsChecked = index == 0;
        TabSearch.IsChecked = index == 1;
        TabPlaylist.IsChecked = index == 2;
        TabMine.IsChecked = index == 3;
        PanelRecommend.Visibility = index == 0 ? Visibility.Visible : Visibility.Collapsed;
        PanelSearch.Visibility = index == 1 ? Visibility.Visible : Visibility.Collapsed;
        PanelPlaylist.Visibility = index == 2 ? Visibility.Visible : Visibility.Collapsed;
        PanelMine.Visibility = index == 3 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnTabClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string tag } && int.TryParse(tag, out int index))
            SelectTab(index);
    }

    private void OnBack(object sender, RoutedEventArgs e)
    {
        if (Frame.CanGoBack) Frame.GoBack();
    }

    private void OnGoMineTab(object sender, RoutedEventArgs e) => SelectTab(3);

    private void OnGoPlaylistTab(object sender, RoutedEventArgs e) => SelectTab(2);

    private void OnGoSearchTab(object sender, RoutedEventArgs e) => SelectTab(1);

    private async void OnCookieLoginClick(object sender, RoutedEventArgs e)
        => await ViewModel.LoginCookieAsync(CookieBox.Text);

    private async void OnPasswordLoginClick(object sender, RoutedEventArgs e)
        => await ViewModel.LoginPasswordAsync(PhoneBox.Text, PasswordBox.Password);

    private async void OnSendSmsClick(object sender, RoutedEventArgs e)
        => await ViewModel.SendSmsAsync(PhoneBox.Text);

    private async void OnSmsLoginClick(object sender, RoutedEventArgs e)
        => await ViewModel.LoginSmsAsync(PhoneBox.Text, SmsBox.Text);

    private async void OnLogoutClick(object sender, RoutedEventArgs e)
        => await ViewModel.LogoutAsync();

    private async void OnSearchSongsClick(object sender, RoutedEventArgs e)
    {
        await ViewModel.SearchSongsAsync(SearchBox.Text);
        SelectTab(1);
    }

    private async void OnSearchPlaylistsClick(object sender, RoutedEventArgs e)
    {
        await ViewModel.SearchPlaylistsAsync(SearchBox.Text);
        if (ViewModel.State.Playlists.Count > 0) SelectTab(2);
    }

    private async void OnFmClick(object sender, RoutedEventArgs e)
    {
        await ViewModel.LoadPrivateFmAsync();
        if (ViewModel.State.Tracks.Count > 0) SelectTab(1);
    }

    private async void OnOpenPlaylistLinkClick(object sender, RoutedEventArgs e)
    {
        await ViewModel.OpenPlaylistLinkAsync(PlaylistLinkBox.Text);
        SelectTab(1);
    }

    /// <summary>链接框 → 导入本地歌单（不先打开，直接导入并播放可离线/本地优先）。</summary>
    private async void OnImportPlaylistLinkClick(object sender, RoutedEventArgs e)
        => await ViewModel.ImportPlaylistLinkAsync(PlaylistLinkBox.Text);

    private async void OnImportPlaylistClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string id })
            await ViewModel.ImportPlaylistAsync(id);
    }

    private async void OnFmModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready) return;
        if (e.AddedItems.Count > 0 && e.AddedItems[0] is FmModeChoice choice)
        {
            ViewModel.SelectedFmMode = choice;
            await ViewModel.LoadPrivateFmAsync();
        }
    }

    private async void OnPlaylistClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string id })
        {
            await ViewModel.OpenPlaylistAsync(id);
            SelectTab(1);
        }
    }

    private async void OnPlayTrackClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: OnlineTrackRow row })
            await ViewModel.PlayTrackAsync(row.Track);
    }
}
