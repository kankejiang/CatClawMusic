using System.Diagnostics;
using CatClawMusic.Core.Abstractions;
using CatClawMusic.WinUI.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace CatClawMusic.WinUI.Views;

public sealed partial class DownloadsPage : Page
{
    public DownloadsViewModel ViewModel { get; }

    public DownloadsPage()
    {
        ViewModel = App.GetService<DownloadsViewModel>();
        InitializeComponent();
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        await ViewModel.InitializeAsync();
        await ViewModel.RefreshAsync();
    }

    private async void OnCycleSpeedLimit(object sender, RoutedEventArgs e) => await ViewModel.CycleSpeedLimitAsync();

    private async void OnCycleConcurrency(object sender, RoutedEventArgs e) => await ViewModel.CycleConcurrencyAsync();

    private void OnBack(object sender, RoutedEventArgs e) => ViewModel.GoBack();

    private async void OnRefresh(object sender, RoutedEventArgs e) => await ViewModel.RefreshAsync();

    private void OnOpenFolder(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(ViewModel.DirectoryPath);
        Process.Start(new ProcessStartInfo
        {
            FileName = ViewModel.DirectoryPath,
            UseShellExecute = true,
        });
    }

    private void OnOpenFile(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is DownloadFileRow row)
        {
            Process.Start(new ProcessStartInfo { FileName = row.Path, UseShellExecute = true });
        }
    }

    private async void OnDelete(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is DownloadFileRow row)
            await ViewModel.DeleteAsync(row);
    }
}
