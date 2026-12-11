using CatClawMusic.WinUI.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace CatClawMusic.WinUI.Views;

public sealed partial class SettingsPage : Page
{
    public SettingsViewModel ViewModel { get; }

    public SettingsPage()
    {
        ViewModel = App.GetService<SettingsViewModel>();
        InitializeComponent();
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        await ViewModel.LoadAsync();
    }

    private void OnAppearanceClick(object sender, RoutedEventArgs e)
        => ViewModel.OpenSectionCommand.Execute("appearance");
    private void OnDesktopLyricClick(object sender, RoutedEventArgs e)
        => ViewModel.OpenSectionCommand.Execute("desktop-lyric");
    private void OnLocalMusicClick(object sender, RoutedEventArgs e)
        => ViewModel.OpenSectionCommand.Execute("local-music");
    private void OnGeneralClick(object sender, RoutedEventArgs e)
        => ViewModel.OpenSectionCommand.Execute("general");
    private void OnNetworkSyncClick(object sender, RoutedEventArgs e)
        => ViewModel.OpenSectionCommand.Execute("network-sync");

    private void OnLyricRulesClick(object sender, RoutedEventArgs e)
        => ViewModel.OpenSectionCommand.Execute("lyric-rules");

    private void OnPluginsClick(object sender, RoutedEventArgs e)
        => ViewModel.OpenSectionCommand.Execute("plugins");
    private void OnAiClick(object sender, RoutedEventArgs e)
        => ViewModel.OpenSectionCommand.Execute("ai");
    private void OnDiagnosticClick(object sender, RoutedEventArgs e)
        => ViewModel.OpenSectionCommand.Execute("diagnostic");
    private void OnAboutClick(object sender, RoutedEventArgs e)
        => ViewModel.OpenSectionCommand.Execute("about");
}
