using CatClawMusic.WinUI.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace CatClawMusic.WinUI.Views;

public sealed partial class PlaylistPage : Page
{
    public PlaylistViewModel ViewModel { get; }

    public PlaylistPage()
    {
        ViewModel = App.GetService<PlaylistViewModel>();
        InitializeComponent();
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        await ViewModel.RefreshAsync();
    }

    private async void OnCreate(object sender, RoutedEventArgs e)
    {
        bool created = await ViewModel.CreateAsync(NameBox.Text);
        if (created) NameBox.Text = "";
    }

    private void OnToggleCreate(object sender, RoutedEventArgs e)
    {
        bool show = CreateRow.Visibility != Visibility.Visible;
        CreateRow.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        CreateGlyph.Glyph = show ? "\uE711" : "\uE710";
        if (show) NameBox.Focus(FocusState.Programmatic);
    }

    private void OnPlaylistClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is PlaylistRow row) ViewModel.OpenPlaylist(row);
    }

    private void OnMoreClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement target || target.DataContext is not PlaylistRow row) return;

        var flyout = new MenuFlyout();
        var rename = new MenuFlyoutItem { Text = "重命名" };
        rename.Click += async (_, _) => await RenameAsync(row);
        var delete = new MenuFlyoutItem { Text = "删除" };
        delete.Click += async (_, _) => await DeleteAsync(row);
        flyout.Items.Add(rename);
        flyout.Items.Add(delete);
        flyout.ShowAt(target);
    }

    private async Task RenameAsync(PlaylistRow row)
    {
        var input = new TextBox
        {
            Text = row.Name,
            SelectionStart = row.Name.Length,
            MinWidth = 280,
        };
        var dialog = new ContentDialog
        {
            Title = "重命名歌单",
            Content = input,
            PrimaryButtonText = "保存",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot,
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
            await ViewModel.RenameAsync(row.Id, input.Text);
    }

    private async Task DeleteAsync(PlaylistRow row)
    {
        var dialog = new ContentDialog
        {
            Title = "删除歌单",
            Content = $"确定删除「{row.Name}」？歌单里的歌曲不会从曲库删除。",
            PrimaryButtonText = "删除",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot,
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
            await ViewModel.DeleteAsync(row.Id);
    }
}
