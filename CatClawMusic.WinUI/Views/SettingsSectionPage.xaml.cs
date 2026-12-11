using System.Diagnostics;
using CatClawMusic.WinUI.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Navigation;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;

namespace CatClawMusic.WinUI.Views;

public sealed partial class SettingsSectionPage : Page
{
    private bool _ready;
    private bool _presetSync;

    public SettingsSectionViewModel ViewModel { get; }

    public SettingsSectionPage()
    {
        ViewModel = App.GetService<SettingsSectionViewModel>();
        InitializeComponent();
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _ready = false;
        await ViewModel.LoadAsync(e.Parameter as string);

        // 先把控件状态同步好，再解禁事件：LoadAsync 里的程序化赋值不该反过来再调一次 VM。
        SyncPreset();
        SyncAi();
        _ready = true;
    }

    private void SyncPreset()
    {
        if (EqPresetCombo is null) return;
        _presetSync = true;
        var options = ViewModel.Settings.State.PresetOptions;
        EqPresetCombo.SelectedItem = options.FirstOrDefault(x => x.Key == ViewModel.Settings.State.EqualizerPreset)
            ?? options.FirstOrDefault();
        _presetSync = false;
    }

    /// <summary>AI 面板里两个不绑 SelectedIndex 的下拉（工具轮次/推理力度）在装载后补一次选中。</summary>
    private void SyncAi()
    {
        if (AiToolRoundCombo is not null) AiToolRoundCombo.SelectedIndex = ViewModel.AiToolRoundsIndex;
        if (AiReasoningCombo is not null) AiReasoningCombo.SelectedIndex = ViewModel.AiReasoningIndex;
    }

    private void OnVolumeChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_ready) ViewModel.SetVolume(e.NewValue);
    }

    private async void OnVolumeReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_ready) await ViewModel.CommitVolumeAsync();
    }

    private void OnEqualizerToggled(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        ViewModel.SetEqualizerEnabled((sender as ToggleSwitch)?.IsOn == true);
    }

    private void OnEqualizerGainChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (!_ready) return;
        if (sender is Slider slider && int.TryParse(slider.Tag?.ToString(), out int index))
            ViewModel.PreviewGain(index, e.NewValue);
    }

    private async void OnEqualizerGainReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_ready) await ViewModel.CommitEqualizerAsync();
    }

    private async void OnEqualizerPresetChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready || _presetSync) return;
        if (EqPresetCombo.SelectedItem is EqualizerPresetRow row)
            await ViewModel.SelectPresetAsync(row.Key);
    }

    private async void OnLanguageChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready) return;
        if (LanguageCombo.SelectedValue is string tag && tag != ViewModel.Settings.State.AppLanguage)
            await ViewModel.Settings.SetLanguageAsync(tag);
    }

    private async void OnEqualizerResetClick(object sender, RoutedEventArgs e)
    {
        if (_ready) await ViewModel.ResetEqualizerAsync();
    }

    private void OnBassBoostChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_ready) ViewModel.PreviewSoundEffects((int)e.NewValue, null);
    }

    private void OnLoudnessChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_ready) ViewModel.PreviewSoundEffects(null, (int)e.NewValue);
    }

    private async void OnSoundEffectsReleased(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        if (_ready) await ViewModel.CommitSoundEffectsAsync();
    }

    private async void OnSpatialToggled(object sender, RoutedEventArgs e)
    {
        if (_ready) await ViewModel.SetSpatialEnabledAsync((sender as ToggleSwitch)?.IsOn == true);
    }

    private async void OnCrossfadeToggled(object sender, RoutedEventArgs e)
    {
        if (_ready) await ViewModel.SetCrossfadeEnabledAsync((sender as ToggleSwitch)?.IsOn == true);
    }

    private void OnCrossfadeSecondsChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_ready) ViewModel.PreviewCrossfadeSeconds(e.NewValue);
    }

    private async void OnCrossfadeSecondsReleased(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        if (_ready) await ViewModel.CommitCrossfadeSecondsAsync();
    }

    private void OnTtsToggled(object sender, RoutedEventArgs e)
    {
        if (ViewModel is null) return;
        ViewModel.TtsEnabled = (sender as ToggleSwitch)?.IsOn == true;
        _ = ViewModel.SaveTtsCommand.ExecuteAsync(null);
    }

    private void OnTtsVoiceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ViewModel is null) return;
        if ((sender as ComboBox)?.SelectedItem is string voice) ViewModel.TtsVoice = voice;
    }

    private void OnTtsRateChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (ViewModel is null) return;
        ViewModel.TtsRate = e.NewValue;
    }

    private void OnTtsRateReleased(object sender, PointerRoutedEventArgs e)
    {
        if (ViewModel is null) return;
        _ = ViewModel.SaveTtsCommand.ExecuteAsync(null);
    }

    private void OnTtsVolumeChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (ViewModel is null) return;
        ViewModel.TtsVolume = e.NewValue;
    }

    private void OnTtsVolumeReleased(object sender, PointerRoutedEventArgs e)
    {
        if (ViewModel is null) return;
        _ = ViewModel.SaveTtsCommand.ExecuteAsync(null);
    }

    private async void OnTtsSaveClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel is null) return;
        await ViewModel.SaveTtsCommand.ExecuteAsync(null);
    }

    private async void OnTtsPreviewClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel is null) return;
        await ViewModel.PreviewTtsCommand.ExecuteAsync(null);
    }

    private async void OnLoadPluginManifestClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel is null) return;
        await ViewModel.LoadPluginManifestAsync();
    }

    private async void OnSavePluginManifestClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel is null) return;
        await ViewModel.SavePluginManifestAsync();
    }

    private void OnAutoSyncChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready || ViewModel is null) return;
        if (sender is not ComboBox { SelectedIndex: >= 0 } combo) return;
        // 初始绑定也会触发 SelectionChanged：值没变就不落盘（也避免只读环境下的报错）。
        if (combo.SelectedIndex == ViewModel.AutoSyncIndex) return;
        _ = ViewModel.SaveAutoSyncAsync(combo.SelectedIndex);
    }
    private void OnCacheLimitChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (ViewModel is null) return;
        ViewModel.CacheLimitMb = e.NewValue;
    }

    private void OnCacheLimitReleased(object sender, PointerRoutedEventArgs e)
    {
        if (ViewModel is null) return;
        _ = ViewModel.SaveCacheLimitAsync();
    }

    private async void OnResetAllSettingsClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel is null || XamlRoot is null) return;
        var dialog = new ContentDialog
        {
            Title = "重置全部设置",
            Content = "将恢复默认设置：扫描目录、音效、桌面歌词、歌词规则、AI 配置与所有开关都会清空；曲库数据库与音频文件不受影响。",
            PrimaryButtonText = "重置",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        await ViewModel.ResetAllSettingsCommand.ExecuteAsync(null);
    }

    private async void OnAiWebSearchToggled(object sender, RoutedEventArgs e)
    {
        if (_ready) await ViewModel.SetWebSearchEnabledAsync((sender as ToggleSwitch)?.IsOn == true);
    }

    private async void OnRemoveFolderClick(object sender, RoutedEventArgs e)
    {
        if (_ready && (sender as FrameworkElement)?.Tag is string folder)
            await ViewModel.RemoveFolderAsync(folder);
    }

    private async void OnDesktopLyricsToggled(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        await ViewModel.SetDesktopLyricEnabledAsync((sender as ToggleSwitch)?.IsOn == true);
    }

    private void OnDesktopLyricLineModeChecked(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        bool doubleLine = (sender as FrameworkElement)?.Tag as string == "double";
        ViewModel.SetDesktopLyricLineMode(doubleLine);
    }

    private async void OnResetDesktopLyricClick(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        await ViewModel.ResetDesktopLyricCommand.ExecuteAsync(null);
    }

    /// <summary>API Key 只能由 code-behind 从 PasswordBox 取值传给 VM（不把明文放绑定属性）。</summary>
    private void OnCatClawApiKeyChanged(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        if (sender is PasswordBox box) ViewModel.SetCatClawApiKey(box.Password);
    }

    private async void OnClearCatClawApiKeyClick(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        await ViewModel.ClearCatClawApiKeyAsync();
    }

    /// <summary>「复制全部」：把 Core 的纯文本清单写进剪贴板（WinRT 调用留在 View）。</summary>
    private void OnCopyLicensesClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var package = new DataPackage();
            package.SetText(ViewModel.BuildLicensesText());
            Clipboard.SetContent(package);
            Clipboard.Flush();
            ViewModel.SetLicenseStatus("全部第三方组件清单已复制到剪贴板。");
        }
        catch (Exception ex)
        {
            ViewModel.SetLicenseStatus("复制失败：" + ex.Message);
        }
    }

    /// <summary>每条许可的上游 URL：只允许 http/https，校验后在默认浏览器打开。</summary>
    private async void OnOpenLicenseUrlClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not string url) return;

        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            ViewModel.SetLicenseStatus("上游地址无效：" + url);
            return;
        }

        try
        {
            if (!await Launcher.LaunchUriAsync(uri))
                ViewModel.SetLicenseStatus("无法打开浏览器：" + url);
        }
        catch (Exception ex)
        {
            ViewModel.SetLicenseStatus("打开上游页失败：" + ex.Message);
        }
    }

    private async void OnAiDeleteClick(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        var dialog = new ContentDialog
        {
            Title = "删除这条模型配置？",
            Content = "只删除本机保存的这条配置，不影响已保存的聊天历史与长期记忆。",
            PrimaryButtonText = "删除",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot,
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
            await ViewModel.DeleteConfigCommand.ExecuteAsync(null);
    }

    private async void OnAiMemoryToggled(object sender, RoutedEventArgs e)
    {
        if (_ready) await ViewModel.SetMemoryEnabledAsync((sender as ToggleSwitch)?.IsOn == true);
    }

    private async void OnAiClearMemoryClick(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        var dialog = new ContentDialog
        {
            Title = "清空长期记忆？",
            Content = "Yuki 会忘掉记住的偏好与画像；模型配置和聊天历史不受影响。",
            PrimaryButtonText = "清空",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot,
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
            await ViewModel.ClearMemoryCommand.ExecuteAsync(null);
    }

    private async void OnAiClearConversationsClick(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        var dialog = new ContentDialog
        {
            Title = "清空聊天历史？",
            Content = "本机保存的 Yuki 对话会全部删除，长期记忆不受影响。",
            PrimaryButtonText = "清空",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot,
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
            await ViewModel.ClearConversationsCommand.ExecuteAsync(null);
    }

    private void OnAiToolRoundsChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready || AiToolRoundCombo.SelectedIndex < 0) return;
        ViewModel.SelectToolRoundsIndex(AiToolRoundCombo.SelectedIndex);
    }

    private void OnAiReasoningChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready || AiReasoningCombo.SelectedIndex < 0) return;
        ViewModel.SelectReasoningIndex(AiReasoningCombo.SelectedIndex);
    }

    private void OnAiModelSuggestionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready) return;
        if (AiModelCombo.SelectedItem is string model) ViewModel.ApplyModelSuggestion(model);
    }

    // ---------------- 插件中心 ----------------

    /// <summary>打开插件根目录；目录不存在就先建出来（View 负责 shell 交互，VM 只给路径）。</summary>
    private void OnOpenPluginDirClick(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(ViewModel.PluginDirectory);
            Process.Start(new ProcessStartInfo
            {
                FileName = ViewModel.PluginDirectory,
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Open plugin directory failed: {ex.Message}");
        }
    }

    private async void OnUninstallPluginClick(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        if (ViewModel.SelectedPlugin is not { } row)
        {
            return;
        }

        var dialog = new ContentDialog
        {
            Title = "卸载这个插件？",
            Content = $"会删除本机插件目录里的「{row.Name}」，不影响曲库、播放与已下载内容。",
            PrimaryButtonText = "卸载",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot,
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
            await ViewModel.UninstallPluginCommand.ExecuteAsync(null);
    }

    private void OnCatalogToggled(object sender, RoutedEventArgs e)
    {
        if (_ready) ViewModel.SetCatalogEnabled((sender as ToggleSwitch)?.IsOn == true);
    }

    private async void OnInstallMarketPluginClick(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        if ((sender as FrameworkElement)?.Tag is MarketPluginRow row)
            await ViewModel.InstallMarketPluginCommand.ExecuteAsync(row);
    }

    // ---------------- 歌词规则 ----------------

    private void OnAddLyricsMappingClick(object sender, RoutedEventArgs e)
    {
        if (_ready) ViewModel.AddMappingRow();
    }

    private void OnRemoveLyricsMappingClick(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        if ((sender as FrameworkElement)?.Tag is LyricsMappingRow row) ViewModel.RemoveMappingRow(row);
    }

    private async void OnResetLyricsRulesClick(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        var dialog = new ContentDialog
        {
            Title = "恢复默认歌词规则？",
            Content = "清理规则、艺人拆分、字符映射、默认格式与字段可见性都会回到默认值，并立即对所有写词入口生效。",
            PrimaryButtonText = "恢复默认",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot,
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
            await ViewModel.ResetLyricsRulesCommand.ExecuteAsync(null);
    }

    // ---------------- 关于 / 检查更新 ----------------
    private async void OnOpenUpdateDownloadClick(object sender, RoutedEventArgs e)
        => await LaunchAsync(ViewModel.UpdateDownloadUrl);

    private async void OnOpenUpdateReleaseClick(object sender, RoutedEventArgs e)
        => await LaunchAsync(ViewModel.UpdateReleaseUrl);

    /// <summary>打开诊断包所在目录；目录不存在先建出来（VM 只给路径，shell 交互留在 View）。</summary>
    private void OnOpenDiagnosticFolderClick(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        string folder = ViewModel.OpenDiagnosticFolder();
        if (folder.Length == 0) return;
        try
        {
            Directory.CreateDirectory(folder);
            Process.Start(new ProcessStartInfo
            {
                FileName = folder,
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Open diagnostic folder failed: {ex.Message}");
        }
    }

    /// <summary>VM 只给 URL，打开浏览器留在 View（非 http(s) 一律不交给 shell）。</summary>
    private static async Task LaunchAsync(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri)) return;
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return;
        try
        {
            await Launcher.LaunchUriAsync(uri);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Launch release url failed: {ex.Message}");
        }
    }
}
