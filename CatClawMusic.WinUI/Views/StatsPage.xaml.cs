using System.ComponentModel;
using CatClawMusic.WinUI.ViewModels;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;

namespace CatClawMusic.WinUI.Views;

public sealed partial class StatsPage : Page
{
    public StatsViewModel ViewModel { get; }

    public StatsPage()
    {
        ViewModel = App.GetService<StatsViewModel>();
        InitializeComponent();
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        ViewModel.PropertyChanged += OnViewModelPropertyChanged;
        await ViewModel.LoadAsync();
        UpdateRangeChips();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        ViewModel.PropertyChanged -= OnViewModelPropertyChanged;
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(StatsViewModel.State))
            UpdateRangeChips();
    }

    private void UpdateRangeChips()
    {
        Brush active = (Brush)Application.Current.Resources["AppAccentBrush"];
        Brush idle = (Brush)Application.Current.Resources["AppSurfaceSunkenBrush"];
        (ToggleButton Button, bool On)[] chips =
        [
            (RangeWeek, ViewModel.IsWeek),
            (RangeMonth, ViewModel.IsMonth),
            (RangeAll, ViewModel.IsAll),
        ];
        foreach ((ToggleButton button, bool on) in chips)
        {
            button.IsChecked = on;
            button.Background = on ? active : idle;
        }
    }

    private void OnBack(object sender, RoutedEventArgs e)
    {
        if (Frame.CanGoBack) Frame.GoBack();
    }

    private async void OnRecentClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is StatsSongRow row)
            await ViewModel.PlayRecentAsync(row.Id);
    }
}
