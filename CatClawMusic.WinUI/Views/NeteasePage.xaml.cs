using CatClawMusic.WinUI.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace CatClawMusic.WinUI.Views;

public sealed partial class NeteasePage : Page
{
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
        // 从全局搜索的「在线歌单」跳进来：参数是歌单 id，加载完顺手打开。
        if (e.Parameter is string playlistId && playlistId.Length > 0)
        {
            await ViewModel.OpenPlaylistAsync(playlistId);
        }
    }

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
        => await ViewModel.SearchSongsAsync(SearchBox.Text);

    private async void OnSearchPlaylistsClick(object sender, RoutedEventArgs e)
        => await ViewModel.SearchPlaylistsAsync(SearchBox.Text);

    private async void OnFmClick(object sender, RoutedEventArgs e)
        => await ViewModel.LoadPrivateFmAsync();

    private async void OnOpenPlaylistLinkClick(object sender, RoutedEventArgs e)
        => await ViewModel.OpenPlaylistLinkAsync(PlaylistLinkBox.Text);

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
        if (e.AddedItems.Count > 0 && e.AddedItems[0] is FmModeChoice choice)
        {
            ViewModel.SelectedFmMode = choice;
            await ViewModel.LoadPrivateFmAsync();
        }
    }

    private async void OnPlaylistClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string id })
            await ViewModel.OpenPlaylistAsync(id);
    }

    private async void OnPlayTrackClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: OnlineTrackRow row })
            await ViewModel.PlayTrackAsync(row.Track);
    }
}
