using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Diagnostics;
using CatClawMusic.Core.Plugins;
using CatClawMusic.Core.Equalizer;
using CatClawMusic.Core.Settings;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CatClawMusic.WinUI.ViewModels;

public sealed record EqualizerPresetRow(string Key, string Name);

public sealed record LanguageOption(string Tag, string Label);

public sealed record PluginRow(string Name, string Version, string Detail, string State);

public sealed record SettingsUiState
{
    public IReadOnlyList<string> Folders { get; init; } = Array.Empty<string>();
    public bool IsScanning { get; init; }
    public string Status { get; init; } = "";
    public double ScanProgress { get; init; }
    public int LibraryCount { get; init; }
    public double Volume { get; init; } = 0.8;
    public string DatabasePath { get; init; } = "";
    public string RemoteCacheText { get; init; } = "远程缓存 0 B";
    public string RemoteCacheDetail { get; init; } = "音频 0 B · 封面 0 B · 歌词 0 B";
    public bool CacheBusy { get; init; }
    public string? Error { get; init; }
    public bool EqualizerEnabled { get; init; }
    public string EqualizerPreset { get; init; } = "flat";
    public double EqGain0 { get; init; }
    public double EqGain1 { get; init; }
    public double EqGain2 { get; init; }
    public double EqGain3 { get; init; }
    public double EqGain4 { get; init; }

    /// <summary>音效面板（Android SoundEffectsScreen 的桌面移植）：默认全关。</summary>
    public int BassBoost { get; init; }
    public int Loudness { get; init; }
    public bool SpatialEnabled { get; init; }
    public bool CrossfadeEnabled { get; init; }
    public int CrossfadeSeconds { get; init; } = PlaybackFadeRules.DefaultWindowSeconds;
    public bool DesktopLyricsEnabled { get; init; }
    public string DesktopLyricsButtonText { get; init; } = "显示桌面歌词";
    public string PluginCountText { get; init; } = "插件目录：未扫描";
    public string PluginDetail { get; init; } = "把插件放到数据目录的 plugins/<id>/plugin.json";
    public IReadOnlyList<PluginRow> PluginRows { get; init; } = Array.Empty<PluginRow>();
    public string DiagnosticText { get; init; } = "日志目录：";
    public string AppLanguage { get; init; } = "";
    public IReadOnlyList<LanguageOption> LanguageOptions { get; init; } = Languages;
    public IReadOnlyList<EqualizerPresetRow> PresetOptions { get; init; } = EqualizerPresets;

    public bool HasFolders => Folders.Count > 0;

    public static SettingsUiState Empty => new();

    private static readonly EqualizerPresetRow[] EqualizerPresets =
    {
        new("custom", "自定义"),
        new("flat", "平直"),
        new("rock", "摇滚"),
        new("jazz", "爵士"),
        new("pop", "流行"),
        new("classical", "古典"),
        new("hiphop", "嘻哈"),
        new("blues", "蓝调"),
        new("electronic", "电子"),
        new("metal", "金属"),
    };

    /// <summary>Android AppLocale.SUPPORTED 的 52 个 tag，逐项保留母语自称。</summary>
    private static readonly LanguageOption[] Languages =
    {
        new("", "跟随系统"),
        new("zh-CN", "简体中文"), new("zh-TW", "繁體中文"), new("en", "English"),
        new("ja", "日本語"), new("ko", "한국어"), new("fr", "Français"),
        new("de", "Deutsch"), new("es", "Español"), new("pt", "Português"),
        new("ru", "Русский"), new("it", "Italiano"), new("ar", "العربية"),
        new("hi", "हिन्दी"), new("bn", "বাংলা"), new("mr", "मराठी"),
        new("ta", "தமிழ்"), new("te", "తెలుగు"), new("gu", "ગુજરાતી"),
        new("kn", "ಕನ್ನಡ"), new("ml", "മലയാളം"), new("th", "ไทย"),
        new("vi", "Tiếng Việt"), new("id", "Bahasa Indonesia"), new("ms", "Bahasa Melayu"),
        new("fil", "Filipino"), new("nl", "Nederlands"), new("pl", "Polski"),
        new("tr", "Türkçe"), new("ro", "Română"), new("hu", "Magyar"),
        new("el", "Ελληνικά"), new("cs", "Čeština"), new("sk", "Slovenčina"),
        new("sl", "Slovenščina"), new("hr", "Hrvatski"), new("sr", "Српски"),
        new("bg", "Български"), new("da", "Dansk"), new("fi", "Suomi"),
        new("nb", "Norsk bokmål"), new("sv", "Svenska"), new("is", "Íslenska"),
        new("et", "Eesti"), new("lv", "Latviešu"), new("lt", "Lietuvių"),
        new("uk", "Українська"), new("he", "עברית"), new("fa", "فارسی"),
        new("ur", "اردو"), new("sw", "Kiswahili"), new("ca", "Català"),
    };
}

/// <summary>设置 VM：扫描目录、重新扫描、音量。扫描/落盘都在 Data 层，VM 只编排。</summary>
public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly ISettingsStore _settingsStore;
    private readonly IMusicScanService _scanner;
    private readonly IFolderPickerService _folderPicker;
    private readonly ILibraryRepository _library;
    private readonly IPlaybackService _playback;
    private readonly IUiDispatcher _ui;
    private readonly IAppPaths _paths;
    private readonly IRemoteCacheService _remoteCache;
    private readonly INavigationService _navigation;
    private readonly IDesktopLyricsService _desktopLyrics;
    private readonly IPluginRegistry _plugins;
    private readonly IDiagnosticService _diagnostics;
    private AppSettings _settings = new();

    private SettingsUiState _state = SettingsUiState.Empty;

    public SettingsUiState State
    {
        get => _state;
        private set
        {
            _state = value;
            OnPropertyChanged();
        }
    }

    public SettingsViewModel(
        ISettingsStore settingsStore,
        IMusicScanService scanner,
        IFolderPickerService folderPicker,
        ILibraryRepository library,
        IPlaybackService playback,
        IUiDispatcher ui,
        IAppPaths paths,
        IRemoteCacheService remoteCache,
        INavigationService navigation,
        IDesktopLyricsService desktopLyrics,
        IPluginRegistry plugins,
        IDiagnosticService diagnostics)
    {
        _settingsStore = settingsStore;
        _scanner = scanner;
        _folderPicker = folderPicker;
        _library = library;
        _playback = playback;
        _ui = ui;
        _paths = paths;
        _remoteCache = remoteCache;
        _navigation = navigation;
        _desktopLyrics = desktopLyrics;
        _plugins = plugins;
        _diagnostics = diagnostics;
    }

    public async Task LoadAsync()
    {
        try
        {
            _settings = await _settingsStore.LoadAsync().ConfigureAwait(true);
            var gains = NormalizeGains(_settings.EqualizerGains);
            _settings = _settings with { EqualizerGains = gains };
            int count = await _library.GetSongCountAsync().ConfigureAwait(true);
            var cache = await _remoteCache.GetStatsAsync().ConfigureAwait(true);
            var plugins = await _plugins.ScanAsync().ConfigureAwait(true);
            State = new SettingsUiState
            {
                Folders = _settings.ScanFolders.ToList(),
                LibraryCount = count,
                Volume = _settings.Volume,
                DatabasePath = _paths.DatabasePath,
                RemoteCacheText = $"远程缓存 {FormatBytes(cache.TotalBytes)} · {cache.TotalFiles} 个文件",
                RemoteCacheDetail =
                    $"音频 {FormatBytes(cache.AudioBytes)} · 封面 {FormatBytes(cache.CoverBytes)} · 歌词 {FormatBytes(cache.LyricsBytes)}",
                PluginCountText = $"插件目录：发现 {plugins.Count} 个清单，{plugins.Count(p => p.Problem is null)} 个可用",
                PluginDetail = plugins.Count == 0
                    ? "把插件放到数据目录的 plugins/<id>/plugin.json"
                    : string.Join(" · ", plugins.Select(p =>
                        (p.Manifest?.Name ?? p.Directory) + (p.Problem is null ? "" : $"（{p.Problem.Message}）"))),
                PluginRows = plugins.Select(p => new PluginRow(
                    p.Manifest?.Name ?? p.Directory.Replace('\\', '/').Split('/').LastOrDefault() ?? p.Directory,
                    p.Manifest?.Version ?? "—",
                    p.Manifest is null ? p.Problem?.Message ?? "清单读取失败" :
                        (p.Manifest.Description.Length > 0 ? p.Manifest.Description : string.Join("/", p.Manifest.Capabilities)),
                    p.Problem is null ? "可用" : "不可用")).ToList(),
                DiagnosticText = "日志目录：" + _diagnostics.LogDirectory,
                Status = count == 0
                    ? _settings.ScanFolders.Count == 0
                        ? "先添加一个音乐目录"
                        : $"已添加 {_settings.ScanFolders.Count} 个目录，点「重新扫描」开始导入"
                    : $"本地曲库 {count} 首",
                EqualizerEnabled = _settings.EqualizerEnabled,
                EqualizerPreset = _settings.EqualizerPreset,
                AppLanguage = _settings.AppLanguage,
                EqGain0 = gains[0],
                EqGain1 = gains[1],
                EqGain2 = gains[2],
                EqGain3 = gains[3],
                EqGain4 = gains[4],
                BassBoost = _settings.BassBoost,
                Loudness = _settings.Loudness,
                SpatialEnabled = _settings.SpatialEnabled,
                CrossfadeEnabled = _settings.CrossfadeEnabled,
                CrossfadeSeconds = SoundEffectsRules.ClampCrossfadeSeconds(_settings.CrossfadeSeconds),
                DesktopLyricsEnabled = _settings.DesktopLyricsEnabled,
                DesktopLyricsButtonText = _settings.DesktopLyricsEnabled ? "隐藏桌面歌词" : "显示桌面歌词",
            };
            _playback.SetVolume(_settings.Volume);
            _playback.SetMode(_settings.PlayMode);
            _playback.SetEqualizer(_settings.EqualizerEnabled, gains);
            _playback.SetSoundEffects(SoundEffectsSettings.FromAppSettings(_settings));
        }
        catch (Exception ex)
        {
            Update(s => s with { Error = ex.Message });
        }
    }

    [RelayCommand]
    private async Task AddFolder()
    {
        try
        {
            string? folder = await _folderPicker.PickFolderAsync().ConfigureAwait(true);
            if (string.IsNullOrWhiteSpace(folder)) return;
            string full = folder.Trim().TrimEnd('\\', '/');
            if (full.Length == 0) return;
            if (State.Folders.Any(f => string.Equals(f, full, StringComparison.OrdinalIgnoreCase))) return;
            var folders = State.Folders.Concat(new[] { full }).ToList();
            Update(s => s with { Folders = folders, Status = "目录已添加，点「重新扫描」开始导入" });
            _settings = _settings with { ScanFolders = folders };
            await _settingsStore.SaveAsync(_settings).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            Update(s => s with { Error = ex.Message });
        }
    }

    public async Task RemoveFolderAsync(string folder)
    {
        try
        {
            var folders = State.Folders
                .Where(f => !string.Equals(f, folder, StringComparison.OrdinalIgnoreCase))
                .ToList();
            Update(s => s with { Folders = folders });
            _settings = _settings with { ScanFolders = folders };
            await _settingsStore.SaveAsync(_settings).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            Update(s => s with { Error = ex.Message });
        }
    }

    [RelayCommand]
    private async Task Rescan()
    {
        if (State.IsScanning) return;
        if (State.Folders.Count == 0)
        {
            Update(s => s with { Status = "先添加一个音乐目录" });
            return;
        }

        Update(s => s with { IsScanning = true, ScanProgress = 0, Status = "正在扫描…", Error = null });
        try
        {
            var progress = new Progress<ScanProgress>(p =>
            {
                _ui.Post(() => Update(s => s with
                {
                    ScanProgress = p.Total > 0 ? (double)p.Scanned / p.Total : 0,
                    Status = $"正在扫描 {p.Scanned}/{p.Total}",
                }));
            });

            var result = await _scanner.ScanAsync(State.Folders, progress).ConfigureAwait(true);
            int count = await _library.GetSongCountAsync().ConfigureAwait(true);
            Update(s => s with
            {
                IsScanning = false,
                ScanProgress = 1,
                LibraryCount = count,
                Status = $"扫描完成：{result.Scanned} 首，新增 {result.Inserted}，更新 {result.Updated}，移除 {result.Removed}",
            });
        }
        catch (Exception ex)
        {
            Update(s => s with { IsScanning = false, Error = ex.Message, Status = "扫描失败" });
        }
    }

    public void SetVolume(double volume)
    {
        float v = (float)Math.Clamp(volume, 0, 1);
        Update(s => s with { Volume = v });
        _playback.SetVolume(v);
    }

    public async Task CommitVolumeAsync()
    {
        try
        {
            _settings = _settings with { Volume = (float)State.Volume };
            await _settingsStore.SaveAsync(_settings).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            Update(s => s with { Error = ex.Message });
        }
    }

    public void SetEqualizerEnabled(bool enabled)
    {
        var gains = CurrentGains();
        _settings = _settings with { EqualizerEnabled = enabled, EqualizerGains = gains };
        Update(s => s with { EqualizerEnabled = enabled });
        _playback.SetEqualizer(enabled, gains);
        _ = SaveEqualizerAsync();
    }

    /// <summary>拖动滑杆时先实时生效，不每一 tick 写盘；松手后再落盘。</summary>
    public void PreviewGain(int index, double db)
    {
        var gains = StateGains();
        if (index < 0 || index >= gains.Length) return;
        gains[index] = EqualizerRules.ClampGain(db);
        _settings = _settings with { EqualizerGains = gains, EqualizerPreset = "custom" };
        Update(s => s with
        {
            EqualizerPreset = "custom",
            EqGain0 = gains[0],
            EqGain1 = gains[1],
            EqGain2 = gains[2],
            EqGain3 = gains[3],
            EqGain4 = gains[4],
        });
        _playback.SetEqualizer(State.EqualizerEnabled, gains);
    }

    public async Task CommitEqualizerAsync()
    {
        try
        {
            _settings = _settings with { EqualizerGains = CurrentGains() };
            await _settingsStore.SaveAsync(_settings).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            Update(s => s with { Error = ex.Message });
        }
    }

    public async Task SelectPresetAsync(string key)
    {
        var gains = EqualizerRules.GainsForPreset(key, EqualizerRules.NativeFrequencies);
        _settings = _settings with { EqualizerPreset = key, EqualizerGains = gains };
        Update(s => s with
        {
            EqualizerPreset = key,
            EqGain0 = gains[0],
            EqGain1 = gains[1],
            EqGain2 = gains[2],
            EqGain3 = gains[3],
            EqGain4 = gains[4],
        });
        _playback.SetEqualizer(State.EqualizerEnabled, gains);
        await CommitEqualizerAsync();
    }

    /// <summary>Android AppLocale：语言 tag 落盘；桌面端只切应用语言覆盖，资源由系统/安装包提供。</summary>
    public async Task SetLanguageAsync(string tag)
    {
        _settings = _settings with { AppLanguage = tag };
        Update(s => s with { AppLanguage = tag });
        await _settingsStore.SaveAsync(_settings).ConfigureAwait(true);
    }

    public async Task ResetEqualizerAsync()
    {
        var gains = new double[EqualizerRules.NativeFrequencies.Length];
        _settings = _settings with { EqualizerPreset = "flat", EqualizerGains = gains };
        Update(s => s with
        {
            EqualizerPreset = "flat",
            EqGain0 = 0, EqGain1 = 0, EqGain2 = 0, EqGain3 = 0, EqGain4 = 0,
        });
        _playback.SetEqualizer(State.EqualizerEnabled, gains);
        await CommitEqualizerAsync();
    }

    private double[] CurrentGains() => StateGains();

    public double GetGain(int index) => index switch
    {
        0 => State.EqGain0,
        1 => State.EqGain1,
        2 => State.EqGain2,
        3 => State.EqGain3,
        4 => State.EqGain4,
        _ => 0,
    };

    private double[] StateGains()
    {
        return new[]
        {
            EqualizerRules.ClampGain(State.EqGain0),
            EqualizerRules.ClampGain(State.EqGain1),
            EqualizerRules.ClampGain(State.EqGain2),
            EqualizerRules.ClampGain(State.EqGain3),
            EqualizerRules.ClampGain(State.EqGain4),
        };
    }

    private static double[] NormalizeGains(IReadOnlyList<double>? gains)
    {
        var result = new double[EqualizerRules.NativeFrequencies.Length];
        for (int i = 0; i < result.Length; i++)
            result[i] = gains is not null && i < gains.Count ? EqualizerRules.ClampGain(gains[i]) : 0.0;
        return result;
    }

    private async Task SaveEqualizerAsync()
    {
        try
        {
            await _settingsStore.SaveAsync(_settings).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            Update(s => s with { Error = ex.Message });
        }
    }

    // ───────────────────── 音效面板（Android SoundEffectsScreen） ─────────────────────

    /// <summary>低音/响度滑杆拖动：实时生效，不每 tick 写盘（与 EQ 同一策略）。</summary>
    public void PreviewSoundEffects(int? bassBoost, int? loudness)
    {
        _settings = _settings with
        {
            BassBoost = SoundEffectsRules.ClampPercent(bassBoost ?? _settings.BassBoost),
            Loudness = SoundEffectsRules.ClampPercent(loudness ?? _settings.Loudness),
        };
        Update(s => s with { BassBoost = _settings.BassBoost, Loudness = _settings.Loudness });
        ApplySoundEffects();
    }

    public async Task CommitSoundEffectsAsync()
    {
        await SaveSoundEffectsAsync().ConfigureAwait(true);
        Update(s => s with { Status = "音效设置已保存" });
    }

    public async Task SetSpatialEnabledAsync(bool enabled)
    {
        _settings = _settings with { SpatialEnabled = enabled };
        Update(s => s with { SpatialEnabled = enabled });
        ApplySoundEffects();
        await SaveSoundEffectsAsync().ConfigureAwait(true);
    }

    public async Task SetCrossfadeEnabledAsync(bool enabled)
    {
        _settings = _settings with { CrossfadeEnabled = enabled };
        Update(s => s with { CrossfadeEnabled = enabled });
        ApplySoundEffects();
        await SaveSoundEffectsAsync().ConfigureAwait(true);
    }

    /// <summary>淡入淡出窗口滑杆：拖动时实时生效，松手落盘。</summary>
    public void PreviewCrossfadeSeconds(double seconds)
    {
        int value = SoundEffectsRules.ClampCrossfadeSeconds((int)Math.Round(seconds));
        _settings = _settings with { CrossfadeSeconds = value };
        Update(s => s with { CrossfadeSeconds = value });
        ApplySoundEffects();
    }

    public async Task CommitCrossfadeSecondsAsync()
    {
        await SaveSoundEffectsAsync().ConfigureAwait(true);
        Update(s => s with { Status = $"淡入淡出 {_settings.CrossfadeSeconds} 秒" });
    }

    private void ApplySoundEffects()
        => _playback.SetSoundEffects(SoundEffectsSettings.FromAppSettings(_settings));

    private async Task SaveSoundEffectsAsync()
    {
        try
        {
            await _settingsStore.SaveAsync(_settings).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            Update(s => s with { Error = ex.Message });
        }
    }

    [RelayCommand]
    private async Task ClearAudioCache()
    {
        if (State.CacheBusy) return;
        Update(s => s with { CacheBusy = true, Status = "正在清理音频缓存…" });
        try
        {
            var cache = await _remoteCache.ClearAsync(RemoteCacheKind.Audio).ConfigureAwait(true);
            Update(s => s with
            {
                CacheBusy = false,
                Status = "音频缓存已清理",
                RemoteCacheText = $"远程缓存 {FormatBytes(cache.TotalBytes)} · {cache.TotalFiles} 个文件",
                RemoteCacheDetail =
                    $"音频 {FormatBytes(cache.AudioBytes)} · 封面 {FormatBytes(cache.CoverBytes)} · 歌词 {FormatBytes(cache.LyricsBytes)}",
            });
        }
        catch (Exception ex)
        {
            Update(s => s with { CacheBusy = false, Error = ex.Message, Status = "清理音频缓存失败" });
        }
    }

    [RelayCommand]
    private async Task ClearAllCache()
    {
        if (State.CacheBusy) return;
        Update(s => s with { CacheBusy = true, Status = "正在清理远程缓存…" });
        try
        {
            var cache = await _remoteCache.ClearAsync(RemoteCacheKind.All).ConfigureAwait(true);
            Update(s => s with
            {
                CacheBusy = false,
                Status = "远程缓存已全部清理",
                RemoteCacheText = $"远程缓存 {FormatBytes(cache.TotalBytes)} · {cache.TotalFiles} 个文件",
                RemoteCacheDetail =
                    $"音频 {FormatBytes(cache.AudioBytes)} · 封面 {FormatBytes(cache.CoverBytes)} · 歌词 {FormatBytes(cache.LyricsBytes)}",
            });
        }
        catch (Exception ex)
        {
            Update(s => s with { CacheBusy = false, Error = ex.Message, Status = "清理远程缓存失败" });
        }
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes <= 0) return "0 B";
        double value = bytes;
        string[] units = { "B", "KB", "MB", "GB", "TB" };
        int unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        return unit == 0 ? $"{bytes} B" : $"{value:0.0} {units[unit]}";
    }

    [RelayCommand]
    private void GoBack() => _navigation.GoBack();

    [RelayCommand]
    private void OpenBackup() => _navigation.Navigate(AppRoute.Backup);

    [RelayCommand]
    private void OpenDownloads() => _navigation.Navigate(AppRoute.Downloads);

    [RelayCommand]
    private void OpenSection(string? key) =>
        _navigation.Navigate(AppRoute.SettingsSection, string.IsNullOrWhiteSpace(key) ? "general" : key);

    [RelayCommand]
    private void OpenRemote() => _navigation.Navigate(AppRoute.Remote);

    [RelayCommand]
    private void OpenOnline() => _navigation.Navigate(AppRoute.Online);

    [RelayCommand]
    private void OpenAssistant() => _navigation.Navigate(AppRoute.Assistant);

    [RelayCommand]
    private async Task ExportDiagnosticsAsync()
    {
        var path = await _diagnostics.ExportAsync().ConfigureAwait(true);
        Update(s => s with
        {
            Status = path is null ? "诊断包导出失败" : "诊断包已导出：" + path,
            DiagnosticText = path is null ? "日志目录：" + _diagnostics.LogDirectory : "最近诊断包：" + path,
            Error = path is null ? "诊断包导出失败" : null,
        });
    }

    [RelayCommand]
    private async Task ScanPluginsAsync()
    {
        var plugins = await _plugins.ScanAsync().ConfigureAwait(true);
        Update(s => s with
        {
            PluginCountText = $"插件目录：发现 {plugins.Count} 个清单，{plugins.Count(p => p.Problem is null)} 个可用",
            PluginDetail = plugins.Count == 0
                ? "插件目录为空；放入 plugins/<id>/plugin.json 后重新扫描"
                : string.Join(" · ", plugins.Select(p =>
                    (p.Manifest?.Name ?? p.Directory) + (p.Problem is null ? "" : $"（{p.Problem.Message}）"))),
        });
    }

    [RelayCommand]
    private void ToggleDesktopLyrics()
    {
        bool enabled = !_settings.DesktopLyricsEnabled;
        _settings = _settings with { DesktopLyricsEnabled = enabled };
        _desktopLyrics.SetEnabled(enabled);
        Update(s => s with
        {
            DesktopLyricsEnabled = enabled,
            DesktopLyricsButtonText = enabled ? "隐藏桌面歌词" : "显示桌面歌词",
        });
        _ = SaveDesktopLyricsAsync();
    }

    private async Task SaveDesktopLyricsAsync()
    {
        try
        {
            await _settingsStore.SaveAsync(_settings).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            Update(s => s with { Error = ex.Message });
        }
    }

    private void Update(Func<SettingsUiState, SettingsUiState> mutate) => State = mutate(State);
}
