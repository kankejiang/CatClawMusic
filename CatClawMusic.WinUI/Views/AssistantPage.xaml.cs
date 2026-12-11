using CatClawMusic.WinUI.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using System.Collections.Specialized;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;

namespace CatClawMusic.WinUI.Views;

public sealed partial class AssistantPage : Page
{
    public AssistantPage()
    {
        ViewModel = App.GetService<AssistantViewModel>();
        InitializeComponent();
        Loaded += OnLoaded;
        ViewModel.Messages.CollectionChanged += OnMessagesChanged;
        Unloaded += (_, _) => ViewModel.Messages.CollectionChanged -= OnMessagesChanged;
    }

    public AssistantViewModel ViewModel { get; }

    private async void OnSpeakClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not AiChatRow row) return;
        await ViewModel.SpeakAsync(row.Text);
    }

    private void OnCopyMessageClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not AiChatRow row) return;
        try
        {
            var package = new DataPackage();
            package.SetText(row.Text ?? "");
            Clipboard.SetContent(package);
        }
        catch
        {
            // 剪贴板被占用时忽略。
        }
    }

    private async void OnRegenerateClick(object sender, RoutedEventArgs e)
    {
        await ViewModel.RegenerateCommand.ExecuteAsync(null);
    }

    private void OnRemoveAttachmentClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is ChatAttachmentRow row) ViewModel.RemoveAttachment(row);
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
        => await ViewModel.LoadAsync();

    private void OnMessagesChanged(object? sender, NotifyCollectionChangedEventArgs e)
        => DispatcherQueue.TryEnqueue(() => MessageScroll.ChangeView(null, MessageScroll.ScrollableHeight, null));

    private void OnInputKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Enter) return;
        e.Handled = true;
        ViewModel.SendCommand.Execute(null);
    }

    private async void OnChatLinkClick(object sender, RoutedEventArgs e)
    {
        if (sender is HyperlinkButton { Tag: string url } && Uri.TryCreate(url, UriKind.Absolute, out var uri))
            await Launcher.LaunchUriAsync(uri);
    }

    /// <summary>点击歌曲卡片 → 播放意图（View 不直接碰播放器）。</summary>
    private async void OnChatSongClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: int songId })
            await ViewModel.PlaySongAsync(songId);
    }
}
