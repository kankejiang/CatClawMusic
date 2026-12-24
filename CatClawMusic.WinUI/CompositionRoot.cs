using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.AI;
using CatClawMusic.Core.Diagnostics;
using CatClawMusic.Core.Plugins;
using CatClawMusic.Data;
using CatClawMusic.Data.AI;
using CatClawMusic.Data.Audio;
using CatClawMusic.Data.Backup;
using CatClawMusic.Data.Batch;
using CatClawMusic.Data.SongTools;
using CatClawMusic.Data.Db;
using CatClawMusic.Data.Library;
using CatClawMusic.Data.Lyrics;
using CatClawMusic.Data.Diagnostics;
using CatClawMusic.Data.Download;
using CatClawMusic.Data.Netease;
using CatClawMusic.Data.Playback;
using CatClawMusic.Data.Plugins;
using CatClawMusic.Data.Remote;
using CatClawMusic.Data.Repositories;
using CatClawMusic.Data.Settings;
using CatClawMusic.Data.Update;
using CatClawMusic.WinUI.Services;
using CatClawMusic.WinUI.ViewModels;
using Microsoft.Extensions.DependencyInjection;

namespace CatClawMusic.WinUI;

/// <summary>
/// 唯一的组合根。View 只解析自己的 ViewModel；Data/播放器实现全部在这里装配。
/// </summary>
public static class CompositionRoot
{
    public static IServiceProvider Build()
    {
        var services = new ServiceCollection();

        services.AddSingleton<IAppPaths>(new AppPaths());
        services.AddSingleton<IUiDispatcher, UiDispatcher>();
        services.AddSingleton<CatClawDatabase>();
        services.AddSingleton<ILibraryRepository, LibraryRepository>();
        services.AddSingleton<IFavoriteRepository, FavoriteRepository>();
        services.AddSingleton<IHistoryRepository, HistoryRepository>();
        services.AddSingleton<IStatsRepository, StatsRepository>();
        services.AddSingleton<IPlaybackHistoryRecorder, ListeningSessionRecorder>();
        services.AddSingleton<IPlaylistRepository, PlaylistRepository>();
        services.AddSingleton<IMusicScanService, FileLibraryScanner>();
        services.AddSingleton<ILyricsService, LyricsService>();
        services.AddSingleton<ISettingsStore, JsonSettingsStore>();
        // 主窗口「上次关闭时的尺寸」：window-state.json，启动时同步读、关闭时同步写。
        services.AddSingleton<IWindowStateStore, WindowStateStore>();
        // Yuki 人格词库（wordlib.db 随构建输出；缺失时 IYukiWordSource 返回空列表，助手降级无语气样本）。
        services.AddSingleton<IYukiWordSource>(_ => new SqliteWordSource());
        // 播放队列快照持久化（启动恢复/退出落盘由 WinUI 启动服务接线）。
        services.AddSingleton<IPlayQueuePersistenceService>(sp =>
            new PlayQueuePersistenceService(sp.GetRequiredService<ISettingsStore>()));
        // 歌词规则设置（清洗/映射/拆分）与「预览=写回」共用的文本规则应用器。
        services.AddSingleton<ILyricsSettingsStore>(sp =>
            new LyricsSettingsStore(sp.GetRequiredService<ISettingsStore>()));
        services.AddSingleton<ILyricsTextRuleApplier, LyricsTextRuleApplier>();
        // 桌面歌词设置（字号/颜色/透明度/位置/锁定/单双行）与 CatClaw Server 同步门面。
        services.AddSingleton<IDesktopLyricSettingsStore, DesktopLyricSettingsStore>();
        services.AddSingleton<ICatClawServerSyncService>(sp => new CatClawServerSyncService(
            sp.GetRequiredService<ISettingsStore>(),
            sp.GetRequiredService<CatClawDatabase>()));
        services.AddSingleton<IPlaybackService, WasapiPlaybackService>();
        services.AddSingleton<IBackupService, BackupService>();
        services.AddSingleton<IConnectionRepository, ConnectionRepository>();
        services.AddSingleton<IRemoteSourceService, RemoteSourceService>();
        services.AddSingleton<IRemoteTrackCache, RemoteTrackCache>();
        services.AddSingleton<IRemoteArtworkCache, RemoteArtworkCache>();
        services.AddSingleton<IRemoteLyricsCache, RemoteLyricsCache>();
        services.AddSingleton<IRemoteCacheService, RemoteCacheService>();
        services.AddSingleton<INeteaseService>(sp => new NeteaseService(sp.GetRequiredService<IAppPaths>()));
        services.AddSingleton<INeteasePlaylistImporter>(sp => new NeteasePlaylistImporter(
            sp.GetRequiredService<CatClawDatabase>(),
            sp.GetRequiredService<IPlaylistRepository>(),
            sp.GetRequiredService<INeteaseService>()));
        services.AddSingleton<OpenAiCompatibleClient>();
        services.AddSingleton<IAiChatService>(sp => sp.GetRequiredService<OpenAiCompatibleClient>());
        services.AddSingleton<IAiChatClient>(sp => sp.GetRequiredService<OpenAiCompatibleClient>());
        services.AddSingleton<IConversationStore, SqliteConversationStore>();
        services.AddSingleton<IAiMemoryStore, JsonAiMemoryStore>();
        services.AddSingleton<IWebSearchService>(_ => new WebSearchClient());
        services.AddSingleton<IWebPageFetcher>(_ => new WebPageFetcher());
        services.AddSingleton<IReadOnlyList<IAgentTool>>(sp =>
        {
            List<IAgentTool> tools = MusicAgentTools.Create(
                sp.GetRequiredService<ILibraryRepository>(),
                sp.GetRequiredService<IHistoryRepository>(),
                sp.GetRequiredService<IStatsRepository>(),
                sp.GetRequiredService<IPlaybackService>(),
                sp.GetRequiredService<IPlaylistRepository>(),
                sp.GetRequiredService<IFavoriteRepository>()).ToList();
            // 联网搜索/抓正文：默认关闭由设置页开关控制（AssistantViewModel 按 AiWebSearchEnabled 过滤）。
            tools.Add(new WebSearchTool(sp.GetRequiredService<IWebSearchService>()));
            tools.Add(new FetchWebPageTool(sp.GetRequiredService<IWebPageFetcher>()));
            return tools;
        });
        services.AddSingleton<IPluginRegistry, PluginRegistry>();
        // 传输工厂：JS 插件走 node 运行时（JsPluginTransport），其余回退进程/套接字传输。
        services.AddSingleton<IPluginTransportFactory>(sp =>
            new NodePluginTransportFactory(sp.GetRequiredService<IAppPaths>()));
        services.AddSingleton<IPluginRuntime>(sp => new PluginRuntime(
            sp.GetRequiredService<IPluginRegistry>(),
            sp.GetRequiredService<IPluginTransportFactory>().Create));
        services.AddSingleton<IPluginInstaller, PluginInstaller>();
        services.AddSingleton<IPluginCatalogClient>(_ => new PluginCatalogClient());
        services.AddSingleton<IDiagnosticService, DiagnosticService>();
        services.AddSingleton<ITagSyncService>(sp => new TagSyncService(
            sp.GetRequiredService<CatClawDatabase>(),
            sp.GetRequiredService<IDiagnosticService>()));
        services.AddSingleton<ICatClawServerImporter, CatClawServerImporter>();
        // 诊断包导出（trace/崩溃/轮转日志 + 系统信息 zip），设置页「关于」用。
        services.AddSingleton<IDiagnosticPackageService>(sp =>
            new DiagnosticPackageService(sp.GetRequiredService<IAppPaths>()));
        services.AddSingleton<DownloadService>();
        services.AddSingleton<IDownloadService>(sp => sp.GetRequiredService<DownloadService>());
        services.AddSingleton<IDownloadManager>(sp => sp.GetRequiredService<DownloadService>());
services.AddSingleton<IDownloadCatalog, DownloadCatalog>();
        services.AddSingleton<IBatchFileService, BatchFileService>();
        services.AddSingleton<ITagEditor, TagEditorService>();
        services.AddSingleton<ILyricsSearchService>(sp => new LyricsSearchAggregator(
            new LrclibClient(diagnostics: sp.GetRequiredService<IDiagnosticService>()),
            sp.GetRequiredService<IPluginRuntime>()));
        services.AddSingleton<ISongFileTools, SongFileToolsService>();

        services.AddSingleton<INavigationService, NavigationService>();
        services.AddSingleton<IFolderPickerService, FolderPickerService>();
        services.AddSingleton<IFilePickerService, FilePickerService>();
        services.AddSingleton<IDesktopLyricsService, DesktopLyricsService>();
        services.AddSingleton<IUpdateService>(_ => new UpdateService());
        services.AddSingleton<ISystemMediaControlsService, SystemMediaControlsService>();
        // 播放队列恢复：启动恢复（暂停态）+ 队列/模式变化落盘 + 退出 Flush（宿主生命周期接线）。
        services.AddSingleton<IPlaybackQueueRestoreService, PlaybackQueueRestoreService>();
        // 写回刷新总线：歌曲工具/批量写盘成功后广播，已打开的播放页/歌词页据此重读元数据。
        services.AddSingleton<IMusicLibraryRefreshService, MusicLibraryRefreshService>();
        // 歌词视频导出（Win2D 渲染 + Media Foundation SinkWriter 编码 MP4）。
        services.AddSingleton<ILyricVideoExportService, LyricVideoExportService>();

        services.AddSingleton<ShellViewModel>();
        services.AddSingleton<LibraryViewModel>();
        services.AddSingleton<LibraryHubViewModel>();
        services.AddSingleton<SongToolsViewModel>();
services.AddSingleton<DiscoverViewModel>();
services.AddSingleton<DownloadsViewModel>();
        services.AddSingleton<LibraryDetailViewModel>();
services.AddSingleton<SongDetailViewModel>();
services.AddSingleton<TtsService>();
        services.AddSingleton<ITtsService>(sp => sp.GetRequiredService<TtsService>());
        services.AddSingleton<NetworkSyncScheduler>();
        services.AddSingleton<IChatAttachmentReader, ChatAttachmentService>();
services.AddSingleton<BatchViewModel>();
        services.AddSingleton<PlaylistViewModel>();
        services.AddSingleton<PlaylistDetailViewModel>();
        services.AddSingleton<NowPlayingViewModel>();
        services.AddSingleton<FullLyricsViewModel>();
        services.AddSingleton<QueueViewModel>();
        services.AddSingleton<IQueueViewModel>(sp => sp.GetRequiredService<QueueViewModel>());
        services.AddSingleton<SettingsViewModel>();
services.AddSingleton<SettingsSectionViewModel>();
        services.AddSingleton<BackupViewModel>();
        services.AddSingleton<StatsViewModel>();
        services.AddSingleton<RemoteViewModel>();
        services.AddSingleton<NeteaseViewModel>();
        services.AddSingleton<DesktopLyricsWindowViewModel>();
        services.AddSingleton<AssistantViewModel>();

        return services.BuildServiceProvider();
    }
}
