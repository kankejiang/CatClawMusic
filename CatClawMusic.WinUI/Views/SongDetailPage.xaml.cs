using CatClawMusic.Core.Abstractions;
using CatClawMusic.WinUI.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Windows.ApplicationModel.DataTransfer;

namespace CatClawMusic.WinUI.Views;

/// <summary>Android SongDetailScreen 的横屏三栏版：封面 / 歌词 / 歌曲信息。</summary>
public sealed partial class SongDetailPage : Page
{
    public SongDetailViewModel ViewModel { get; }

    public SongDetailPage()
    {
        ViewModel = App.GetService<SongDetailViewModel>();
        InitializeComponent();
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        int songId = e.Parameter is int id ? id : 0;
        await ViewModel.LoadAsync(songId);
    }

    private void OnBack(object sender, RoutedEventArgs e) => ViewModel.GoBack();

    private void OnMore(object sender, RoutedEventArgs e)
    {
        var flyout = new MenuFlyout();

        var play = new MenuFlyoutItem { Text = "播放此曲" };
        play.Click += async (_, _) => await ViewModel.PlayAsync();
        flyout.Items.Add(play);

        var copy = new MenuFlyoutItem { Text = "复制文件路径" };
        copy.Click += (_, _) =>
        {
            var package = new DataPackage();
            package.SetText(ViewModel.State.FilePath);
            Clipboard.SetContent(package);
        };
        flyout.Items.Add(copy);

        if (sender is FrameworkElement anchor) flyout.ShowAt(anchor);
    }

    private void OnLyricsMatch(object sender, RoutedEventArgs e) => ViewModel.OpenTools(SongToolsMode.Lyrics);

    private void OnCoverMatch(object sender, RoutedEventArgs e) => ViewModel.OpenTools(SongToolsMode.Cover);

    private void OnEditTags(object sender, RoutedEventArgs e) => ViewModel.OpenTools(SongToolsMode.Tags);
}
