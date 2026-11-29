using CatClawMusic.WinUI.ViewModels;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;

namespace CatClawMusic.WinUI.Views;

public sealed partial class QueuePage : Page
{
    private bool _historyTab;

    public QueueViewModel ViewModel { get; }

    public QueuePage()
    {
        ViewModel = App.GetService<QueueViewModel>();
        InitializeComponent();
        ViewModel.PropertyChanged += (_, _) => UpdateEmptyState();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        ShowTab(history: false);
    }

    private void OnQueueClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is QueueRow row) ViewModel.PlayAt(row.Index);
    }

    private async void OnHistoryClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is QueueRow row) await ViewModel.PlayHistoryAtAsync(row.Index);
    }

    private void OnRemoveClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: int songId }) ViewModel.Remove(songId);
    }

    private void OnMoveUpClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: QueueRow row }) ViewModel.MoveUp(row);
    }

    private void OnMoveDownClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: QueueRow row }) ViewModel.MoveDown(row);
    }

    private void OnQueueTabClick(object sender, RoutedEventArgs e) => ShowTab(history: false);

    private void OnHistoryTabClick(object sender, RoutedEventArgs e) => ShowTab(history: true);

    private void OnCycleModeClick(object sender, RoutedEventArgs e) => ViewModel.CycleMode();

    private void ShowTab(bool history)
    {
        _historyTab = history;
        QueueList.Visibility = history ? Visibility.Collapsed : Visibility.Visible;
        HistoryList.Visibility = history ? Visibility.Visible : Visibility.Collapsed;
        ClearQueueButton.Visibility = history ? Visibility.Collapsed : Visibility.Visible;
        QueueModeButton.Visibility = history ? Visibility.Collapsed : Visibility.Visible;
        SetTabAppearance();
        UpdateEmptyState();
    }

    private void SetTabAppearance()
    {
        var accent = (Brush)Application.Current.Resources["AccentBrush"];
        QueueTab.Background = _historyTab ? new SolidColorBrush(Colors.Transparent) : accent;
        HistoryTab.Background = _historyTab ? accent : new SolidColorBrush(Colors.Transparent);
        QueueTab.Opacity = _historyTab ? 0.72 : 1.0;
        HistoryTab.Opacity = _historyTab ? 1.0 : 0.72;
    }

    private void UpdateEmptyState()
    {
        if (QueueEmpty is null) return;
        QueueEmpty.Visibility = !_historyTab && ViewModel.State.Count == 0
            ? Visibility.Visible
            : Visibility.Collapsed;
        HistoryEmpty.Visibility = _historyTab && ViewModel.State.HistoryCount == 0
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private async void OnClearQueueClick(object sender, RoutedEventArgs e)
    {
        var dialog = new ContentDialog
        {
            Title = "清空播放队列？",
            Content = new TextBlock
            {
                Text = "会清空队列并停止当前播放；本地文件和历史记录不会删除。",
                TextWrapping = TextWrapping.Wrap,
            },
            PrimaryButtonText = "清空",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot,
            RequestedTheme = ElementTheme.Dark,
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary) ViewModel.ClearQueue();
    }
}
