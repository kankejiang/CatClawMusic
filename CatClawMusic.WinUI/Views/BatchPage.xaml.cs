using CatClawMusic.WinUI.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace CatClawMusic.WinUI.Views;

public sealed partial class BatchPage : Page
{
    public BatchViewModel ViewModel { get; }

    public BatchPage()
    {
        ViewModel = App.GetService<BatchViewModel>();
        InitializeComponent();
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        await ViewModel.LoadAsync();
    }

    private void OnSongPickClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is BatchSongPickRow row)
            ViewModel.ToggleCommand.Execute(row);
    }

    private void OnOperationClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is string key)
            ViewModel.ChooseOperationCommand.Execute(key);
    }

    private void OnLyricsFormatClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is string key)
            ViewModel.ChooseLyricsFormatCommand.Execute(key);
    }

    private void OnOverwriteClick(object sender, RoutedEventArgs e)
        => ViewModel.ToggleOverwriteCommand.Execute(null);
}
