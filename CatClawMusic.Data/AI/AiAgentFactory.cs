using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.AI;
using CatClawMusic.Core.Models;
using CatClawMusic.Core.Settings;
using CatClawMusic.Core.Stats;

namespace CatClawMusic.Data.AI;

/// <summary>
/// AI Agent 的装配工厂：把「已注册的服务 + 实时设置」拼成 Core 的 <see cref="AgentService"/>。
///
/// 为什么要有这一层：<see cref="AgentService"/> 的依赖全是委托（chat / 提示词 / 记忆 / 曲库快照 /
/// 搜索 / 音量），这样 Core 不依赖 Data 与任何存储实现；但把这些委托散在 WinUI 组合根里写一遍，
/// 下次改参数顺序就会漏接线。工厂把「读哪个设置字段、快照怎么拼、备用模型怎么取」固化在一处，
/// UI 侧只需要一行：
/// <code>
/// services.AddSingleton(sp => AiAgentFactory.Create(
///     sp.GetRequiredService&lt;IAiChatClient&gt;(),
///     sp.GetRequiredService&lt;ILibraryRepository&gt;(),
///     sp.GetRequiredService&lt;IHistoryRepository&gt;(),
///     sp.GetRequiredService&lt;IStatsRepository&gt;(),
///     sp.GetRequiredService&lt;IPlaybackService&gt;(),
///     sp.GetRequiredService&lt;IPlaylistRepository&gt;(),
///     sp.GetRequiredService&lt;IFavoriteRepository&gt;(),
///     settingsProvider: () => currentSettings,          // 当前 AppSettings 快照
///     memoryStore: () => memoryStore,                   // 可选：长期记忆
///     log: message => diagnostics.Log(DiagnosticLevel.Info, "AI", message)));
/// </code>
///
/// 设置一律**每次调用时**读取（而不是构造时拍快照）：设置页改完模型/密钥/轮数/记忆开关，
/// 下一句话就生效，不用重建 Agent。
/// </summary>
public static class AiAgentFactory
{
    /// <summary>
    /// 解析当前 LLM 配置：优先多模型列表里的「当前配置」，为空时回落到旧三字段
    /// （<see cref="AppSettings.AiEndpoint"/>/<see cref="AppSettings.AiApiKey"/>/<see cref="AppSettings.AiModel"/>），
    /// 保证升级前写的 settings.json 仍可用。
    /// </summary>
    public static LlmConfig ResolveCurrentConfig(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        if (settings.AiConfigs.Count == 0)
        {
            return new LlmConfig
            {
                Name = "默认配置",
                Provider = "custom",
                ApiUrl = string.IsNullOrWhiteSpace(settings.AiEndpoint)
                    ? "https://api.openai.com/v1"
                    : settings.AiEndpoint.Trim(),
                ApiKey = settings.AiApiKey ?? "",
                Model = string.IsNullOrWhiteSpace(settings.AiModel) ? "gpt-4o-mini" : settings.AiModel.Trim(),
                Enabled = !string.IsNullOrWhiteSpace(settings.AiApiKey),
            };
        }

        LlmConfig? named = settings.AiConfigs.FirstOrDefault(config =>
            string.Equals(config.Name, settings.AiCurrentConfigName, StringComparison.Ordinal));
        if (named is not null) return named;

        LlmConfig? enabled = settings.AiConfigs.FirstOrDefault(config => config.Enabled);
        return enabled ?? settings.AiConfigs[0];
    }

    /// <summary>只构建工具表（不需要 LLM 的场景/测试直接用）。</summary>
    public static IReadOnlyList<IAgentTool> CreateTools(
        ILibraryRepository library,
        IHistoryRepository history,
        IStatsRepository stats,
        IPlaybackService playback,
        IPlaylistRepository playlists,
        IFavoriteRepository favorites) =>
        MusicAgentTools.Create(library, history, stats, playback, playlists, favorites);

    /// <summary>
    /// 构造 <see cref="AgentService"/>。除服务与 <paramref name="settingsProvider"/> 外全部可选：
    /// 不传记忆/人格词库时对应前缀段直接省略（AgentService 侧对空委托有默认实现）。
    /// </summary>
    /// <param name="settingsProvider">返回**当前** AppSettings 的委托（请返回缓存快照，别在这里落盘 IO）。</param>
    /// <param name="memoryStore">长期记忆存储取用口；未配置时传 null。</param>
    /// <param name="tools">自定义工具表；默认注册全套音乐工具（见 <see cref="MusicAgentTools"/>）。</param>
    /// <param name="systemPrompt">覆盖默认 Yuki 人设提示词。</param>
    /// <param name="personalityProvider">人格词库（Yuki 口癖）文本提供者，可为空。</param>
    /// <param name="log">工具/LLM 运行日志出口，可为空。</param>
    public static AgentService Create(
        IAiChatClient chatClient,
        ILibraryRepository library,
        IHistoryRepository history,
        IStatsRepository stats,
        IPlaybackService playback,
        IPlaylistRepository playlists,
        IFavoriteRepository favorites,
        Func<AppSettings> settingsProvider,
        Func<IAiMemoryStore?>? memoryStore = null,
        IReadOnlyList<IAgentTool>? tools = null,
        string? systemPrompt = null,
        Func<CancellationToken, Task<string>>? personalityProvider = null,
        Action<string>? log = null)
    {
        ArgumentNullException.ThrowIfNull(chatClient);
        ArgumentNullException.ThrowIfNull(settingsProvider);

        IReadOnlyList<IAgentTool> toolset = tools
            ?? MusicAgentTools.Create(library, history, stats, playback, playlists, favorites);

        // 一次 LLM 调用的委托：配置与备用模型链都从"当前设置"现取，改设置立即生效。
        AgentService.ChatDelegate chat = (messages, toolDefinitions, onDelta, ct) =>
        {
            AppSettings settings = settingsProvider();
            LlmConfig current = ResolveCurrentConfig(settings);
            IReadOnlyList<LlmConfig> fallbacks = settings.AiConfigs
                .Where(config => config.FallbackEnabled && config.Enabled &&
                                 !string.Equals(config.Name, current.Name, StringComparison.Ordinal))
                .ToList();
            return chatClient.ChatAsync(current, messages, toolDefinitions, onDelta, fallbacks, ct);
        };

        return new AgentService(
            chat,
            toolset,
            systemPrompt is null ? () => AgentPrompts.YukiSystemPrompt : () => systemPrompt,
            maxToolRounds: () => settingsProvider().AiMaxToolRounds,
            personalityKnowledge: personalityProvider,
            memoryProvider: CreateMemoryProvider(settingsProvider, memoryStore),
            librarySnapshotProvider: CreateLibrarySnapshotProvider(library, history, stats),
            searchSongs: (keyword, ct) => library.SearchAsync(keyword, ct),
            volumePercent: () => (int)Math.Round(playback.Snapshot.Volume * 100),
            log: log);
    }

    /// <summary>记忆段：开关关掉/未接线/没有条目时返回空串，避免白占 token。</summary>
    private static Func<string> CreateMemoryProvider(
        Func<AppSettings> settingsProvider,
        Func<IAiMemoryStore?>? memoryStore)
    {
        return () =>
        {
            if (memoryStore is null) return "";
            IAiMemoryStore? store = memoryStore();
            if (store is null || store.Items.Count == 0) return "";
            AppSettings settings = settingsProvider();
            if (!settings.AiMemoryEnabled) return "";
            // 空表时 PromptText 是「（暂无记忆）」这类占位文案，这里已经在上面挡掉了。
            return store.PromptText;
        };
    }

    /// <summary>
    /// 曲库快照：概览/艺人/专辑/常听/新增，由 Core 的 <see cref="LibrarySnapshotRules"/> 拼文本。
    /// 任何一步失败都返回空串 —— 快照只是给模型的上下文，读库失败不该让整轮对话失败。
    /// </summary>
    private static Func<CancellationToken, Task<string>> CreateLibrarySnapshotProvider(
        ILibraryRepository library,
        IHistoryRepository history,
        IStatsRepository stats)
    {
        return async ct =>
        {
            try
            {
                int songCount = await library.GetSongCountAsync(ct).ConfigureAwait(false);
                IReadOnlyList<Artist> artists = await library.GetArtistsAsync(ct).ConfigureAwait(false);
                IReadOnlyList<Album> albums = await library.GetAlbumsAsync(ct).ConfigureAwait(false);

                // 全量榜单由 PlayHistory 聚合，与统计页同一口径。
                ListeningStatsDataset data = await stats
                    .LoadAsync(StatsRange.All, DateOnly.FromDateTime(DateTime.Now), ct)
                    .ConfigureAwait(false);
                IReadOnlyList<Song> recent = await history
                    .GetRecentAsync(LibrarySnapshotRules.RecentCandidates, ct)
                    .ConfigureAwait(false);

                return LibrarySnapshotRules.Build(
                    songCount,
                    artists.Count,
                    albums.Count,
                    artists.Select(artist => new SnapshotArtist(artist.Name, artist.SongCount)).ToList(),
                    albums.Select(album => new SnapshotAlbum(album.Title, album.SongCount)).ToList(),
                    data.TopSongs
                        .Select(item => new SnapshotSong(item.Song.Id, item.Song.Title, item.Song.Artist))
                        .ToList(),
                    recent.Select(song => new SnapshotSong(song.Id, song.Title, song.Artist)).ToList());
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                return "";
            }
        };
    }
}
