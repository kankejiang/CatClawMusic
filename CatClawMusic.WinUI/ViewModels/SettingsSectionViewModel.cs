using System.Collections.ObjectModel;
using System.Globalization;
using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.AI;
using CatClawMusic.Core.Licenses;
using CatClawMusic.Core.Lyrics;
using CatClawMusic.Core.Plugins;
using CatClawMusic.Core.Settings;
using CatClawMusic.WinUI.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CatClawMusic.WinUI.ViewModels;

public enum SettingsSectionKind
{
    Appearance,
    DesktopLyric,
    General,
    LocalMusic,
    NetworkSync,
    LyricRules,
    Ai,
    Plugins,
    Diagnostic,
    About,
}

/// <summary>多模型配置列表的一行：只带展示需要的字段，不把 LlmConfig 直接交给 XAML。</summary>
public sealed record LlmConfigRow(
    string Name,
    string Provider,
    string Model,
    string Endpoint,
    bool IsCurrent,
    bool Enabled)
{
    public string ProviderText => LlmProviderInfo.ById(Provider)?.Name ?? Provider;

    public string Summary => $"{ProviderText} · {(string.IsNullOrWhiteSpace(Model) ? "未指定模型" : Model)}";

    /// <summary>右侧小徽标：「未启用」优先于「当前」。</summary>
    public string Badge => !Enabled ? "未启用" : IsCurrent ? "当前" : "";
}

/// <summary>服务商下拉项；与 <see cref="LlmProviderInfo.All"/> 一一对应。</summary>
public sealed record LlmProviderChoice(string Id, string Name);

/// <summary>歌词规则：字符映射编辑行（原文 → 替换）。保存时过滤空原文。</summary>
/// <remarks>放在类外是硬要求：WinUI XAML 的 <c>x:DataType</c> 不支持嵌套类型。</remarks>
public sealed class LyricsMappingRow
{
    public LyricsMappingRow(string source = "", string target = "")
    {
        Source = source;
        Target = target;
    }

    public string Source { get; set; }

    public string Target { get; set; }
}

/// <summary>歌词规则：默认歌词格式下拉项（key 与 <see cref="LyricsFormatCatalog"/> 的持久化 key 一致）。</summary>
public sealed record LyricsFormatOption(string Key, string Label);

/// <summary>已安装插件的一行：清单信息 + 运行时状态 + 操作需要的键。</summary>
/// <param name="Id">清单 id；坏清单为空，此时用 <paramref name="Directory"/> 当卸载键。</param>
/// <param name="RuntimeState">未启动 / 已启动 / 启动失败原因。</param>
public sealed record InstalledPluginRow(
    string Id,
    string Name,
    string Version,
    string Author,
    string Directory,
    bool Available,
    string Problem,
    string RuntimeState)
{
    public string Title => Version.Length > 0 ? $"{Name} · v{Version}" : Name;

    public string Summary => string.Join(" · ", new[] { Author, Directory }.Where(part => part.Length > 0));

    /// <summary>徽标只放短状态，长原因交给 <see cref="Detail"/>，否则一行会被错误文本撑开。</summary>
    public string Badge => !Available
        ? "不可用"
        : RuntimeState.StartsWith("启动失败", StringComparison.Ordinal)
            ? "启动失败"
            : RuntimeState;

    /// <summary>清单问题优先，其次启动失败原因；都没有则为空（模板按空字符串隐藏）。</summary>
    public string Detail => Problem.Length > 0
        ? Problem
        : Badge == "启动失败" ? RuntimeState : "";

    public bool CanStart => Available && Id.Length > 0;

    /// <summary>坏清单没有 id，用目录名卸载（目录名就是安装器 sanitize 过的 id）。</summary>
    public string UninstallKey => Id.Length > 0 ? Id : Directory;
}

/// <summary>插件市场的一行。</summary>
public sealed record MarketPluginRow(
    string Id,
    string Name,
    string Author,
    string Version,
    string Description,
    string DownloadUrl,
    string Sha256,
    bool Installed)
{
    public string Title => Version.Length > 0 ? $"{Name} · v{Version}" : Name;

    public string Summary => string.Join(" · ", new[] { Author, Description }.Where(part => part.Length > 0));

    public string ButtonText => Installed ? "已安装" : "安装";

    public bool CanInstall => !Installed && DownloadUrl.Length > 0;
}

/// <summary>设置子页：沿用 Android SettingsScreen 的独立子页形态，共享 SettingsViewModel 的状态。</summary>
public sealed partial class SettingsSectionViewModel : ObservableObject
{
    private const string NewConfigName = "新配置";

    private readonly INavigationService _navigation;
    private readonly ISettingsStore _settingsStore;
    private readonly IAiChatClient _aiClient;
    private readonly IAiMemoryStore _memory;
    private readonly IConversationStore _conversations;
    private readonly IPluginRuntime _pluginRuntime;
    private readonly IPluginInstaller _pluginInstaller;
    private readonly IPluginCatalogClient _catalogClient;
    private readonly IFilePickerService _filePicker;
    private readonly IUpdateService _updateService;
    private readonly ILyricsSettingsStore _lyricsSettingsStore;
    private readonly IUiDispatcher _ui;
    private readonly IDiagnosticPackageService _diagnosticPackages;
    private readonly IDesktopLyricSettingsStore _desktopLyricSettings;
    private readonly IDesktopLyricsService _desktopLyricsWindow;
    private readonly ICatClawServerSyncService _catClawServer;
    private readonly IMusicLibraryRefreshService _libraryRefresh;
    private AppSettings _settings = new();
    private SettingsSectionKind _section;

    /// <summary>装载期间为 true：程序化改选择/服务商时不得联动覆盖草稿或触发写盘。</summary>
    private bool _loading;

    private readonly List<LlmConfig> _aiConfigList = new();
    private readonly ObservableCollection<LlmConfigRow> _aiConfigs = new();
    private readonly ObservableCollection<string> _aiModelOptions = new();
    private LlmConfigRow? _aiSelectedConfig;
    private string _aiCurrentConfigName = "默认配置";
    private string _aiDraftName = NewConfigName;

    /// <summary>草稿对应的原始配置名：改名保存时仍定位到同一条，而不是新增一条。</summary>
    private string? _aiDraftSourceName;
    private LlmProviderChoice _aiDraftProvider = ProviderChoices[0];
    private string _aiDraftApiUrl = "";
    private string _aiDraftApiKey = "";
    private string _aiDraftModel = "";
    private bool _aiDraftEnabled = true;
    private bool _aiDraftFallback;
    private bool _aiBusy;
    private string _aiStatus = "先选服务商、填 API Key，再点「测试连接」。";
    private bool _aiMemoryEnabled = true;
    private bool _aiWebSearchEnabled;
    private int _aiMemoryCount;
    private int _aiConversationCount;
    private string _aiMemoryExport = "";
    private int _aiMaxToolRounds = AgentRunSettings.DefaultMaxToolRounds;
    private string _aiReasoningEffort = AgentRunSettings.DefaultReasoningEffort;
    private int _aiToolRoundsIndex;
    private int _aiReasoningIndex;

    // ---- 插件中心 ----
    private readonly ObservableCollection<InstalledPluginRow> _installedPlugins = new();
    private readonly ObservableCollection<MarketPluginRow> _marketPlugins = new();
    private readonly Dictionary<string, string> _runtimeStates = new(StringComparer.Ordinal);
    private InstalledPluginRow? _selectedPlugin;
    private MarketIndex? _marketIndex;
    private bool _pluginBusy;
    private bool _marketBusy;
    private bool _catalogEnabled;
    private string _pluginStatus = "";
    private string _marketStatus = "插件市场默认关闭；开启后才会联网。";
    private string _marketTitle = "插件市场";

    // ---- 关于 / 检查更新 ----
    private string _updateCurrentVersion = "";
    private string _updateStatusText = "还没检查过更新。";
    private string _updateLatestVersionText = "";
    private string _updateReleaseName = "";
    private string _updatePublishedText = "";
    private string _updateNotes = "";
    private string _updateAssetLine = "";
    private string _updateDownloadUrl = "";
    private string _updateReleaseUrl = "";
    private bool _isUpdateChecking;
    private bool _hasUpdateAvailable;
    private bool _isUpdateUpToDate;
    private bool _updateFailed;

    // ---- 歌词规则（Lyrico）：草稿与已保存值分开，保存前不动用其它读取方 ----
    private LyricsSettings _lyricsRules = new();
    private LyricsSettings _lyricsDraft = new();
    private LyricsFormatOption _lyricsFormatChoice = LyricsFormats[0];
    private string _lyricsSeparatorsText = "";
    private string _lyricsJoinSeparator = "/";
    private bool _lyricsRulesBusy;
    private string _lyricsRulesStatus = "改完点「保存规则」才生效；批量转换与歌曲工具写词共用这份规则。";

    // ---- 诊断包导出（关于分区） ----
    private bool _isDiagnosticExporting;
    private bool _diagnosticFailed;
    private string _diagnosticStatusText = "还没有导出诊断包。";
    private string _diagnosticPackagePath = "";
    private string _diagnosticSummaryText = "";

    // ---- 桌面歌词：草稿与已保存值分开；样式改动统一在「保存设置」落盘 ----
    private DesktopLyricSettings _desktopLyric = new();
    private DesktopLyricSettings _desktopLyricDraft = new();
    private string _desktopLyricTextColorHex = DesktopLyricSettings.DefaultTextColor;
    private string _desktopLyricHighlightColorHex = DesktopLyricSettings.DefaultHighlightColor;
    private string? _desktopLyricTextSwatch;
    private string? _desktopLyricHighlightSwatch;
    private bool _desktopLyricDirty;
    private bool _desktopLyricBusy;
    private string _desktopLyricStatus = "改完点「保存设置」才会生效；悬浮窗也可以直接拖动。";

    // ---- CatClaw Server 同步：配置输入 + 服务状态 ----
    private string _catClawServerUrl = "";
    private string _catClawSavedApiKey = "";
    private string _catClawPendingApiKey = "";
    private string _catClawPageSizeText = CatClawServerRules.DefaultPageSize.ToString(CultureInfo.InvariantCulture);
    private string _catClawMaxSongsText = CatClawServerRules.DefaultMaxSongs.ToString(CultureInfo.InvariantCulture);
    private bool _catClawBusy;
    private string _catClawStatus = "填写服务器地址并保存配置后，可测试连接或立即同步。";
    private string _catClawError = "";
    private string _catClawServerStatusSummary = "";
    private string _catClawSyncSummary = "";
    private string _catClawProgressText = "";
    private double _catClawProgressValue;
    private bool _catClawProgressVisible;

    public SettingsSectionViewModel(
        SettingsViewModel settings,
        INavigationService navigation,
        ISettingsStore settingsStore,
        IAiChatClient aiClient,
        IAiMemoryStore memory,
        IConversationStore conversations,
        IPluginRuntime pluginRuntime,
        IPluginInstaller pluginInstaller,
        IPluginCatalogClient catalogClient,
        IFilePickerService filePicker,
        IUpdateService updateService,
        ILyricsSettingsStore lyricsSettingsStore,
        IUiDispatcher ui,
        IDiagnosticPackageService diagnosticPackages,
        IDesktopLyricSettingsStore desktopLyricSettings,
        IDesktopLyricsService desktopLyricsService,
        ICatClawServerSyncService catClawServer,
        IMusicLibraryRefreshService libraryRefresh,
        ITtsService ttsService)
    {
        Settings = settings;
        _navigation = navigation;
        _settingsStore = settingsStore;
        _aiClient = aiClient;
        _memory = memory;
        _conversations = conversations;
        _pluginRuntime = pluginRuntime;
        _pluginInstaller = pluginInstaller;
        _catalogClient = catalogClient;
        _filePicker = filePicker;
        _updateService = updateService;
        _lyricsSettingsStore = lyricsSettingsStore;
        _ui = ui;
        _diagnosticPackages = diagnosticPackages;
        _desktopLyricSettings = desktopLyricSettings;
        _desktopLyricsWindow = desktopLyricsService;
        _catClawServer = catClawServer;
        _libraryRefresh = libraryRefresh;
        _ttsService = ttsService;
        _catalogEnabled = catalogClient.Enabled;
        _aiToolRoundsIndex = NearestToolRoundsIndex(_aiMaxToolRounds);
        _aiReasoningIndex = ReasoningIndex(_aiReasoningEffort);

        // 保存/重置会触发（可能在任意线程）：切换回 UI 线程再刷新草稿。
        _lyricsSettingsStore.Changed += OnLyricsSettingsChanged;
        _desktopLyricSettings.Changed += OnDesktopLyricSettingsChanged;
    }

    public SettingsViewModel Settings { get; }

    public SettingsSectionKind Section
    {
        get => _section;
        private set
        {
            _section = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(Title));
            OnPropertyChanged(nameof(Subtitle));
            OnPropertyChanged(nameof(IsAppearance));
            OnPropertyChanged(nameof(IsDesktopLyric));
            OnPropertyChanged(nameof(IsGeneral));
            OnPropertyChanged(nameof(IsLocalMusic));
            OnPropertyChanged(nameof(IsAi));
            OnPropertyChanged(nameof(IsPlugins));
            OnPropertyChanged(nameof(IsDiagnostic));
            OnPropertyChanged(nameof(IsAbout));
        }
    }

    public string Title => Section switch
    {
        SettingsSectionKind.Appearance => "外观",
        SettingsSectionKind.DesktopLyric => "桌面歌词",
        SettingsSectionKind.General => "通用设置",
        SettingsSectionKind.LocalMusic => "本地音乐",
        SettingsSectionKind.NetworkSync => "网络同步",
        SettingsSectionKind.LyricRules => "歌词规则",
        SettingsSectionKind.Ai => "Yuki 与 AI",
        SettingsSectionKind.Plugins => "歌词源插件",
        SettingsSectionKind.Diagnostic => "诊断日志",
        SettingsSectionKind.About => "关于",
        _ => "设置",
    };

    public string Subtitle => Section switch
    {
        SettingsSectionKind.Appearance => "主题与调色板，发现页背景跟随 Android 深蓝体系",
        SettingsSectionKind.DesktopLyric => "桌面歌词开关与显示方式",
        SettingsSectionKind.General => "音量、均衡器、缓存与存储",
        SettingsSectionKind.LocalMusic => "扫描目录、重新扫描与曲库统计",
        SettingsSectionKind.NetworkSync => "CatClaw Server 地址、密钥与同步",
        SettingsSectionKind.LyricRules => "批量转换、匹配与写词共用的歌词规则",
        SettingsSectionKind.Ai => "服务商地址、密钥与模型；密钥只存本机",
        SettingsSectionKind.Plugins => "放入 plugins/<id>/plugin.json 后重新扫描",
        SettingsSectionKind.Diagnostic => "日志目录与诊断包导出",
        SettingsSectionKind.About => "版本、许可与项目信息",
        _ => "",
    };

    public bool IsAppearance => Section == SettingsSectionKind.Appearance;
    public bool IsDesktopLyric => Section == SettingsSectionKind.DesktopLyric;
    public bool IsGeneral => Section == SettingsSectionKind.General;
    public bool IsLocalMusic => Section == SettingsSectionKind.LocalMusic;
    public bool IsNetworkSync => Section == SettingsSectionKind.NetworkSync;
    public bool IsLyricRules => Section == SettingsSectionKind.LyricRules;
    public bool IsAi => Section == SettingsSectionKind.Ai;
    public bool IsPlugins => Section == SettingsSectionKind.Plugins;
    public bool IsDiagnostic => Section == SettingsSectionKind.Diagnostic;
    public bool IsAbout => Section == SettingsSectionKind.About;

    public static IReadOnlyList<LlmProviderChoice> ProviderChoices { get; } =
        LlmProviderInfo.All.Select(p => new LlmProviderChoice(p.Id, p.Name)).ToList();

    /// <summary>Agent 单轮工具调用上限的预设档位。</summary>
    public static IReadOnlyList<int> ToolRoundOptions { get; } = new[] { 4, 6, 8, 12, 16, 20, 30 };

    public static IReadOnlyList<string> ReasoningOptions => AgentRunSettings.ReasoningEffortOptions;

    public IReadOnlyList<LlmProviderChoice> AiProviderChoices => ProviderChoices;

    public IReadOnlyList<int> AiToolRoundOptions => ToolRoundOptions;

    public IReadOnlyList<string> AiReasoningOptions => ReasoningOptions;

    public ObservableCollection<LlmConfigRow> AiConfigs => _aiConfigs;

    public ObservableCollection<string> AiModelOptions => _aiModelOptions;

    public bool HasAiConfigs => _aiConfigs.Count > 0;

    public bool HasAiModelOptions => _aiModelOptions.Count > 0;

    public bool HasAiMemoryExport => _aiMemoryExport.Length > 0;

    public bool HasAiSelection => _aiSelectedConfig is not null;

    /// <summary>列表当前选中项；由 XAML 双向绑定，切换时把该配置读进表单。</summary>
    public LlmConfigRow? AiSelectedConfig
    {
        get => _aiSelectedConfig;
        set
        {
            if (!SetProperty(ref _aiSelectedConfig, value)) return;
            OnPropertyChanged(nameof(HasAiSelection));
            if (_loading || value is null) return;
            LlmConfig? config = FindByName(_aiConfigList, value.Name);
            if (config is not null) LoadDraft(config);
        }
    }

    public string AiCurrentConfigName => _aiCurrentConfigName;

    public string AiCurrentConfigText => "当前生效：" + _aiCurrentConfigName;

    public bool IsAiBusy
    {
        get => _aiBusy;
        private set
        {
            if (!SetProperty(ref _aiBusy, value)) return;
            OnPropertyChanged(nameof(IsAiIdle));
        }
    }

    public bool IsAiIdle => !_aiBusy;

    public string AiDraftName
    {
        get => _aiDraftName;
        set => SetProperty(ref _aiDraftName, value);
    }

    public LlmProviderChoice AiDraftProvider
    {
        get => _aiDraftProvider;
        set
        {
            if (!SetProperty(ref _aiDraftProvider, value)) return;
            if (_loading) return;
            ApplyProviderDefaults(value);
        }
    }

    public string AiDraftApiUrl
    {
        get => _aiDraftApiUrl;
        set => SetProperty(ref _aiDraftApiUrl, value);
    }

    public string AiDraftApiKey
    {
        get => _aiDraftApiKey;
        set => SetProperty(ref _aiDraftApiKey, value);
    }

    public string AiDraftModel
    {
        get => _aiDraftModel;
        set => SetProperty(ref _aiDraftModel, value);
    }

    public bool AiDraftEnabled
    {
        get => _aiDraftEnabled;
        set => SetProperty(ref _aiDraftEnabled, value);
    }

    public bool AiDraftFallback
    {
        get => _aiDraftFallback;
        set => SetProperty(ref _aiDraftFallback, value);
    }

    public string AiStatus
    {
        get => _aiStatus;
        private set => SetProperty(ref _aiStatus, value);
    }

    public bool AiMemoryEnabled
    {
        get => _aiMemoryEnabled;
        set => SetProperty(ref _aiMemoryEnabled, value);
    }

    public bool AiWebSearchEnabled
    {
        get => _aiWebSearchEnabled;
        set => SetProperty(ref _aiWebSearchEnabled, value);
    }

    public string AiMemoryCountText => $"已记住 {_aiMemoryCount} 条（上限 {ChatMemoryRules.MaxItems} 条）";

    public string AiConversationCountText => $"本机历史消息 {_aiConversationCount} 条";

    public string AiMemoryExport
    {
        get => _aiMemoryExport;
        private set
        {
            if (!SetProperty(ref _aiMemoryExport, value)) return;
            OnPropertyChanged(nameof(HasAiMemoryExport));
        }
    }

    public int AiMaxToolRounds
    {
        get => _aiMaxToolRounds;
        private set => SetProperty(ref _aiMaxToolRounds, value);
    }

    public string AiReasoningEffort
    {
        get => _aiReasoningEffort;
        private set => SetProperty(ref _aiReasoningEffort, value);
    }

    public int AiToolRoundsIndex
    {
        get => _aiToolRoundsIndex;
        private set => SetProperty(ref _aiToolRoundsIndex, value);
    }

    public int AiReasoningIndex
    {
        get => _aiReasoningIndex;
        private set => SetProperty(ref _aiReasoningIndex, value);
    }

    public string VersionText => "CatClaw Music · Windows / WinUI 3";
    public string BuildText => "Android 逐行移植版 · 2026.11";

    public async Task LoadAsync(string? key)
    {
        Section = Parse(key);
        await Settings.LoadAsync().ConfigureAwait(true);
        _settings = await _settingsStore.LoadAsync().ConfigureAwait(true);
        OnSettingsLoaded();
        OnTtsSettingsLoaded();
        OnNetworkSyncSettingsLoaded();

        _loading = true;
        try
        {
            // 老 settings.json 没有 AiConfigs：用旧三字段合成一条默认配置，保证升级后仍能对话。
            _aiConfigList.Clear();
            if (_settings.AiConfigs.Count > 0) _aiConfigList.AddRange(_settings.AiConfigs);
            else _aiConfigList.Add(FromLegacy(_settings));

            _aiCurrentConfigName = ResolveCurrentName(_aiConfigList, _settings.AiCurrentConfigName);
            _aiMemoryEnabled = _settings.AiMemoryEnabled;
            _aiWebSearchEnabled = _settings.AiWebSearchEnabled;
            AiMaxToolRounds = _settings.AiMaxToolRounds;
            AiReasoningEffort = _settings.AiReasoningEffort;
            AiToolRoundsIndex = NearestToolRoundsIndex(AiMaxToolRounds);
            AiReasoningIndex = ReasoningIndex(AiReasoningEffort);
            _aiSelectedConfig = null;
            RefreshConfigRows();
            LoadDraft(FindByName(_aiConfigList, _aiCurrentConfigName) ?? _aiConfigList[0]);
        }
        finally
        {
            _loading = false;
        }

        OnPropertyChanged(nameof(AiCurrentConfigName));
        OnPropertyChanged(nameof(AiCurrentConfigText));
        await RefreshAiStorageAsync().ConfigureAwait(true);

        // 插件目录与市场开关很便宜；真正的扫描只在进插件分区时做（会读盘）。
        OnPropertyChanged(nameof(PluginDirectory));
        if (Section == SettingsSectionKind.Plugins) await RefreshPluginsAsync().ConfigureAwait(true);

        // 当前版本立刻可读；真正的检查必须等用户点，不在装载时发网络请求。
        _updateCurrentVersion = DisplayVersion(_updateService.CurrentVersion);
        OnPropertyChanged(nameof(UpdateCurrentVersion));

        // 歌词规则：读的是 Data 侧缓存，进任何分区都填一次，避免切到插件分区时空白。
        await LoadLyricsRulesAsync().ConfigureAwait(true);
        // 桌面歌词设置：同样走缓存，进任何分区都填一次。
        await LoadDesktopLyricAsync().ConfigureAwait(true);
        // CatClaw Server 配置：读 AppSettings（服务每次操作会重读，改完保存即生效）。
        await LoadCatClawServerAsync().ConfigureAwait(true);
    }

    [RelayCommand]
    private void GoBack() => _navigation.GoBack();

    [RelayCommand]
    private async Task SaveAiAsync()
    {
        LlmConfig draft = DraftToConfig(AiDraftName);
        if (string.IsNullOrWhiteSpace(draft.ApiUrl))
        {
            AiStatus = "接口地址不能为空。";
            return;
        }

        // 先按「草稿来源」定位，改名即更新同一条；再兜底按新名字覆盖同名配置。
        int index = _aiDraftSourceName is null
            ? -1
            : _aiConfigList.FindIndex(c => string.Equals(c.Name, _aiDraftSourceName, StringComparison.Ordinal));
        bool renamedCurrent = false;
        if (index >= 0)
        {
            string oldName = _aiConfigList[index].Name;
            _aiConfigList[index] = draft;
            if (!string.Equals(oldName, draft.Name, StringComparison.Ordinal)
                && string.Equals(_aiCurrentConfigName, oldName, StringComparison.Ordinal))
            {
                _aiCurrentConfigName = draft.Name;
                renamedCurrent = true;
                OnPropertyChanged(nameof(AiCurrentConfigName));
                OnPropertyChanged(nameof(AiCurrentConfigText));
            }
        }
        else
        {
            int sameName = _aiConfigList.FindIndex(c => string.Equals(c.Name, draft.Name, StringComparison.Ordinal));
            if (sameName >= 0) _aiConfigList[sameName] = draft;
            else _aiConfigList.Add(draft);
            index = sameName;
        }

        _aiDraftSourceName = draft.Name;
        RefreshConfigRows(draft.Name);
        await SaveAiSettingsAsync(_aiConfigList, _aiCurrentConfigName).ConfigureAwait(true);
        AiStatus = renamedCurrent
            ? $"已重命名为「{draft.Name}」，它仍是当前生效配置。"
            : index >= 0
                ? $"已更新配置「{draft.Name}」，旧三字段同步为它的地址/Key/模型。"
                : $"已新增配置「{draft.Name}」，点「设为当前」才会真正生效。";
    }

    [RelayCommand]
    private void NewConfig()
    {
        string name = NewConfigName;
        for (int suffix = 2; FindByName(_aiConfigList, name) is not null; suffix++)
            name = $"{NewConfigName} {suffix}";

        _aiSelectedConfig = null;
        _aiDraftSourceName = null;
        OnPropertyChanged(nameof(AiSelectedConfig));
        OnPropertyChanged(nameof(HasAiSelection));
        _aiModelOptions.Clear();
        OnPropertyChanged(nameof(HasAiModelOptions));

        bool previous = _loading;
        _loading = true;
        try
        {
            AiDraftName = name;
            AiDraftProvider = ProviderChoices[0];
            AiDraftApiUrl = "";
            AiDraftApiKey = "";
            AiDraftModel = "";
            AiDraftEnabled = true;
            AiDraftFallback = false;
        }
        finally
        {
            _loading = previous;
        }

        ApplyProviderDefaults(ProviderChoices[0]);
        AiStatus = "填好地址/Key/模型后点「保存配置」。";
    }

    [RelayCommand]
    private async Task DeleteConfigAsync()
    {
        if (_aiSelectedConfig is null)
        {
            AiStatus = "先在列表里选一条配置。";
            return;
        }
        if (_aiConfigList.Count <= 1)
        {
            AiStatus = "至少保留一条配置；要换服务商请直接改这条。";
            return;
        }

        string name = _aiSelectedConfig.Name;
        _aiConfigList.RemoveAll(c => string.Equals(c.Name, name, StringComparison.Ordinal));
        if (string.Equals(_aiCurrentConfigName, name, StringComparison.Ordinal))
        {
            _aiCurrentConfigName = _aiConfigList[0].Name;
            OnPropertyChanged(nameof(AiCurrentConfigName));
            OnPropertyChanged(nameof(AiCurrentConfigText));
        }

        _aiSelectedConfig = null;
        OnPropertyChanged(nameof(AiSelectedConfig));
        OnPropertyChanged(nameof(HasAiSelection));
        RefreshConfigRows();
        LoadDraft(FindByName(_aiConfigList, _aiCurrentConfigName) ?? _aiConfigList[0]);
        await SaveAiSettingsAsync(_aiConfigList, _aiCurrentConfigName).ConfigureAwait(true);
        AiStatus = $"已删除配置「{name}」。";
    }

    [RelayCommand]
    private async Task MakeCurrentAsync()
    {
        if (_aiSelectedConfig is null)
        {
            AiStatus = "先在列表里选一条配置。";
            return;
        }

        _aiCurrentConfigName = _aiSelectedConfig.Name;
        OnPropertyChanged(nameof(AiCurrentConfigName));
        OnPropertyChanged(nameof(AiCurrentConfigText));
        RefreshConfigRows();
        await SaveAiSettingsAsync(_aiConfigList, _aiCurrentConfigName).ConfigureAwait(true);
        AiStatus = $"「{_aiCurrentConfigName}」已设为当前生效配置。";
    }

    [RelayCommand]
    private async Task TestConnectionAsync()
    {
        if (IsAiBusy) return;
        LlmConfig config = DraftToConfig(AiDraftName);
        IsAiBusy = true;
        AiStatus = $"正在测试 {config.ApiUrl} …";
        try
        {
            bool ok = await _aiClient.TestConnectionAsync(config).ConfigureAwait(true);
            AiStatus = ok
                ? $"连接成功：{ProviderName(config.Provider)} · {config.Model}"
                : "连接失败：地址、Key 或模型名不匹配；本地模型请确认服务已启动。";
        }
        catch (Exception ex)
        {
            AiStatus = "连接失败：" + ex.Message;
        }
        finally
        {
            IsAiBusy = false;
        }
    }

    [RelayCommand]
    private async Task ListModelsAsync()
    {
        if (IsAiBusy) return;
        LlmConfig config = DraftToConfig(AiDraftName);
        IsAiBusy = true;
        AiStatus = "正在拉取模型列表…";
        try
        {
            IReadOnlyList<string> models = await _aiClient.ListModelsAsync(config).ConfigureAwait(true);
            _aiModelOptions.Clear();
            foreach (string model in models) _aiModelOptions.Add(model);
            OnPropertyChanged(nameof(HasAiModelOptions));
            AiStatus = models.Count == 0
                ? "没拿到模型列表：该服务商可能不支持 /models，或地址与 Key 不匹配。"
                : $"共 {models.Count} 个模型，在上方下拉里选一个即可填入模型。";
        }
        catch (Exception ex)
        {
            AiStatus = "拉取模型失败：" + ex.Message;
        }
        finally
        {
            IsAiBusy = false;
        }
    }

    /// <summary>记忆开关：写 AppSettings 并落盘（记忆文件本身由 IAiMemoryStore 管理）。</summary>
    public async Task SetMemoryEnabledAsync(bool enabled)
    {
        AiMemoryEnabled = enabled;
        await SaveAiSettingsAsync(_aiConfigList, _aiCurrentConfigName).ConfigureAwait(true);
        AiStatus = enabled ? "长期记忆已开启，后续对话会提炼记忆。" : "长期记忆已关闭，不再提炼新记忆。";
    }

    public async Task SetWebSearchEnabledAsync(bool enabled)
    {
        AiWebSearchEnabled = enabled;
        await SaveAiSettingsAsync(_aiConfigList, _aiCurrentConfigName).ConfigureAwait(true);
        AiStatus = enabled ? "联网搜索已开启。" : "联网搜索已关闭。";
    }

    [RelayCommand]
    private async Task ClearMemoryAsync()
    {
        try
        {
            await _memory.ClearAsync().ConfigureAwait(true);
            _aiMemoryCount = 0;
            OnPropertyChanged(nameof(AiMemoryCountText));
            AiMemoryExport = "";
            AiStatus = "长期记忆已全部清空。";
        }
        catch (Exception ex)
        {
            AiStatus = "清空记忆失败：" + ex.Message;
        }
    }

    /// <summary>导出摘要：把备份 JSON 摊到只读文本框，用户自行全选复制（VM 不碰剪贴板）。</summary>
    [RelayCommand]
    private void ExportMemory()
    {
        try
        {
            AiMemoryExport = _memory.ExportText();
            AiStatus = AiMemoryExport.Length == 0
                ? "当前没有记忆可导出。"
                : $"已生成备份文本：{_aiMemoryCount} 条 / {AiMemoryExport.Length} 字符，下方文本可直接全选复制。";
        }
        catch (Exception ex)
        {
            AiStatus = "导出记忆失败：" + ex.Message;
        }
    }

    [RelayCommand]
    private async Task ClearConversationsAsync()
    {
        try
        {
            await _conversations.ClearAsync().ConfigureAwait(true);
            _aiConversationCount = 0;
            OnPropertyChanged(nameof(AiConversationCountText));
            AiStatus = "聊天历史已清空；长期记忆不受影响。";
        }
        catch (Exception ex)
        {
            AiStatus = "清空聊天历史失败：" + ex.Message;
        }
    }

    public void SelectToolRoundsIndex(int index)
    {
        if (index < 0 || index >= ToolRoundOptions.Count) return;
        AiMaxToolRounds = Math.Clamp(ToolRoundOptions[index], 1, 50);
        AiToolRoundsIndex = index;
        _ = SaveAiSettingsAsync(_aiConfigList, _aiCurrentConfigName);
        AiStatus = $"单轮工具上限：{AiMaxToolRounds} 次。";
    }

    public void SelectReasoningIndex(int index)
    {
        if (index < 0 || index >= ReasoningOptions.Count) return;
        AiReasoningEffort = ReasoningOptions[index];
        AiReasoningIndex = index;
        _ = SaveAiSettingsAsync(_aiConfigList, _aiCurrentConfigName);
        AiStatus = $"推理力度：{AiReasoningEffort}。";
    }

    /// <summary>把「拉取模型」得到的一条模型名填进当前草稿。</summary>
    public void ApplyModelSuggestion(string model)
    {
        if (!string.IsNullOrWhiteSpace(model)) AiDraftModel = model.Trim();
    }

    private static LlmConfig? FindByName(IEnumerable<LlmConfig> configs, string name) =>
        configs.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.Ordinal));

    private static string ProviderName(string provider) => LlmProviderInfo.ById(provider)?.Name ?? provider;

    /// <summary>老 settings.json 只有 AiEndpoint/AiApiKey/AiModel：合成一条「默认配置」。</summary>
    private static LlmConfig FromLegacy(AppSettings settings) => new()
    {
        Name = string.IsNullOrWhiteSpace(settings.AiCurrentConfigName) ? "默认配置" : settings.AiCurrentConfigName,
        Provider = "custom",
        ApiUrl = settings.AiEndpoint,
        ApiKey = settings.AiApiKey,
        Model = settings.AiModel,
        Enabled = true,
    };

    private static string ResolveCurrentName(IReadOnlyList<LlmConfig> configs, string preferred) =>
        configs.Count == 0 || FindByName(configs, preferred) is not null ? preferred : configs[0].Name;

    private static int NearestToolRoundsIndex(int rounds)
    {
        int best = 0;
        for (int i = 1; i < ToolRoundOptions.Count; i++)
        {
            if (Math.Abs(ToolRoundOptions[i] - rounds) < Math.Abs(ToolRoundOptions[best] - rounds)) best = i;
        }
        return best;
    }

    private static int ReasoningIndex(string effort)
    {
        for (int i = 0; i < ReasoningOptions.Count; i++)
        {
            if (string.Equals(ReasoningOptions[i], effort, StringComparison.OrdinalIgnoreCase)) return i;
        }
        return 1; // 默认 disabled
    }

    private void RefreshConfigRows(string? selectName = null)
    {
        _aiConfigs.Clear();
        foreach (LlmConfig config in _aiConfigList)
        {
            _aiConfigs.Add(new LlmConfigRow(
                config.Name,
                config.Provider,
                config.Model,
                config.ApiUrl,
                string.Equals(config.Name, _aiCurrentConfigName, StringComparison.Ordinal),
                config.Enabled));
        }

        // 直接写字段：刷新列表不该反过来覆盖正在编辑的草稿。
        string target = selectName ?? _aiSelectedConfig?.Name ?? _aiCurrentConfigName;
        _aiSelectedConfig = _aiConfigs.FirstOrDefault(row =>
            string.Equals(row.Name, target, StringComparison.Ordinal));
        OnPropertyChanged(nameof(AiSelectedConfig));
        OnPropertyChanged(nameof(HasAiSelection));
        OnPropertyChanged(nameof(HasAiConfigs));
    }

    private void LoadDraft(LlmConfig config)
    {
        _aiDraftSourceName = config.Name;
        bool previous = _loading;
        _loading = true;
        try
        {
            AiDraftName = config.Name;
            AiDraftProvider = ProviderChoices.FirstOrDefault(p => string.Equals(p.Id, config.Provider, StringComparison.Ordinal))
                              ?? ProviderChoices[^1];
            AiDraftApiUrl = config.ApiUrl;
            AiDraftApiKey = config.ApiKey;
            AiDraftModel = config.Model;
            AiDraftEnabled = config.Enabled;
            AiDraftFallback = config.FallbackEnabled;
        }
        finally
        {
            _loading = previous;
        }

        _aiModelOptions.Clear();
        OnPropertyChanged(nameof(HasAiModelOptions));
    }

    private void ApplyProviderDefaults(LlmProviderChoice? provider)
    {
        LlmProviderInfo? info = provider is null ? null : LlmProviderInfo.ById(provider.Id);
        if (info is null) return;
        if (!string.IsNullOrWhiteSpace(info.DefaultApiUrl)) AiDraftApiUrl = info.DefaultApiUrl;
        if (!string.IsNullOrWhiteSpace(info.DefaultModel)) AiDraftModel = info.DefaultModel;
        AiStatus = $"已套用「{info.Name}」的默认地址与模型，可再改。";
    }

    private LlmConfig DraftToConfig(string name) => new()
    {
        Name = string.IsNullOrWhiteSpace(name) ? NewConfigName : name.Trim(),
        Provider = AiDraftProvider?.Id ?? "custom",
        ApiUrl = AiDraftApiUrl.Trim(),
        ApiKey = AiDraftApiKey.Trim(),
        Model = AiDraftModel.Trim(),
        Enabled = AiDraftEnabled,
        FallbackEnabled = AiDraftFallback,
        ReasoningEffort = AiReasoningEffort,
    };

    /// <summary>
    /// 落盘：写 AiConfigs/AiCurrentConfigName 与记忆、Agent 运行字段，
    /// 同时把当前配置镜像回旧三字段——尚未迁移到 AiConfigs 的调用方（AssistantViewModel）仍可工作。
    /// </summary>
    private async Task SaveAiSettingsAsync(IReadOnlyList<LlmConfig> configs, string currentName)
    {
        LlmConfig? current = FindByName(configs, currentName) ?? configs.FirstOrDefault();
        _settings = _settings with
        {
            AiConfigs = configs.ToList(),
            AiCurrentConfigName = current?.Name ?? currentName,
            AiEndpoint = current?.ApiUrl ?? _settings.AiEndpoint,
            AiApiKey = current?.ApiKey ?? _settings.AiApiKey,
            AiModel = current?.Model ?? _settings.AiModel,
            AiMaxToolRounds = AiMaxToolRounds,
            AiReasoningEffort = AiReasoningEffort,
            AiMemoryEnabled = AiMemoryEnabled,
            AiWebSearchEnabled = AiWebSearchEnabled,
        };

        try
        {
            await _settingsStore.SaveAsync(_settings).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            AiStatus = "保存失败：" + ex.Message;
        }
    }

    private async Task RefreshAiStorageAsync()
    {
        try
        {
            await _memory.LoadAsync().ConfigureAwait(true);
            _aiMemoryCount = _memory.Items.Count;
            OnPropertyChanged(nameof(AiMemoryCountText));
        }
        catch (Exception ex)
        {
            AiStatus = "读取长期记忆失败：" + ex.Message;
        }

        try
        {
            _aiConversationCount = await _conversations.CountAsync().ConfigureAwait(true);
            OnPropertyChanged(nameof(AiConversationCountText));
        }
        catch (Exception ex)
        {
            AiStatus = "读取聊天历史失败：" + ex.Message;
        }
    }

    [RelayCommand]
    private void ToggleDesktopLyrics() => Settings.ToggleDesktopLyricsCommand.Execute(null);

    [RelayCommand]
    private void ClearAudioCache() => Settings.ClearAudioCacheCommand.Execute(null);

    [RelayCommand]
    private void ClearAllCache() => Settings.ClearAllCacheCommand.Execute(null);

    [RelayCommand]
    private void ExportDiagnostics() => Settings.ExportDiagnosticsCommand.Execute(null);

    [RelayCommand]
    private void ScanPlugins() => Settings.ScanPluginsCommand.Execute(null);

    [RelayCommand]
    private void OpenBackup() => _navigation.Navigate(AppRoute.Backup);

    [RelayCommand]
    private void OpenDownloads() => _navigation.Navigate(AppRoute.Downloads);

    public async Task RemoveFolderAsync(string folder) => await Settings.RemoveFolderAsync(folder);

    public void SetVolume(double volume) => Settings.SetVolume(volume);

    public async Task CommitVolumeAsync() => await Settings.CommitVolumeAsync();

    public void PreviewGain(int index, double db) => Settings.PreviewGain(index, db);

    public async Task CommitEqualizerAsync() => await Settings.CommitEqualizerAsync();

    public async Task SelectPresetAsync(string key) => await Settings.SelectPresetAsync(key);

    public async Task ResetEqualizerAsync() => await Settings.ResetEqualizerAsync();

    public void SetEqualizerEnabled(bool enabled) => Settings.SetEqualizerEnabled(enabled);

    public void PreviewSoundEffects(int? bassBoost, int? loudness) => Settings.PreviewSoundEffects(bassBoost, loudness);

    public async Task CommitSoundEffectsAsync() => await Settings.CommitSoundEffectsAsync();

    public async Task SetSpatialEnabledAsync(bool enabled) => await Settings.SetSpatialEnabledAsync(enabled);

    public async Task SetCrossfadeEnabledAsync(bool enabled) => await Settings.SetCrossfadeEnabledAsync(enabled);

    public void PreviewCrossfadeSeconds(double seconds) => Settings.PreviewCrossfadeSeconds(seconds);

    public async Task CommitCrossfadeSecondsAsync() => await Settings.CommitCrossfadeSecondsAsync();

    // ======================= 插件中心 =======================

    /// <summary>插件安装根目录；View 只拿路径，打开资源管理器留在 code-behind。</summary>
    public string PluginDirectory => _pluginInstaller.PluginsRoot;

    public ObservableCollection<InstalledPluginRow> InstalledPlugins => _installedPlugins;

    public ObservableCollection<MarketPluginRow> MarketPlugins => _marketPlugins;

    public bool HasInstalledPlugins => _installedPlugins.Count > 0;

    public bool HasMarketPlugins => _marketPlugins.Count > 0;

    public bool CatalogEnabled
    {
        get => _catalogEnabled;
        private set
        {
            if (!SetProperty(ref _catalogEnabled, value)) return;
            OnPropertyChanged(nameof(CatalogToggleText));
        }
    }

    public string CatalogToggleText => _catalogEnabled ? "已启用（联网）" : "已关闭";

    public bool IsPluginBusy
    {
        get => _pluginBusy;
        private set
        {
            if (!SetProperty(ref _pluginBusy, value)) return;
            OnPropertyChanged(nameof(IsPluginIdle));
        }
    }

    public bool IsPluginIdle => !_pluginBusy;

    public bool IsMarketBusy
    {
        get => _marketBusy;
        private set
        {
            if (!SetProperty(ref _marketBusy, value)) return;
            OnPropertyChanged(nameof(IsMarketIdle));
        }
    }

    public bool IsMarketIdle => !_marketBusy;

    public string PluginStatus
    {
        get => _pluginStatus;
        private set => SetProperty(ref _pluginStatus, value);
    }

    public string MarketStatus
    {
        get => _marketStatus;
        private set => SetProperty(ref _marketStatus, value);
    }

    public string MarketTitle
    {
        get => _marketTitle;
        private set => SetProperty(ref _marketTitle, value);
    }

    public InstalledPluginRow? SelectedPlugin
    {
        get => _selectedPlugin;
        set
        {
            if (!SetProperty(ref _selectedPlugin, value)) return;
            OnPropertyChanged(nameof(HasPluginSelection));
        }
    }

    public bool HasPluginSelection => _selectedPlugin is not null;

    /// <summary>重新扫描插件目录（读盘），并刷新市场行的「已安装」标记。</summary>
    [RelayCommand]
    private async Task RefreshPluginsAsync()
    {
        if (IsPluginBusy) return;
        IsPluginBusy = true;
        try
        {
            IReadOnlyList<PluginDescriptor> descriptors = await _pluginRuntime.ScanAsync().ConfigureAwait(true);
            RebuildInstalledRows(descriptors);
            RebuildMarketRows();
            PluginStatus = descriptors.Count == 0
                ? "还没有安装插件：可以选 ZIP 包安装，或从插件市场安装。"
                : $"已扫描 {descriptors.Count} 个插件，{descriptors.Count(d => d.Problem is null)} 个可用。";
        }
        catch (Exception ex)
        {
            PluginStatus = "扫描插件失败：" + ex.Message;
        }
        finally
        {
            IsPluginBusy = false;
        }
    }

    /// <summary>启动选中的插件（进程/套接字），失败原因写进该行的徽标与状态栏。</summary>
    [RelayCommand]
    private async Task StartPluginAsync()
    {
        if (SelectedPlugin is not { } row)
        {
            PluginStatus = "先在列表里选一个插件。";
            return;
        }
        if (!row.Available)
        {
            PluginStatus = "插件清单有问题，先修好清单再启动：" + row.Problem;
            return;
        }
        if (!row.CanStart)
        {
            PluginStatus = "这条清单没有可用的 id，无法启动。";
            return;
        }
        if (IsPluginBusy) return;

        IsPluginBusy = true;
        PluginStatus = $"正在启动「{row.Name}」…";
        try
        {
            IPluginHost? host = await _pluginRuntime.StartAsync(row.Id).ConfigureAwait(true);
            if (host is null)
            {
                _runtimeStates[row.Id] = "启动失败：" + (_pluginRuntime.LastError ?? "未知原因");
                PluginStatus = _runtimeStates[row.Id];
            }
            else
            {
                _runtimeStates[row.Id] = "已启动";
                PluginStatus = $"「{row.Name}」已启动。";
            }
            RebuildInstalledFromRuntime();
        }
        catch (Exception ex)
        {
            PluginStatus = "启动失败：" + ex.Message;
        }
        finally
        {
            IsPluginBusy = false;
        }
    }

    /// <summary>停止选中插件；没有选中时停止全部。</summary>
    [RelayCommand]
    private async Task StopPluginAsync()
    {
        if (IsPluginBusy) return;
        InstalledPluginRow? row = SelectedPlugin;
        IsPluginBusy = true;
        try
        {
            if (row is null || row.Id.Length == 0)
            {
                await _pluginRuntime.StopAllAsync().ConfigureAwait(true);
                _runtimeStates.Clear();
                PluginStatus = "已停止全部插件。";
            }
            else
            {
                await _pluginRuntime.StopAsync(row.Id).ConfigureAwait(true);
                _runtimeStates[row.Id] = "未启动";
                PluginStatus = $"「{row.Name}」已停止。";
            }
            RebuildInstalledFromRuntime();
        }
        catch (Exception ex)
        {
            PluginStatus = "停止失败：" + ex.Message;
        }
        finally
        {
            IsPluginBusy = false;
        }
    }

    /// <summary>
    /// 安装本地 ZIP 包：选择器只给路径，安装器要 Stream。
    /// 桥接放 VM（选择器是 Core 抽象），打开文件流的类型走项目隐式 using，不引入新依赖。
    /// </summary>
    [RelayCommand]
    private async Task InstallPluginAsync()
    {
        if (IsPluginBusy) return;

        string? path = await _filePicker.PickFileAsync(new[] { ".zip" }, PluginDirectory).ConfigureAwait(true);
        if (string.IsNullOrWhiteSpace(path)) return;

        IsPluginBusy = true;
        PluginStatus = "正在安装插件包…";
        try
        {
            using FileStream stream = File.OpenRead(path);
            PluginInstallResult result = await _pluginInstaller.InstallAsync(stream).ConfigureAwait(true);
            PluginStatus = DescribeInstall(result);
            if (result.IsSuccess) await RescanAfterChangeAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            PluginStatus = "安装失败：" + ex.Message;
        }
        finally
        {
            IsPluginBusy = false;
        }
    }

    /// <summary>卸载选中插件：先停进程再删目录（Windows 上进程活着会锁文件）。</summary>
    [RelayCommand]
    private async Task UninstallPluginAsync()
    {
        if (SelectedPlugin is not { } row)
        {
            PluginStatus = "先在列表里选一个插件。";
            return;
        }
        if (IsPluginBusy) return;

        string key = row.UninstallKey;
        if (key.Length == 0)
        {
            PluginStatus = "无法确定插件 id，请用「打开插件目录」手动删除。";
            return;
        }

        IsPluginBusy = true;
        try
        {
            if (row.Id.Length > 0)
            {
                try
                {
                    await _pluginRuntime.StopAsync(row.Id).ConfigureAwait(true);
                }
                catch
                {
                    // 停止失败不影响继续卸载；删目录失败会在下面如实报告。
                }
            }

            bool removed = _pluginInstaller.Uninstall(key);
            _runtimeStates.Remove(key);
            PluginStatus = removed
                ? $"已卸载「{row.Name}」。"
                : "卸载失败：插件目录可能被占用，请先停止插件后重试。";
            await RescanAfterChangeAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            PluginStatus = "卸载失败：" + ex.Message;
        }
        finally
        {
            IsPluginBusy = false;
        }
    }

    /// <summary>市场开关：默认关闭，关闭时后端不会发起任何网络请求。</summary>
    public void SetCatalogEnabled(bool enabled)
    {
        _catalogClient.Enabled = enabled;
        CatalogEnabled = enabled;
        MarketStatus = enabled
            ? "插件市场已开启；点「拉取市场」联网获取列表。"
            : "插件市场已关闭；不会再发起任何网络请求。";
    }

    /// <summary>拉取市场清单；失败只显示原因，不抛（后端已把网络异常收敛成 null/失败结果）。</summary>
    [RelayCommand]
    private async Task FetchMarketAsync()
    {
        if (IsMarketBusy) return;
        if (!_catalogClient.Enabled)
        {
            MarketStatus = "先打开「启用插件市场」，再拉取列表。";
            return;
        }

        IsMarketBusy = true;
        MarketStatus = "正在拉取市场清单…";
        try
        {
            _marketIndex = await _catalogClient.FetchMarketIndexAsync().ConfigureAwait(true);
            RebuildMarketRows();

            if (_marketIndex is null)
            {
                MarketStatus = "拉取失败：市场清单不可达（已尝试全部候选源），或上游格式变了。";
                return;
            }
            MarketTitle = $"{_marketIndex.Name} · {_marketIndex.Plugins.Count} 个插件";
            MarketStatus = _marketIndex.Plugins.Count == 0
                ? "市场里还没有插件。"
                : "点「安装」即下载并安装到本机插件目录。";
        }
        catch (Exception ex)
        {
            MarketStatus = "拉取市场失败：" + ex.Message;
        }
        finally
        {
            IsMarketBusy = false;
        }
    }

    /// <summary>从市场安装：DownloadAsync（带摘要校验）→ 内存流 → 安装器。</summary>
    [RelayCommand]
    private async Task InstallMarketPluginAsync(MarketPluginRow? row)
    {
        if (row is null || IsMarketBusy) return;
        if (!_catalogClient.Enabled)
        {
            MarketStatus = "插件市场未启用。";
            return;
        }

        IsMarketBusy = true;
        MarketStatus = $"正在下载「{row.Name}」…";
        try
        {
            // 市场清单与 catalog 是两套模型；下载端只读 DownloadUrl/Sha256，这里按其形状映射一次。
            var catalogPlugin = new CatalogPlugin(
                row.Id, row.Name, 0, row.Version, PluginProtocol.Version, 1,
                row.DownloadUrl, row.Sha256, 0, "");
            PluginDownloadOutcome outcome = await _catalogClient.DownloadAsync(catalogPlugin).ConfigureAwait(true);
            if (!outcome.IsSuccess || outcome.Bytes is null)
            {
                MarketStatus = string.IsNullOrWhiteSpace(outcome.Message) ? "下载失败。" : outcome.Message;
                return;
            }

            using var stream = new MemoryStream(outcome.Bytes);
            PluginInstallResult install = await _pluginInstaller.InstallAsync(stream).ConfigureAwait(true);
            string checksum = outcome.Verified ? "已校验 SHA-256" : "上游未给摘要，未校验";
            MarketStatus = install.IsSuccess
                ? $"已安装「{row.Name}」（{checksum}）。"
                : DescribeInstall(install);
            if (install.IsSuccess) await RescanAfterChangeAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            MarketStatus = "安装失败：" + ex.Message;
        }
        finally
        {
            IsMarketBusy = false;
        }
    }

    private async Task RescanAfterChangeAsync()
    {
        IReadOnlyList<PluginDescriptor> descriptors = await _pluginRuntime.ScanAsync().ConfigureAwait(true);
        RebuildInstalledRows(descriptors);
        RebuildMarketRows();
    }

    private void RebuildInstalledFromRuntime() => RebuildInstalledRows(_pluginRuntime.Plugins);

    private void RebuildInstalledRows(IReadOnlyList<PluginDescriptor> descriptors)
    {
        _installedPlugins.Clear();
        foreach (PluginDescriptor descriptor in descriptors)
        {
            PluginManifest? manifest = descriptor.Manifest;
            string id = manifest?.Id ?? "";
            string name = manifest is null
                ? descriptor.Directory
                : (string.IsNullOrWhiteSpace(manifest.Name) ? manifest.Id : manifest.Name);
            bool available = descriptor.Problem is null && manifest is not null;
            string runtimeState = !available
                ? "不可用"
                : id.Length > 0 && _pluginRuntime.GetHost(id) is not null
                    ? "已启动"
                    : _runtimeStates.GetValueOrDefault(id, "未启动");

            _installedPlugins.Add(new InstalledPluginRow(
                id,
                name,
                manifest?.Version ?? "",
                manifest?.Author ?? "",
                descriptor.Directory,
                available,
                descriptor.Problem?.Message ?? "",
                runtimeState));
        }

        string? previous = _selectedPlugin?.UninstallKey;
        _selectedPlugin = previous is null
            ? _installedPlugins.FirstOrDefault()
            : _installedPlugins.FirstOrDefault(row => string.Equals(row.UninstallKey, previous, StringComparison.Ordinal));
        OnPropertyChanged(nameof(SelectedPlugin));
        OnPropertyChanged(nameof(HasPluginSelection));
        OnPropertyChanged(nameof(HasInstalledPlugins));
    }

    private void RebuildMarketRows()
    {
        _marketPlugins.Clear();
        if (_marketIndex is not null)
        {
            foreach (MarketPlugin item in _marketIndex.Plugins)
            {
                bool installed = _pluginRuntime.Plugins.Any(descriptor =>
                    descriptor.Manifest is { } manifest &&
                    PluginMarketRules.IsInstalled(item, manifest.Author, manifest.Id));
                _marketPlugins.Add(new MarketPluginRow(
                    item.PluginId,
                    string.IsNullOrWhiteSpace(item.DisplayName) ? item.Name : item.DisplayName,
                    item.Author,
                    item.Version,
                    string.IsNullOrWhiteSpace(item.ShortDescription) ? item.Description : item.ShortDescription,
                    item.DownloadUrl,
                    item.Sha256,
                    installed));
            }
        }

        OnPropertyChanged(nameof(HasMarketPlugins));
    }

    private static string DescribeInstall(PluginInstallResult result)
    {
        if (result.IsSuccess)
        {
            string name = string.IsNullOrWhiteSpace(result.DisplayName) ? result.PluginId : result.DisplayName;
            return $"已安装「{name}」v{result.Version}（id: {result.PluginId}）。";
        }
        return result.Status switch
        {
            PluginInstallStatus.Invalid => "包无效：" + result.Message,
            PluginInstallStatus.Rejected => "已拒绝安装：" + result.Message,
            _ => "安装失败：" + result.Message,
        };
    }

    // ======================= 关于 / 检查更新 =======================

    /// <summary>当前版本（含 v 前缀）；装载时从 <see cref="IUpdateService.CurrentVersion"/> 取。</summary>
    public string UpdateCurrentVersion =>
        _updateCurrentVersion.Length == 0 ? "当前版本未知" : "当前版本 " + _updateCurrentVersion;

    public bool IsUpdateChecking
    {
        get => _isUpdateChecking;
        private set
        {
            if (!SetProperty(ref _isUpdateChecking, value)) return;
            OnPropertyChanged(nameof(IsUpdateIdle));
            OnPropertyChanged(nameof(UpdateCheckButtonText));
        }
    }

    public bool IsUpdateIdle => !_isUpdateChecking;

    /// <summary>按钮文案：检查中 / 失败后可重试 / 平时检查更新。</summary>
    public string UpdateCheckButtonText => _isUpdateChecking ? "检查中…" : _updateFailed ? "重试检查" : "检查更新";

    /// <summary>
    /// 三态里只有 Available 才为 true。UpToDate 与 Unreachable 都不许落到这里 ——
    /// 断网说成「有新版本」和说成「已是最新」同样是错。
    /// </summary>
    public bool HasUpdateAvailable
    {
        get => _hasUpdateAvailable;
        private set => SetProperty(ref _hasUpdateAvailable, value);
    }

    public bool IsUpdateUpToDate
    {
        get => _isUpdateUpToDate;
        private set => SetProperty(ref _isUpdateUpToDate, value);
    }

    public bool UpdateFailed
    {
        get => _updateFailed;
        private set
        {
            if (!SetProperty(ref _updateFailed, value)) return;
            OnPropertyChanged(nameof(UpdateCheckButtonText));
        }
    }

    public string UpdateStatusText
    {
        get => _updateStatusText;
        private set => SetProperty(ref _updateStatusText, value);
    }

    public string UpdateLatestVersionText
    {
        get => _updateLatestVersionText;
        private set => SetProperty(ref _updateLatestVersionText, value);
    }

    public string UpdateReleaseName
    {
        get => _updateReleaseName;
        private set
        {
            if (!SetProperty(ref _updateReleaseName, value)) return;
            OnPropertyChanged(nameof(HasUpdateReleaseName));
        }
    }

    public bool HasUpdateReleaseName => _updateReleaseName.Length > 0;

    public string UpdatePublishedText
    {
        get => _updatePublishedText;
        private set
        {
            if (!SetProperty(ref _updatePublishedText, value)) return;
            OnPropertyChanged(nameof(HasUpdatePublishedText));
        }
    }

    public bool HasUpdatePublishedText => _updatePublishedText.Length > 0;

    /// <summary>发布说明纯文本（原 markdown 原文，已由 Core 截断并带「发布说明已截断」标记）。</summary>
    public string UpdateNotes
    {
        get => _updateNotes;
        private set
        {
            if (!SetProperty(ref _updateNotes, value)) return;
            OnPropertyChanged(nameof(HasUpdateNotes));
        }
    }

    public bool HasUpdateNotes => _updateNotes.Length > 0;

    /// <summary>分发包体积行，例如「分发包 · 42.1 MB」；无资产时为空。</summary>
    public string UpdateAssetLine
    {
        get => _updateAssetLine;
        private set
        {
            if (!SetProperty(ref _updateAssetLine, value)) return;
            OnPropertyChanged(nameof(HasUpdateAssetLine));
        }
    }

    public bool HasUpdateAssetLine => _updateAssetLine.Length > 0;

    /// <summary>下载地址：优先本平台资产，没有资产时退回 release 页面。</summary>
    public string UpdateDownloadUrl
    {
        get => _updateDownloadUrl;
        private set
        {
            if (!SetProperty(ref _updateDownloadUrl, value)) return;
            OnPropertyChanged(nameof(HasDownloadUrl));
        }
    }

    public bool HasDownloadUrl => _updateDownloadUrl.Length > 0;

    /// <summary>发布页地址；打开浏览器由 code-behind 做（VM 不碰 Launcher）。</summary>
    public string UpdateReleaseUrl
    {
        get => _updateReleaseUrl;
        private set
        {
            if (!SetProperty(ref _updateReleaseUrl, value)) return;
            OnPropertyChanged(nameof(HasReleaseUrl));
        }
    }

    public bool HasReleaseUrl => _updateReleaseUrl.Length > 0;

    /// <summary>检查更新：三态分开显示，Unreachable 绝不说成「已是最新」。</summary>
    [RelayCommand]
    private async Task CheckUpdateAsync()
    {
        if (IsUpdateChecking) return;

        IsUpdateChecking = true;
        UpdateStatusText = "正在检查更新…";
        try
        {
            UpdateCheckResult result = await _updateService.CheckAsync().ConfigureAwait(true);
            ApplyUpdateResult(result);
        }
        catch (OperationCanceledException)
        {
            // 本页不传 ct，走到这里说明外部取消了：既不是「最新」也不是「失败」，如实说。
            UpdateFailed = false;
            IsUpdateUpToDate = false;
            HasUpdateAvailable = false;
            UpdateStatusText = "检查已取消。";
        }
        catch (Exception ex)
        {
            // 契约是不抛；万一抛了也按「没问到」处理，绝不降级成「已是最新」。
            ApplyUpdateResult(UpdateCheckResult.Unreachable(_updateService.CurrentVersion, ex.Message));
        }
        finally
        {
            IsUpdateChecking = false;
        }
    }

    private void ApplyUpdateResult(UpdateCheckResult result)
    {
        string current = DisplayVersion(result.CurrentVersion);
        if (current.Length > 0)
        {
            _updateCurrentVersion = current;
            OnPropertyChanged(nameof(UpdateCurrentVersion));
        }

        switch (result.Status)
        {
            case UpdateStatus.Available:
                UpdateFailed = false;
                IsUpdateUpToDate = false;
                HasUpdateAvailable = true;
                UpdateStatusText = "发现新版本 v" + (string.IsNullOrWhiteSpace(result.LatestVersion) ? "?" : result.LatestVersion);
                UpdateLatestVersionText = string.IsNullOrWhiteSpace(result.LatestVersion)
                    ? "新版本"
                    : "新版本 v" + result.LatestVersion;
                UpdateReleaseName = result.ReleaseName ?? "";
                UpdatePublishedText = FormatPublishedAt(result.PublishedAt);
                UpdateNotes = result.ReleaseNotes ?? "";
                UpdateAssetLine = BuildAssetLine(result.WindowsAsset);
                UpdateDownloadUrl = result.WindowsAsset?.Url ?? result.ReleaseUrl ?? "";
                UpdateReleaseUrl = result.ReleaseUrl ?? "";
                break;

            case UpdateStatus.UpToDate:
                UpdateFailed = false;
                HasUpdateAvailable = false;
                IsUpdateUpToDate = true;
                UpdateStatusText = string.IsNullOrWhiteSpace(result.LatestVersion)
                    ? "已是最新版本。"
                    : "已是最新版本（v" + result.LatestVersion + "）。";
                ClearNewVersionBlock();
                UpdateReleaseUrl = result.ReleaseUrl ?? "";
                break;

            default:
                // Unreachable：没问到，不能判断新旧，必须保留重试入口并显示原因。
                HasUpdateAvailable = false;
                IsUpdateUpToDate = false;
                UpdateFailed = true;
                string reason = result.Error
                                ?? _updateService.LastError
                                ?? "网络不可达，稍后再试。";
                UpdateStatusText = "检查失败：" + reason;
                ClearNewVersionBlock();
                // 上一次成功检查拿到的链接已经过期，失败态不提供下载入口。
                UpdateReleaseUrl = "";
                break;
        }
    }

    /// <summary>清掉上一次「有新版本」的信息，避免三态切换后留下过期内容。</summary>
    private void ClearNewVersionBlock()
    {
        UpdateLatestVersionText = "";
        UpdateReleaseName = "";
        UpdatePublishedText = "";
        UpdateNotes = "";
        UpdateAssetLine = "";
        UpdateDownloadUrl = "";
    }

    private static string DisplayVersion(string? version)
    {
        string value = (version ?? "").Trim();
        if (value.Length == 0) return "";
        return value.StartsWith('v') || value.StartsWith('V') ? value : "v" + value;
    }

    private static string FormatPublishedAt(DateTimeOffset? publishedAt)
        => publishedAt is null ? "" : "发布于 " + publishedAt.Value.ToLocalTime().ToString("yyyy-MM-dd");

    private static string BuildAssetLine(UpdateAsset? asset)
    {
        if (asset is null) return "";
        string size = asset.SizeText;
        return size.Length == 0 ? "分发包 · 体积未知" : "分发包 · " + size;
    }

    // ======================= 歌词规则（Lyrico） =======================

    public static IReadOnlyList<LyricsFormatOption> LyricsFormats { get; } =
        LyricsFormatCatalog.All
            .Select(format => new LyricsFormatOption(
                LyricsFormatCatalog.Key(format),
                LyricsFormatCatalog.Label(format)))
            .ToList();

    public IReadOnlyList<LyricsFormatOption> LyricsFormatOptions => LyricsFormats;

    /// <summary>字符映射行（可增删，改完统一保存）。</summary>
    public ObservableCollection<LyricsMappingRow> LyricsMappingRows { get; } = new();

    public bool HasLyricsMappingRows => LyricsMappingRows.Count > 0;

    public bool IsLyricsRulesBusy
    {
        get => _lyricsRulesBusy;
        private set
        {
            if (!SetProperty(ref _lyricsRulesBusy, value)) return;
            OnPropertyChanged(nameof(IsLyricsRulesIdle));
        }
    }

    public bool IsLyricsRulesIdle => !_lyricsRulesBusy;

    public string LyricsRulesStatus
    {
        get => _lyricsRulesStatus;
        private set => SetProperty(ref _lyricsRulesStatus, value);
    }

    // ---- 清理规则（5 条） ----

    public bool LyricsRemoveCreditLines
    {
        get => _lyricsDraft.Cleanup.RemoveCreditLines;
        set => SetLyricsDraft(
            _lyricsDraft with { Cleanup = _lyricsDraft.Cleanup with { RemoveCreditLines = value } },
            nameof(LyricsRemoveCreditLines));
    }

    public bool LyricsRemoveEmptyLines
    {
        get => _lyricsDraft.Cleanup.RemoveEmptyLines;
        set => SetLyricsDraft(
            _lyricsDraft with { Cleanup = _lyricsDraft.Cleanup with { RemoveEmptyLines = value } },
            nameof(LyricsRemoveEmptyLines));
    }

    public bool LyricsTrimLines
    {
        get => _lyricsDraft.Cleanup.TrimLines;
        set => SetLyricsDraft(
            _lyricsDraft with { Cleanup = _lyricsDraft.Cleanup with { TrimLines = value } },
            nameof(LyricsTrimLines));
    }

    public bool LyricsRemoveMetadataTags
    {
        get => _lyricsDraft.Cleanup.RemoveMetadataTags;
        set => SetLyricsDraft(
            _lyricsDraft with { Cleanup = _lyricsDraft.Cleanup with { RemoveMetadataTags = value } },
            nameof(LyricsRemoveMetadataTags));
    }

    public bool LyricsDedupeTimestamps
    {
        get => _lyricsDraft.Cleanup.DedupeTimestamps;
        set => SetLyricsDraft(
            _lyricsDraft with { Cleanup = _lyricsDraft.Cleanup with { DedupeTimestamps = value } },
            nameof(LyricsDedupeTimestamps));
    }

    // ---- 艺人拆分 ----

    public bool LyricsArtistSplitEnabled
    {
        get => _lyricsDraft.ArtistSplit.Enabled;
        set => SetLyricsDraft(
            _lyricsDraft with { ArtistSplit = _lyricsDraft.ArtistSplit with { Enabled = value } },
            nameof(LyricsArtistSplitEnabled));
    }

    /// <summary>分隔符文本（逗号分隔的编辑形态）；只在保存时解析成列表，避免打字过程中被规范化。</summary>
    public string LyricsSeparatorsText
    {
        get => _lyricsSeparatorsText;
        set => SetProperty(ref _lyricsSeparatorsText, value);
    }

    public string LyricsJoinSeparator
    {
        get => _lyricsJoinSeparator;
        set => SetProperty(ref _lyricsJoinSeparator, value);
    }

    // ---- 字符映射 ----

    public bool LyricsMappingEnabled
    {
        get => _lyricsDraft.CharacterMapping.Enabled;
        set => SetLyricsDraft(
            _lyricsDraft with { CharacterMapping = _lyricsDraft.CharacterMapping with { Enabled = value } },
            nameof(LyricsMappingEnabled));
    }

    // ---- 默认格式 / 默认覆盖 ----

    public LyricsFormatOption SelectedLyricsFormat
    {
        get => _lyricsFormatChoice;
        set
        {
            LyricsFormatOption next = value ?? LyricsFormats[0];
            if (!SetProperty(ref _lyricsFormatChoice, next)) return;
            SetLyricsDraft(_lyricsDraft with { DefaultLyricsFormat = next.Key }, nameof(SelectedLyricsFormat));
        }
    }

    public bool LyricsDefaultOverwrite
    {
        get => _lyricsDraft.DefaultOverwrite;
        set => SetLyricsDraft(_lyricsDraft with { DefaultOverwrite = value }, nameof(LyricsDefaultOverwrite));
    }

    // ---- 编辑字段可见性（8 项） ----

    public bool LyricsShowAlbumArtist
    {
        get => _lyricsDraft.EditFields.AlbumArtist;
        set => SetEditField("albumArtist", value, nameof(LyricsShowAlbumArtist));
    }

    public bool LyricsShowGenre
    {
        get => _lyricsDraft.EditFields.Genre;
        set => SetEditField("genre", value, nameof(LyricsShowGenre));
    }

    public bool LyricsShowDate
    {
        get => _lyricsDraft.EditFields.Date;
        set => SetEditField("date", value, nameof(LyricsShowDate));
    }

    public bool LyricsShowTrackNumber
    {
        get => _lyricsDraft.EditFields.TrackNumber;
        set => SetEditField("trackNumber", value, nameof(LyricsShowTrackNumber));
    }

    public bool LyricsShowDiscNumber
    {
        get => _lyricsDraft.EditFields.DiscNumber;
        set => SetEditField("discNumber", value, nameof(LyricsShowDiscNumber));
    }

    public bool LyricsShowComposer
    {
        get => _lyricsDraft.EditFields.Composer;
        set => SetEditField("composer", value, nameof(LyricsShowComposer));
    }

    public bool LyricsShowLyricist
    {
        get => _lyricsDraft.EditFields.Lyricist;
        set => SetEditField("lyricist", value, nameof(LyricsShowLyricist));
    }

    public bool LyricsShowComment
    {
        get => _lyricsDraft.EditFields.Comment;
        set => SetEditField("comment", value, nameof(LyricsShowComment));
    }

    /// <summary>保存规则：全页唯一持久点（不随每个开关写盘）。</summary>
    [RelayCommand]
    private async Task SaveLyricsRulesAsync()
    {
        if (IsLyricsRulesBusy) return;

        IsLyricsRulesBusy = true;
        LyricsRulesStatus = "正在保存歌词规则…";
        try
        {
            LyricsSettings next = BuildLyricsSettings();
            await _lyricsSettingsStore.SaveAsync(next).ConfigureAwait(true);
            _lyricsRules = next;
            ApplyLyricsDraft(next);
            LyricsRulesStatus = next.Cleanup.IsNoOp && !next.ArtistSplit.Enabled && !next.CharacterMapping.Enabled
                ? "已保存（清理规则全关，写入时只做格式编码）。"
                : "已保存；批量转换、匹配歌词与歌曲工具写词立即使用新规则。";
        }
        catch (Exception ex)
        {
            LyricsRulesStatus = "保存失败：" + ex.Message;
        }
        finally
        {
            IsLyricsRulesBusy = false;
        }
    }

    [RelayCommand]
    private async Task ResetLyricsRulesAsync()
    {
        if (IsLyricsRulesBusy) return;

        IsLyricsRulesBusy = true;
        try
        {
            await _lyricsSettingsStore.ResetAsync().ConfigureAwait(true);
            await LoadLyricsRulesAsync().ConfigureAwait(true);
            LyricsRulesStatus = "已恢复默认歌词规则。";
        }
        catch (Exception ex)
        {
            LyricsRulesStatus = "恢复默认失败：" + ex.Message;
        }
        finally
        {
            IsLyricsRulesBusy = false;
        }
    }

    public void AddMappingRow()
    {
        LyricsMappingRows.Add(new LyricsMappingRow());
        OnPropertyChanged(nameof(HasLyricsMappingRows));
        LyricsRulesStatus = "已加一行映射：填原文与替换后点「保存规则」。";
    }

    public void RemoveMappingRow(LyricsMappingRow? row)
    {
        if (row is null || !LyricsMappingRows.Remove(row)) return;
        OnPropertyChanged(nameof(HasLyricsMappingRows));
        LyricsRulesStatus = "已移除一行映射，点「保存规则」生效。";
    }

    private void SetEditField(string key, bool value, string propertyName)
        => SetLyricsDraft(
            _lyricsDraft with { EditFields = _lyricsDraft.EditFields.Toggle(key, value) },
            propertyName);

    /// <summary>换一份草稿并只通知受影响的属性（草稿是整份 record，不存在逐字段状态）。</summary>
    private void SetLyricsDraft(LyricsSettings next, string propertyName)
    {
        if (_lyricsDraft == next) return;
        _lyricsDraft = next;
        OnPropertyChanged(propertyName);
    }

    private async Task LoadLyricsRulesAsync()
    {
        try
        {
            _lyricsRules = await _lyricsSettingsStore.GetAsync().ConfigureAwait(true);
            ApplyLyricsDraft(_lyricsRules);
        }
        catch (Exception ex)
        {
            LyricsRulesStatus = "读取歌词规则失败：" + ex.Message;
        }
    }

    private void OnLyricsSettingsChanged(object? sender, LyricsSettings settings)
        => _ui.Post(() =>
        {
            // 可能在任意线程触发（本页保存、批量页、其它入口）；切回 UI 线程再刷新草稿。
            _lyricsRules = settings;
            ApplyLyricsDraft(settings);
            LyricsRulesStatus = "歌词规则已更新，表单已同步。";
        });

    private void ApplyLyricsDraft(LyricsSettings settings)
    {
        _lyricsDraft = settings;
        _lyricsSeparatorsText = string.Join(", ", settings.ArtistSplit.Separators);
        _lyricsJoinSeparator = settings.ArtistSplit.JoinSeparator;

        LyricsMappingRows.Clear();
        foreach (KeyValuePair<string, string> pair in settings.CharacterMapping.Pairs
                     .OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            LyricsMappingRows.Add(new LyricsMappingRow(pair.Key, pair.Value));
        }

        _lyricsFormatChoice = LyricsFormats.FirstOrDefault(option =>
                                 option.Key.Equals(settings.DefaultLyricsFormat, StringComparison.OrdinalIgnoreCase))
                             ?? LyricsFormats[0];

        OnPropertyChanged(nameof(LyricsRemoveCreditLines));
        OnPropertyChanged(nameof(LyricsRemoveEmptyLines));
        OnPropertyChanged(nameof(LyricsTrimLines));
        OnPropertyChanged(nameof(LyricsRemoveMetadataTags));
        OnPropertyChanged(nameof(LyricsDedupeTimestamps));
        OnPropertyChanged(nameof(LyricsArtistSplitEnabled));
        OnPropertyChanged(nameof(LyricsSeparatorsText));
        OnPropertyChanged(nameof(LyricsJoinSeparator));
        OnPropertyChanged(nameof(LyricsMappingEnabled));
        OnPropertyChanged(nameof(SelectedLyricsFormat));
        OnPropertyChanged(nameof(LyricsDefaultOverwrite));
        OnPropertyChanged(nameof(LyricsShowAlbumArtist));
        OnPropertyChanged(nameof(LyricsShowGenre));
        OnPropertyChanged(nameof(LyricsShowDate));
        OnPropertyChanged(nameof(LyricsShowTrackNumber));
        OnPropertyChanged(nameof(LyricsShowDiscNumber));
        OnPropertyChanged(nameof(LyricsShowComposer));
        OnPropertyChanged(nameof(LyricsShowLyricist));
        OnPropertyChanged(nameof(LyricsShowComment));
        OnPropertyChanged(nameof(HasLyricsMappingRows));
    }

    private LyricsSettings BuildLyricsSettings()
    {
        var pairs = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (LyricsMappingRow row in LyricsMappingRows)
        {
            string key = row.Source.Trim();
            if (key.Length == 0) continue;              // 空键一律跳过（与 Android 一致）
            pairs[key] = row.Target;
        }

        string join = string.IsNullOrWhiteSpace(_lyricsJoinSeparator) ? "/" : _lyricsJoinSeparator.Trim();
        return _lyricsDraft with
        {
            ArtistSplit = _lyricsDraft.ArtistSplit with
            {
                Separators = ParseSeparators(_lyricsSeparatorsText),
                JoinSeparator = join,
            },
            CharacterMapping = _lyricsDraft.CharacterMapping with { Pairs = pairs },
            DefaultLyricsFormat = _lyricsFormatChoice.Key,
        };
    }

    /// <summary>
    /// 把「逗号分隔的文本框」解析回分隔符列表；全空时回退默认值（不可清空成全无分隔符）。
    /// 只按逗号/换行切分 —— 分号本身就是合法分隔符，用它切会把默认值拆坏。
    /// </summary>
    private static IReadOnlyList<string> ParseSeparators(string text)
    {
        var result = new List<string>();
        foreach (string part in (text ?? "").Split(new[] { ',', '，', '\n', '\r' }))
        {
            string value = part.Trim();
            if (value.Length == 0 || result.Contains(value, StringComparer.Ordinal)) continue;
            result.Add(value);
        }
        return result.Count == 0 ? ArtistSplitConfig.DefaultSeparators : result;
    }

    // ======================= 诊断包导出（关于分区） =======================

    public bool IsDiagnosticExporting
    {
        get => _isDiagnosticExporting;
        private set
        {
            if (!SetProperty(ref _isDiagnosticExporting, value)) return;
            OnPropertyChanged(nameof(IsDiagnosticIdle));
            OnPropertyChanged(nameof(DiagnosticButtonText));
        }
    }

    public bool IsDiagnosticIdle => !_isDiagnosticExporting;

    public string DiagnosticButtonText => _isDiagnosticExporting ? "正在导出…" : "导出诊断包";

    /// <summary>失败态单独标记：状态行用红色显示，绝不把失败说成已导出。</summary>
    public bool DiagnosticFailed
    {
        get => _diagnosticFailed;
        private set => SetProperty(ref _diagnosticFailed, value);
    }

    public string DiagnosticStatusText
    {
        get => _diagnosticStatusText;
        private set => SetProperty(ref _diagnosticStatusText, value);
    }

    /// <summary>最近一次成功导出的 zip 完整路径（只读展示，可选中复制）。</summary>
    public string DiagnosticPackagePath
    {
        get => _diagnosticPackagePath;
        private set
        {
            if (!SetProperty(ref _diagnosticPackagePath, value)) return;
            OnPropertyChanged(nameof(HasDiagnosticPackage));
        }
    }

    public bool HasDiagnosticPackage => _diagnosticPackagePath.Length > 0;

    /// <summary>条目数 / 总大小 / 是否含崩溃日志。</summary>
    public string DiagnosticSummaryText
    {
        get => _diagnosticSummaryText;
        private set
        {
            if (!SetProperty(ref _diagnosticSummaryText, value)) return;
            OnPropertyChanged(nameof(HasDiagnosticSummary));
        }
    }

    public bool HasDiagnosticSummary => _diagnosticSummaryText.Length > 0;

    /// <summary>导出诊断包：防重入；失败只写状态（保留再次点击重试的语义）。</summary>
    [RelayCommand]
    private async Task ExportDiagnosticAsync()
    {
        if (IsDiagnosticExporting) return;

        IsDiagnosticExporting = true;
        DiagnosticFailed = false;
        DiagnosticStatusText = "正在打包运行日志、最近崩溃与系统信息…";
        try
        {
            DiagnosticPackageResult result = await _diagnosticPackages.ExportAsync().ConfigureAwait(true);
            if (result.IsSuccess && !string.IsNullOrWhiteSpace(result.ZipPath))
            {
                DiagnosticPackagePath = result.ZipPath!;
                DiagnosticSummaryText = BuildDiagnosticSummary(result);
                DiagnosticFailed = false;
                DiagnosticStatusText = "已导出诊断包；把下方 zip 路径附在反馈里即可。";
            }
            else
            {
                ClearDiagnosticPackage();
                DiagnosticFailed = true;
                DiagnosticStatusText = "导出失败："
                    + (string.IsNullOrWhiteSpace(result.Error) ? "未知原因，可再点一次重试。" : result.Error);
            }
        }
        catch (OperationCanceledException)
        {
            ClearDiagnosticPackage();
            DiagnosticFailed = false;
            DiagnosticStatusText = "导出已取消。";
        }
        catch (Exception ex)
        {
            // 契约是不抛；万一抛了也只能算失败，不能显示成已导出。
            ClearDiagnosticPackage();
            DiagnosticFailed = true;
            DiagnosticStatusText = "导出失败：" + ex.Message;
        }
        finally
        {
            IsDiagnosticExporting = false;
        }
    }

    /// <summary>诊断包所在目录；View 只拿路径，打开资源管理器交给 code-behind。</summary>
    public string OpenDiagnosticFolder()
    {
        int index = _diagnosticPackagePath.LastIndexOfAny(new[] { '\\', '/' });
        return index > 0 ? _diagnosticPackagePath[..index] : "";
    }

    private void ClearDiagnosticPackage()
    {
        DiagnosticPackagePath = "";
        DiagnosticSummaryText = "";
    }

    private static string BuildDiagnosticSummary(DiagnosticPackageResult result)
    {
        string size = FormatDiagnosticSize(result.TotalBytes);
        string crash = result.CrashIncluded ? "含最近崩溃日志" : "无崩溃日志";
        return $"包含 {result.EntryCount} 个条目 · {size} · {crash}";
    }

    private static string FormatDiagnosticSize(long bytes)
    {
        if (bytes <= 0) return "0 B";
        if (bytes >= 1_048_576) return $"{bytes / 1_048_576.0:0.0} MB";
        if (bytes >= 1024) return $"{bytes / 1024.0:0.0} KB";
        return $"{bytes} B";
    }

    // ======================= 桌面歌词 =======================

    public IReadOnlyList<string> DesktopLyricColorSwatches => DesktopLyricSettings.ColorSwatches;

    /// <summary>启用开关读「已保存值」，避免草稿里的未保存改动影响窗口开关。</summary>
    public bool DesktopLyricEnabled => _desktopLyric.Enabled;

    public bool IsDesktopLyricBusy
    {
        get => _desktopLyricBusy;
        private set
        {
            if (!SetProperty(ref _desktopLyricBusy, value)) return;
            OnPropertyChanged(nameof(IsDesktopLyricIdle));
        }
    }

    public bool IsDesktopLyricIdle => !_desktopLyricBusy;

    public string DesktopLyricStatus
    {
        get => _desktopLyricStatus;
        private set => SetProperty(ref _desktopLyricStatus, value);
    }

    public double DesktopLyricFontSize
    {
        get => _desktopLyricDraft.FontSize;
        set
        {
            double clamped = DesktopLyricSettings.ClampFontSize(value);
            if (Math.Abs(_desktopLyricDraft.FontSize - clamped) < 0.001) return;
            _desktopLyricDraft = _desktopLyricDraft with { FontSize = clamped };
            MarkDesktopLyricDirty();
            OnPropertyChanged();
            OnPropertyChanged(nameof(DesktopLyricFontSizeText));
        }
    }

    public string DesktopLyricFontSizeText => $"{_desktopLyricDraft.FontSize:0} px";

    public double DesktopLyricBackgroundOpacity
    {
        get => _desktopLyricDraft.BackgroundOpacity;
        set
        {
            double clamped = DesktopLyricSettings.ClampBackgroundOpacity(value);
            if (Math.Abs(_desktopLyricDraft.BackgroundOpacity - clamped) < 0.001) return;
            _desktopLyricDraft = _desktopLyricDraft with { BackgroundOpacity = clamped };
            MarkDesktopLyricDirty();
            OnPropertyChanged();
            OnPropertyChanged(nameof(DesktopLyricBackgroundOpacityText));
        }
    }

    public string DesktopLyricBackgroundOpacityText => $"{_desktopLyricDraft.BackgroundOpacity * 100:0}%";

    public double DesktopLyricPosYRatio
    {
        get => _desktopLyricDraft.PosYRatio;
        set
        {
            double clamped = DesktopLyricSettings.ClampPosYRatio(value);
            if (Math.Abs(_desktopLyricDraft.PosYRatio - clamped) < 0.001) return;
            _desktopLyricDraft = _desktopLyricDraft with { PosYRatio = clamped };
            MarkDesktopLyricDirty();
            OnPropertyChanged();
            OnPropertyChanged(nameof(DesktopLyricPosYText));
        }
    }

    public string DesktopLyricPosYText => $"距屏幕顶部 {_desktopLyricDraft.PosYRatio * 100:0}%";

    public bool DesktopLyricLocked
    {
        get => _desktopLyricDraft.Locked;
        set
        {
            if (_desktopLyricDraft.Locked == value) return;
            _desktopLyricDraft = _desktopLyricDraft with { Locked = value };
            MarkDesktopLyricDirty();
            OnPropertyChanged();
        }
    }

    public bool DesktopLyricTopmost
    {
        get => _desktopLyricDraft.Topmost;
        set
        {
            if (_desktopLyricDraft.Topmost == value) return;
            _desktopLyricDraft = _desktopLyricDraft with { Topmost = value };
            MarkDesktopLyricDirty();
            OnPropertyChanged();
        }
    }

    public bool DesktopLyricSingleLine => _desktopLyricDraft.LineMode == DesktopLyricLineMode.SingleLine;

    public bool DesktopLyricDoubleLine => _desktopLyricDraft.LineMode == DesktopLyricLineMode.DoubleLine;

    /// <summary>正文色输入框（可手输 Hex）；保存时校验，非法则回退。</summary>
    public string DesktopLyricTextColorHex
    {
        get => _desktopLyricTextColorHex;
        set => SetProperty(ref _desktopLyricTextColorHex, value);
    }

    public string DesktopLyricHighlightColorHex
    {
        get => _desktopLyricHighlightColorHex;
        set => SetProperty(ref _desktopLyricHighlightColorHex, value);
    }

    /// <summary>正文色色板选中项；选中即写入 Hex 输入框。</summary>
    public string? DesktopLyricTextSwatch
    {
        get => _desktopLyricTextSwatch;
        set
        {
            if (!SetProperty(ref _desktopLyricTextSwatch, value)) return;
            if (!string.IsNullOrWhiteSpace(value)) DesktopLyricTextColorHex = value!;
        }
    }

    public string? DesktopLyricHighlightSwatch
    {
        get => _desktopLyricHighlightSwatch;
        set
        {
            if (!SetProperty(ref _desktopLyricHighlightSwatch, value)) return;
            if (!string.IsNullOrWhiteSpace(value)) DesktopLyricHighlightColorHex = value!;
        }
    }

    /// <summary>桌面歌词启用开关：立即开/关悬浮窗并落盘（样式草稿保持不变）。</summary>
    public async Task SetDesktopLyricEnabledAsync(bool enabled)
    {
        try
        {
            _desktopLyric = _desktopLyric with { Enabled = enabled };
            _desktopLyricsWindow.SetEnabled(enabled);
            OnPropertyChanged(nameof(DesktopLyricEnabled));
            await _desktopLyricSettings.SaveAsync(_desktopLyric).ConfigureAwait(true);
            DesktopLyricStatus = enabled ? "桌面歌词已开启。" : "桌面歌词已关闭。";
        }
        catch (Exception ex)
        {
            DesktopLyricStatus = "切换桌面歌词失败：" + ex.Message;
        }
    }

    /// <summary>单行/双行（RadioButton 的 Checked 事件转过来）。</summary>
    public void SetDesktopLyricLineMode(bool doubleLine)
    {
        DesktopLyricLineMode mode = doubleLine ? DesktopLyricLineMode.DoubleLine : DesktopLyricLineMode.SingleLine;
        if (_desktopLyricDraft.LineMode == mode) return;
        _desktopLyricDraft = _desktopLyricDraft with { LineMode = mode };
        MarkDesktopLyricDirty();
        OnPropertyChanged(nameof(DesktopLyricSingleLine));
        OnPropertyChanged(nameof(DesktopLyricDoubleLine));
    }

    /// <summary>保存桌面歌词设置：样式的唯一持久点（开关除外，开关即时生效）。</summary>
    [RelayCommand]
    private async Task SaveDesktopLyricAsync()
    {
        if (IsDesktopLyricBusy) return;

        IsDesktopLyricBusy = true;
        DesktopLyricStatus = "正在保存桌面歌词设置…";
        try
        {
            if (!TryResolveColor(_desktopLyricTextColorHex, _desktopLyric.TextColor, "正文色", out string textColor)
                | !TryResolveColor(_desktopLyricHighlightColorHex, _desktopLyric.HighlightColor, "高亮色", out string highlightColor))
            {
                // 非法颜色：回退输入框，不把错值写进盘。
                DesktopLyricTextColorHex = _desktopLyric.TextColor;
                DesktopLyricHighlightColorHex = _desktopLyric.HighlightColor;
                return;
            }

            DesktopLyricSettings next = _desktopLyricDraft with
            {
                TextColor = textColor,
                HighlightColor = highlightColor,
            };
            await _desktopLyricSettings.SaveAsync(next).ConfigureAwait(true);

            // store 已 Normalize 并（同步）触发过 Changed：用它回填，让钳位结果可见。
            ApplyDesktopLyricDraft(_desktopLyric);
            DesktopLyricStatus = "已保存；悬浮窗的字号/颜色/透明度/行数/位置/锁定已生效。";
        }
        catch (Exception ex)
        {
            DesktopLyricStatus = "保存失败：" + ex.Message;
        }
        finally
        {
            IsDesktopLyricBusy = false;
        }
    }

    [RelayCommand]
    private async Task ResetDesktopLyricAsync()
    {
        if (IsDesktopLyricBusy) return;

        IsDesktopLyricBusy = true;
        try
        {
            await _desktopLyricSettings.ResetAsync().ConfigureAwait(true);
            await LoadDesktopLyricAsync().ConfigureAwait(true);
            DesktopLyricStatus = "已恢复默认桌面歌词设置。";
        }
        catch (Exception ex)
        {
            DesktopLyricStatus = "恢复默认失败：" + ex.Message;
        }
        finally
        {
            IsDesktopLyricBusy = false;
        }
    }

    /// <summary>悬浮窗拖动结束回报的新位置比例（窗口自己算好再交回来）。</summary>
    public async Task SaveDesktopLyricPositionAsync(double ratio)
    {
        try
        {
            double clamped = DesktopLyricSettings.ClampPosYRatio(ratio);
            _desktopLyric = _desktopLyric with { PosYRatio = clamped };
            await _desktopLyricSettings.SaveAsync(_desktopLyric).ConfigureAwait(true);

            if (_desktopLyricDirty)
            {
                _desktopLyricDraft = _desktopLyricDraft with { PosYRatio = clamped };
            }
            else
            {
                ApplyDesktopLyricDraft(_desktopLyric);
            }

            OnPropertyChanged(nameof(DesktopLyricPosYRatio));
            OnPropertyChanged(nameof(DesktopLyricPosYText));
            DesktopLyricStatus = $"悬浮窗位置已保存（距顶部 {clamped * 100:0}%）。";
        }
        catch (Exception ex)
        {
            DesktopLyricStatus = "保存悬浮窗位置失败：" + ex.Message;
        }
    }

    private async Task LoadDesktopLyricAsync()
    {
        try
        {
            _desktopLyric = await _desktopLyricSettings.GetAsync().ConfigureAwait(true);
            ApplyDesktopLyricDraft(_desktopLyric);
        }
        catch (Exception ex)
        {
            DesktopLyricStatus = "读取桌面歌词设置失败：" + ex.Message;
        }
    }

    private void OnDesktopLyricSettingsChanged(object? sender, DesktopLyricSettings settings)
        => _ui.Post(() =>
        {
            _desktopLyric = settings;
            OnPropertyChanged(nameof(DesktopLyricEnabled));
            if (_desktopLyricDirty) return;   // 用户正在改：别覆盖草稿
            ApplyDesktopLyricDraft(settings);
        });

    private void ApplyDesktopLyricDraft(DesktopLyricSettings settings)
    {
        _desktopLyric = settings;
        _desktopLyricDraft = settings;
        _desktopLyricTextColorHex = settings.TextColor;
        _desktopLyricHighlightColorHex = settings.HighlightColor;
        _desktopLyricTextSwatch = FindDesktopLyricSwatch(settings.TextColor);
        _desktopLyricHighlightSwatch = FindDesktopLyricSwatch(settings.HighlightColor);
        _desktopLyricDirty = false;

        OnPropertyChanged(nameof(DesktopLyricEnabled));
        OnPropertyChanged(nameof(DesktopLyricFontSize));
        OnPropertyChanged(nameof(DesktopLyricFontSizeText));
        OnPropertyChanged(nameof(DesktopLyricBackgroundOpacity));
        OnPropertyChanged(nameof(DesktopLyricBackgroundOpacityText));
        OnPropertyChanged(nameof(DesktopLyricPosYRatio));
        OnPropertyChanged(nameof(DesktopLyricPosYText));
        OnPropertyChanged(nameof(DesktopLyricLocked));
        OnPropertyChanged(nameof(DesktopLyricTopmost));
        OnPropertyChanged(nameof(DesktopLyricSingleLine));
        OnPropertyChanged(nameof(DesktopLyricDoubleLine));
        OnPropertyChanged(nameof(DesktopLyricTextColorHex));
        OnPropertyChanged(nameof(DesktopLyricHighlightColorHex));
        OnPropertyChanged(nameof(DesktopLyricTextSwatch));
        OnPropertyChanged(nameof(DesktopLyricHighlightSwatch));
    }

    private void MarkDesktopLyricDirty()
    {
        if (_desktopLyricDirty) return;
        _desktopLyricDirty = true;
        DesktopLyricStatus = "有未保存的改动，点「保存设置」生效。";
    }

    /// <summary>校验颜色输入：合法返回规整后的 #AARRGGBB，非法写状态并回退。</summary>
    private bool TryResolveColor(string? hex, string fallback, string label, out string color)
    {
        if (DesktopLyricSettings.TryParseColor(hex, out uint argb) && argb != 0)
        {
            color = DesktopLyricSettings.FormatColor(argb);
            return true;
        }

        color = DesktopLyricSettings.NormalizeColor(fallback);
        DesktopLyricStatus = $"{label}不是合法颜色（用 #RRGGBB 或 #AARRGGBB），已回退为 {color}。";
        return false;
    }

    private static string? FindDesktopLyricSwatch(string color) =>
        DesktopLyricSettings.ColorSwatches.FirstOrDefault(
            swatch => swatch.Equals(color, StringComparison.OrdinalIgnoreCase));

    // ======================= CatClaw Server 同步 =======================

    public string CatClawServerUrl
    {
        get => _catClawServerUrl;
        set => SetProperty(ref _catClawServerUrl, value);
    }

    /// <summary>已保存的 Key 只显示「是否已设置」，不回显明文（PasswordBox 留空 = 保持不变）。</summary>
    public string CatClawApiKeyHint => _catClawSavedApiKey.Length == 0
        ? "未设置 API Key（服务器未启用鉴权时可留空）"
        : $"已保存 API Key（{_catClawSavedApiKey.Length} 位）；留空表示保持不变";

    public bool HasCatClawApiKey => _catClawSavedApiKey.Length > 0;

    public string CatClawPageSizeText
    {
        get => _catClawPageSizeText;
        set => SetProperty(ref _catClawPageSizeText, value);
    }

    public string CatClawMaxSongsText
    {
        get => _catClawMaxSongsText;
        set => SetProperty(ref _catClawMaxSongsText, value);
    }

    public bool IsCatClawBusy
    {
        get => _catClawBusy;
        private set
        {
            if (!SetProperty(ref _catClawBusy, value)) return;
            OnPropertyChanged(nameof(IsCatClawIdle));
        }
    }

    public bool IsCatClawIdle => !_catClawBusy;

    public string CatClawStatusText
    {
        get => _catClawStatus;
        private set => SetProperty(ref _catClawStatus, value);
    }

    /// <summary>最近一次操作的错误（红字）。空串表示没有错误。</summary>
    public string CatClawErrorText
    {
        get => _catClawError;
        private set
        {
            if (!SetProperty(ref _catClawError, value)) return;
            OnPropertyChanged(nameof(HasCatClawError));
        }
    }

    public bool HasCatClawError => _catClawError.Length > 0;

    /// <summary>服务器状态摘要：歌曲/艺人/专辑 · 设备 · 限速。</summary>
    public string CatClawServerStatusText
    {
        get => _catClawServerStatusSummary;
        private set
        {
            if (!SetProperty(ref _catClawServerStatusSummary, value)) return;
            OnPropertyChanged(nameof(HasCatClawServerStatus));
        }
    }

    public bool HasCatClawServerStatus => _catClawServerStatusSummary.Length > 0;

    /// <summary>同步结果：新增/更新/共几首/耗时。</summary>
    public string CatClawSyncSummaryText
    {
        get => _catClawSyncSummary;
        private set
        {
            if (!SetProperty(ref _catClawSyncSummary, value)) return;
            OnPropertyChanged(nameof(HasCatClawSyncSummary));
        }
    }

    public bool HasCatClawSyncSummary => _catClawSyncSummary.Length > 0;

    public string CatClawProgressText
    {
        get => _catClawProgressText;
        private set => SetProperty(ref _catClawProgressText, value);
    }

    public double CatClawProgressValue
    {
        get => _catClawProgressValue;
        private set => SetProperty(ref _catClawProgressValue, value);
    }

    public bool CatClawProgressVisible
    {
        get => _catClawProgressVisible;
        private set => SetProperty(ref _catClawProgressVisible, value);
    }

    /// <summary>API Key 由 code-behind 的 PasswordBox 传进来；空串表示「沿用已保存的 Key」。</summary>
    public void SetCatClawApiKey(string? apiKey) => _catClawPendingApiKey = apiKey ?? "";

    /// <summary>清除已保存的 API Key（PasswordBox 留空只是「不修改」，清除需要显式动作）。</summary>
    public async Task ClearCatClawApiKeyAsync()
    {
        if (IsCatClawBusy) return;
        try
        {
            AppSettings current = await _settingsStore.LoadAsync().ConfigureAwait(true);
            await _settingsStore.SaveAsync(current with { CatClawServerApiKey = "" }).ConfigureAwait(true);
            _catClawSavedApiKey = "";
            _catClawPendingApiKey = "";
            OnPropertyChanged(nameof(CatClawApiKeyHint));
            OnPropertyChanged(nameof(HasCatClawApiKey));
            CatClawErrorText = "";
            CatClawStatusText = "已清除保存的 API Key；PasswordBox 留空即可。";
        }
        catch (Exception ex)
        {
            CatClawErrorText = "清除 API Key 失败：" + ex.Message;
        }
    }

    [RelayCommand]
    private async Task SaveCatClawConfigAsync()
    {
        if (IsCatClawBusy) return;
        if (await PersistCatClawConfigAsync().ConfigureAwait(true))
        {
            CatClawStatusText = "配置已保存；请点「测试连接」验证服务器是否可达。";
        }
    }

    [RelayCommand]
    private async Task TestCatClawConnectionAsync()
    {
        if (IsCatClawBusy) return;
        // 先保存当前输入的配置：服务每次操作都重读设置，不保存就会测到旧地址。
        if (!await PersistCatClawConfigAsync().ConfigureAwait(true)) return;

        IsCatClawBusy = true;
        CatClawErrorText = "";
        CatClawProgressVisible = false;
        CatClawStatusText = "正在连接服务器…";
        try
        {
            bool ok = await _catClawServer.TestConnectionAsync().ConfigureAwait(true);
            RefreshCatClawServerStatus();
            CatClawStatusText = ok ? "连接成功。" : "连接失败，请检查地址、Key 与服务器状态。";
            if (!ok && _catClawServer.LastError is { } error) CatClawErrorText = error;
        }
        catch (OperationCanceledException)
        {
            CatClawStatusText = "测试连接已取消。";
        }
        catch (Exception ex)
        {
            CatClawErrorText = "测试连接失败：" + ex.Message;
        }
        finally
        {
            IsCatClawBusy = false;
        }
    }

    [RelayCommand]
    private async Task SyncCatClawAsync()
    {
        if (IsCatClawBusy) return;
        if (!await PersistCatClawConfigAsync().ConfigureAwait(true)) return;

        IsCatClawBusy = true;
        CatClawErrorText = "";
        CatClawSyncSummaryText = "";
        CatClawProgressValue = 0;
        CatClawProgressText = "正在读取服务器曲目…";
        CatClawProgressVisible = true;
        CatClawStatusText = "正在同步…";
        try
        {
            var progress = new Progress<RemoteImportProgress>(p =>
            {
                CatClawProgressText = p.Total > 0 ? $"已处理 {p.Done}/{p.Total}" : $"已处理 {p.Done}";
                CatClawProgressValue = p.Total > 0 ? Math.Clamp((double)p.Done / p.Total, 0, 1) : 0;
                if (!string.IsNullOrWhiteSpace(p.Detail)) CatClawProgressText += " · " + p.Detail;
            });

            RemoteImportResult result = await _catClawServer.SyncAsync(progress).ConfigureAwait(true);
            RefreshCatClawServerStatus();

            if (_catClawServer.LastError is { } error)
            {
                // 失败时不动旧的 LastStatus（服务端行为），但错误必须显式显示。
                CatClawErrorText = error;
                CatClawStatusText = "同步未完成。";
                return;
            }

            CatClawSyncSummaryText =
                $"新增 {result.Inserted:N0} / 更新 {result.Updated:N0} / 共 {result.Tracks:N0} 首 · 耗时 {FormatCatClawElapsed(result.ElapsedMs)}";
            CatClawStatusText = result.Tracks == 0
                ? "同步完成：服务器暂无曲目。"
                : "同步完成，曲库已刷新。";
            await RecordManualSyncTimeAsync().ConfigureAwait(true);
                _libraryRefresh.NotifyLibraryChanged("CatClaw Server 同步完成");
        }
        catch (OperationCanceledException)
        {
            CatClawStatusText = "同步已取消。";
        }
        catch (Exception ex)
        {
            CatClawErrorText = "同步失败：" + ex.Message;
        }
        finally
        {
            IsCatClawBusy = false;
            CatClawProgressVisible = false;
        }
    }

    private async Task<bool> PersistCatClawConfigAsync()
    {
        if (!TryBuildCatClawConfig(out string url, out string apiKey, out int pageSize, out int maxSongs))
            return false;

        try
        {
            // 只改这 4 个字段，其余设置原样保留。
            AppSettings current = await _settingsStore.LoadAsync().ConfigureAwait(true);
            AppSettings next = current with
            {
                CatClawServerUrl = url,
                CatClawServerApiKey = apiKey,
                CatClawServerPageSize = pageSize,
                CatClawServerMaxSongs = maxSongs,
            };
            await _settingsStore.SaveAsync(next).ConfigureAwait(true);

            _catClawServerUrl = url;
            _catClawSavedApiKey = apiKey;
            _catClawPendingApiKey = "";
            OnPropertyChanged(nameof(CatClawServerUrl));
            OnPropertyChanged(nameof(CatClawApiKeyHint));
            OnPropertyChanged(nameof(HasCatClawApiKey));
            CatClawErrorText = "";
            RefreshCatClawServerStatus();
            CatClawStatusText = _catClawServer.IsConfigured
                ? "配置已生效（服务器地址有效）。"
                : "配置已保存，但服务器地址尚未通过校验。";
            return true;
        }
        catch (Exception ex)
        {
            CatClawErrorText = "保存配置失败：" + ex.Message;
            return false;
        }
    }

    /// <summary>校验四个输入；非法时写红字并返回 false。</summary>
    private bool TryBuildCatClawConfig(out string url, out string apiKey, out int pageSize, out int maxSongs)
    {
        url = _catClawServerUrl.Trim();
        pageSize = 0;
        maxSongs = 0;
        apiKey = _catClawPendingApiKey.Length > 0 ? _catClawPendingApiKey.Trim() : _catClawSavedApiKey;

        if (url.Length == 0)
        {
            CatClawErrorText = "请填写服务器地址（例如 http://192.168.1.10:8080）。";
            return false;
        }

        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? parsed)
            || (parsed.Scheme != Uri.UriSchemeHttp && parsed.Scheme != Uri.UriSchemeHttps))
        {
            CatClawErrorText = "服务器地址必须是 http:// 或 https:// 开头的绝对地址。";
            return false;
        }

        if (!int.TryParse(CatClawPageSizeText.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out pageSize)
            || pageSize < 1 || pageSize > 1000)
        {
            CatClawErrorText = "每页条数必须是 1..1000 的整数。";
            return false;
        }

        if (!int.TryParse(CatClawMaxSongsText.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out maxSongs)
            || maxSongs < 1 || maxSongs > 1_000_000)
        {
            CatClawErrorText = "最大曲目数必须是 1..1,000,000 的整数。";
            return false;
        }

        return true;
    }

    private async Task LoadCatClawServerAsync()
    {
        try
        {
            AppSettings settings = await _settingsStore.LoadAsync().ConfigureAwait(true);
            _catClawServerUrl = settings.CatClawServerUrl;
            _catClawSavedApiKey = settings.CatClawServerApiKey;
            _catClawPendingApiKey = "";
            _catClawPageSizeText = settings.CatClawServerPageSize.ToString(CultureInfo.InvariantCulture);
            _catClawMaxSongsText = settings.CatClawServerMaxSongs.ToString(CultureInfo.InvariantCulture);

            OnPropertyChanged(nameof(CatClawServerUrl));
            OnPropertyChanged(nameof(CatClawPageSizeText));
            OnPropertyChanged(nameof(CatClawMaxSongsText));
            OnPropertyChanged(nameof(CatClawApiKeyHint));
            OnPropertyChanged(nameof(HasCatClawApiKey));
            RefreshCatClawServerStatus();
            CatClawStatusText = _catClawServer.IsConfigured
                ? "已配置；可「测试连接」验证或「立即同步」导入曲目。"
                : "填写服务器地址并保存配置后，可测试连接或立即同步。";
        }
        catch (Exception ex)
        {
            CatClawErrorText = "读取服务端配置失败：" + ex.Message;
        }
    }

    /// <summary>把服务里的 LastStatus / LastError / IsConfigured 同步到界面（不主动发请求）。</summary>
    private void RefreshCatClawServerStatus()
    {
        CatClawServerStatus? status = _catClawServer.LastStatus;
        CatClawServerStatusText = status is null
            ? ""
            : $"歌曲 {status.Songs:N0} / 艺人 {status.Artists:N0} / 专辑 {status.Albums:N0}"
              + (string.IsNullOrWhiteSpace(status.Device) ? "" : $" · 设备 {status.Device}")
              + (status.RateLimit > 0 ? $" · 限速 {status.RateLimit}" : "");

        if (_catClawServer.LastError is { } error) CatClawErrorText = error;
    }

    private static string FormatCatClawElapsed(long elapsedMs) => elapsedMs switch
    {
        < 1000 => $"{Math.Max(0, elapsedMs)} ms",
        < 60_000 => $"{elapsedMs / 1000.0:0.0} s",
        _ => $"{elapsedMs / 60_000.0:0.0} min",
    };

    // ======================= 开源许可 =======================

    /// <summary>随应用分发的第三方组件（Core 里的常量清单，不含测试包，也不含许可证正文）。</summary>
    public IReadOnlyList<ThirdPartyNotice> LicenseNotices => ThirdPartyNotices.Runtime;

    private string _licenseStatusText =
        $"共 {ThirdPartyNotices.Runtime.Count} 个运行时第三方组件；完整许可证正文见各上游项目页。";

    public string LicenseStatusText
    {
        get => _licenseStatusText;
        private set => SetProperty(ref _licenseStatusText, value);
    }

    /// <summary>「复制全部」用：Core 提供的纯文本清单（每组件两行）。</summary>
    public string BuildLicensesText() => ThirdPartyNotices.FormatText();

    /// <summary>复制/打开上游结果由 code-behind 回写（剪贴板与 Launcher 都在 View 侧）。</summary>
    public void SetLicenseStatus(string message) => LicenseStatusText = message;

    private static SettingsSectionKind Parse(string? key) => key switch
    {
        "appearance" => SettingsSectionKind.Appearance,
        "desktop-lyric" => SettingsSectionKind.DesktopLyric,
        "local-music" => SettingsSectionKind.LocalMusic,
        "network-sync" => SettingsSectionKind.NetworkSync,
        "lyric-rules" => SettingsSectionKind.LyricRules,
        "ai" => SettingsSectionKind.Ai,
        "plugins" => SettingsSectionKind.Plugins,
        "diagnostic" => SettingsSectionKind.Diagnostic,
        "about" => SettingsSectionKind.About,
        _ => SettingsSectionKind.General,
    };
}
