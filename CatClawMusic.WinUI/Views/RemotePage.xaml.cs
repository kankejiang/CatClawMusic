using CatClawMusic.Core.Models;
using CatClawMusic.WinUI.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace CatClawMusic.WinUI.Views;

public sealed partial class RemotePage : Page
{
    private bool _ready;
    private int _editingId;
    private ProtocolType _lastProtocol = ProtocolType.Navidrome;
    private bool _lastHttps;

    public RemoteViewModel ViewModel { get; }

    public RemotePage()
    {
        ViewModel = App.GetService<RemoteViewModel>();
        InitializeComponent();
    }

    private void OnBack(object sender, RoutedEventArgs e)
    {
        if (Frame.CanGoBack) Frame.GoBack();
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _ready = false;
        await ViewModel.LoadAsync();
        FillForm(ViewModel.NewForm());
        _ready = true;
    }

    private static int IdOf(object sender) =>
        sender is FrameworkElement { Tag: int id } ? id : 0;

    private void FillForm(RemoteFormSnapshot form)
    {
        _editingId = form.EditingId;
        NameBox.Text = form.Name;
        HostBox.Text = form.Host;
        PortBox.Text = form.PortText;
        BasePathBox.Text = form.BasePath;
        UserBox.Text = form.UserName;
        PasswordBox.Password = form.Password;
        ProtocolBox.SelectedIndex = form.Protocol switch
        {
            ProtocolType.WebDAV => 0,
            ProtocolType.Navidrome => 1,
            _ => 2,
        };
        HttpsToggle.IsOn = form.UseHttps;
        HttpsToggle.IsEnabled = form.Protocol != ProtocolType.SMB;
        FormTitle.Text = form.FormTitle;
        _lastProtocol = form.Protocol;
        _lastHttps = form.UseHttps;
    }

    private RemoteFormDraft ReadForm()
    {
        var protocol = ProtocolFromIndex(ProtocolBox.SelectedIndex);
        return new RemoteFormDraft(
            NameBox.Text,
            protocol,
            HostBox.Text,
            PortBox.Text,
            BasePathBox.Text,
            UserBox.Text,
            PasswordBox.Password,
            HttpsToggle.IsOn,
            _editingId);
    }

    private static ProtocolType ProtocolFromIndex(int index) => index switch
    {
        1 => ProtocolType.Navidrome,
        2 => ProtocolType.SMB,
        _ => ProtocolType.WebDAV,
    };

    private async void OnSaveClick(object sender, RoutedEventArgs e)
    {
        await ViewModel.SaveAsync(ReadForm());
        if (ViewModel.State.EditingId > 0)
        {
            _editingId = ViewModel.State.EditingId;
            FormTitle.Text = $"编辑 · {NameBox.Text.Trim()}";
        }
    }

    private async void OnTestFormClick(object sender, RoutedEventArgs e)
        => await ViewModel.TestAsync(ReadForm());

    private void OnNewClick(object sender, RoutedEventArgs e)
        => FillForm(ViewModel.NewForm());

    private void OnProtocolChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready) return;
        var next = ProtocolFromIndex(ProtocolBox.SelectedIndex);
        int oldDefault = ViewModel.DefaultPort(_lastProtocol, _lastHttps);
        int nextDefault = ViewModel.DefaultPort(next, HttpsToggle.IsOn);
        if (PortBox.Text.Trim().Length == 0 || PortBox.Text.Trim() == oldDefault.ToString())
            PortBox.Text = nextDefault.ToString();
        HttpsToggle.IsEnabled = next != ProtocolType.SMB;
        if (next == ProtocolType.SMB) HttpsToggle.IsOn = false;
        _lastProtocol = next;
    }

    private void OnHttpsChanged(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        int oldDefault = ViewModel.DefaultPort(_lastProtocol, _lastHttps);
        int nextDefault = ViewModel.DefaultPort(_lastProtocol, HttpsToggle.IsOn);
        if (PortBox.Text.Trim() == oldDefault.ToString())
            PortBox.Text = nextDefault.ToString();
        _lastHttps = HttpsToggle.IsOn;
    }

    private async void OnTestRowClick(object sender, RoutedEventArgs e)
        => await ViewModel.TestConnectionAsync(IdOf(sender));

    private async void OnImportRowClick(object sender, RoutedEventArgs e)
    {
        int id = IdOf(sender);
        if (id > 0) await ViewModel.ImportAsync(id);
    }

    private async void OnBackfillRowClick(object sender, RoutedEventArgs e)
    {
        int id = IdOf(sender);
        if (id > 0) await ViewModel.BackfillAsync(id);
    }

    private void OnEditRowClick(object sender, RoutedEventArgs e)
    {
        int id = IdOf(sender);
        if (id > 0) FillForm(ViewModel.FormFor(id));
    }

    private async void OnToggleRowClick(object sender, RoutedEventArgs e)
        => await ViewModel.ToggleAsync(IdOf(sender));

    private async void OnDeleteRowClick(object sender, RoutedEventArgs e)
    {
        int id = IdOf(sender);
        if (id <= 0) return;
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "删除这个连接？",
            Content = "只删除连接配置，不会删除已经导入的歌曲。",
            PrimaryButtonText = "删除",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close,
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
            await ViewModel.DeleteAsync(id);
    }
}
