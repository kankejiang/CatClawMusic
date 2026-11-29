using CatClawMusic.WinUI.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using System.ComponentModel;

namespace CatClawMusic.WinUI.Views;

public sealed partial class FullLyricsPage : Page
{
    private int _lastActiveIndex = -2;

    public FullLyricsViewModel ViewModel { get; }

    public FullLyricsPage()
    {
        ViewModel = App.GetService<FullLyricsViewModel>();
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        await ViewModel.RefreshAsync();
        ScrollToActive();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        ViewModel.PropertyChanged += OnViewModelPropertyChanged;
        _lastActiveIndex = ViewModel.State.ActiveIndex;
        ScrollToActive();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
        => ViewModel.PropertyChanged -= OnViewModelPropertyChanged;

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(FullLyricsViewModel.State)) return;
        if (_lastActiveIndex == ViewModel.State.ActiveIndex) return;
        _lastActiveIndex = ViewModel.State.ActiveIndex;
        ScrollToActive();
    }

    private void ScrollToActive()
    {
        int index = ViewModel.State.ActiveIndex;
        if (index < 0 || index >= ViewModel.State.Lines.Count) return;
        var row = ViewModel.State.Lines[index];
        DispatcherQueue.TryEnqueue(() =>
        {
            try { LyricsList.ScrollIntoView(row, ScrollIntoViewAlignment.Leading); }
            catch { /* 行尚未实现时下一 tick 会再试 */ }
        });
    }

    private void OnLyricClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is LyricRow row) ViewModel.SeekTo(row.StartMs / 1000.0);
    }
}
