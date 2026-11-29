using CatClawMusic.Core.Backup;
using CatClawMusic.WinUI.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace CatClawMusic.WinUI.Views;

public sealed partial class BackupPage : Page
{
    public BackupViewModel ViewModel { get; }

    public BackupPage()
    {
        ViewModel = App.GetService<BackupViewModel>();
        InitializeComponent();
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        await ViewModel.LoadAsync();
    }

    private void OnSelectAllClick(object sender, RoutedEventArgs e) => ViewModel.SelectAll();

    private void OnItemToggle(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { Tag: string tag } check) return;
        BackupItems flag = tag switch
        {
            "playlists" => BackupItems.Playlists,
            "history" => BackupItems.PlayHistory,
            "favorites" => BackupItems.Favorites,
            "artists" => BackupItems.Artists,
            "covers" => BackupItems.ArtistCovers,
            _ => BackupItems.None,
        };
        if (flag == BackupItems.None) return;
        ViewModel.Toggle(flag, check.IsChecked == true);
    }

    private async void OnRestoreClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: BackupFileRow file }) return;
        var dialog = new ContentDialog
        {
            Title = "恢复备份",
            Content = $"将从 {file.Name} 恢复当前勾选的内容。\n已存在的同名歌单会跳过，收藏与播放记录会追加。",
            PrimaryButtonText = "恢复",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot,
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
            await ViewModel.RestoreAsync(file);
    }
}
