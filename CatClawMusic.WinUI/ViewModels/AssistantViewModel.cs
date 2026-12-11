using System.Collections.ObjectModel;
using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.AI;
using CatClawMusic.Core.Models;
using CatClawMusic.Core.Settings;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CatClawMusic.WinUI.ViewModels;

/// <summary>消息里的歌曲卡片（Android ChatScreen 的 SongCards）。</summary>
public sealed record ChatSongRow(int Id, string Title, string Artist);

/// <summary>待发送的文本附件（只保留文件名与内容，发送后清空）。</summary>
public sealed record ChatAttachmentRow(string Name, string Text);

/// <summary>
/// 一条聊天气泡的 UI 投影。<see cref="Steps"/> 是工具调用折叠区，
/// <see cref="Reasoning"/> 是推理增量，<see cref="Thinking"/> 是等待首 token 的占位。
/// </summary>
public sealed record AiChatRow(
    string Role,
    string Text,
    bool IsUser,
    IReadOnlyList<string> Steps,
    string Reasoning,
    bool Thinking,
    IReadOnlyList<ChatSongRow> Songs)
{
    public string RoleLabel => IsUser ? "我" : "CatClaw";

    public bool HasSteps => Steps.Count > 0;
    public bool HasReasoning => Reasoning.Length > 0;
    public bool HasSongs => Songs.Count > 0;

    /// <summary>Android AgentBrowserPreview：消息里出现的第一个 http(s) 链接，点按交给系统浏览器。</summary>
    public string LinkUrl
    {
        get
        {
            if (IsUser || string.IsNullOrWhiteSpace(Text)) return "";
            var match = System.Text.RegularExpressions.Regex.Match(Text, @"https?://[^\s<>""）)]*");
            return match.Success ? match.Value : "";
        }
    }
}

/// <summary>
/// AI 助手页 VM：Android ChatScreen/ChatViewModel 的桌面移植。
/// 对话状态机在 Core 的 <see cref="ChatSession"/>（分页/流式/工具步骤/中断），
/// Agent 循环在 <see cref="AgentService"/>；本 VM 只做设置解析、DI 装配与 UI 投影。
/// </summary>
public sealed partial class AssistantViewModel : ObservableObject
{
    private readonly IAiChatClient _aiClient;
    private readonly IReadOnlyList<IAgentTool> _tools;
    private readonly IConversationStore _conversationStore;
    private readonly IAiMemoryStore _memoryStore;
    private readonly ISettingsStore _settingsStore;
    private readonly ILibraryRepository _library;
    private readonly IHistoryRepository _history;
    private readonly IPlaybackService _playback;
    private readonly INavigationService _navigation;
    private readonly IUiDispatcher _ui;
    private readonly ITtsService _tts;
    private readonly IChatAttachmentReader _attachmentReader;
    private readonly IYukiWordSource _wordSource;

    private AppSettings _settings = new();
    private AgentService? _agent;
    private ChatSession? _session;
    private string _input = "";
    private bool _busy;
    private string _status = "配置接口后即可对话；密钥只保存在本机设置。";
    private CancellationTokenSource? _cts;

    public AssistantViewModel(
        IAiChatClient aiClient,
        IReadOnlyList<IAgentTool> tools,
        IConversationStore conversationStore,
        IAiMemoryStore memoryStore,
        ISettingsStore settingsStore,
        ILibraryRepository library,
        IHistoryRepository history,
        IPlaybackService playback,
        IYukiWordSource wordSource,
        INavigationService navigation,
        IUiDispatcher ui,
        ITtsService tts,
        IChatAttachmentReader attachmentReader)
    {
        _aiClient = aiClient;
        _tools = tools;
        _conversationStore = conversationStore;
        _memoryStore = memoryStore;
        _settingsStore = settingsStore;
        _library = library;
        _history = history;
        _playback = playback;
        _wordSource = wordSource;
        _navigation = navigation;
        _ui = ui;
        _tts = tts;
        _attachmentReader = attachmentReader;
        PendingAttachments.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasPendingAttachments));
    }

    public string Input
    {
        get => _input;
        set => SetProperty(ref _input, value);
    }

    public bool Busy
    {
        get => _busy;
        private set => SetProperty(ref _busy, value);
    }

    public string Status
    {
        get => _status;
        private set => SetProperty(ref _status, value);
    }

    public bool HasMoreHistory => _session?.HasMoreHistory == true;

    /// <summary>新→旧（index 0 = 最新），与 ChatSession 顺序一致。</summary>
    public ObservableCollection<AiChatRow> Messages { get; } = new();

    /// <summary>输入框下方待发送的附件；发送时拼进这一条消息。</summary>
    public ObservableCollection<ChatAttachmentRow> PendingAttachments { get; } = new();

    public bool HasPendingAttachments => PendingAttachments.Count > 0;

    public async Task LoadAsync()
    {
        if (_session is not null)
        {
            Status = _status;
            return;
        }
        _settings = await _settingsStore.LoadAsync().ConfigureAwait(true);
        try
        {
            await _memoryStore.LoadAsync().ConfigureAwait(true);
        }
        catch
        {
            // 记忆损坏不影响聊天（Data 侧会回退空记忆）。
        }

        _agent = BuildAgent();
        _session = BuildSession();
        await _session.OpenAsync().ConfigureAwait(true);
        SyncMessages();
        Status = IsConfigured()
            ? "配置已载入，可以开始对话。"
            : "没有可用 AI 配置：本地模型可留空 Key；云端接口需要填写。";
    }

    [RelayCommand]
    private async Task AttachAsync()
    {
        if (Busy) return;
        if (PendingAttachments.Count >= ChatAttachmentRules.MaxCount)
        {
            Status = $"最多带 {ChatAttachmentRules.MaxCount} 个附件。";
            return;
        }

        Status = "正在选择附件…";
        try
        {
            ChatAttachment? attachment = await _attachmentReader.PickTextAttachmentAsync().ConfigureAwait(true);
            if (attachment is null)
            {
                Status = "没有选中可用附件（只支持文本类文件，单个 ≤2 MB）。";
                return;
            }
            PendingAttachments.Add(new ChatAttachmentRow(attachment.Name, attachment.Text));
            Status = $"已添加附件：{attachment.Name}";
        }
        catch (Exception ex)
        {
            Status = "添加附件失败：" + ex.Message;
        }
    }

    public void RemoveAttachment(ChatAttachmentRow? row)
    {
        if (row is not null) PendingAttachments.Remove(row);
    }

    [RelayCommand]
    private async Task SendAsync()
    {
        string text = Input.Trim();
        if (Busy || _session is null) return;
        if (text.Length == 0 && PendingAttachments.Count == 0) return;

        List<ChatAttachment> attachments = PendingAttachments
            .Select(row => new ChatAttachment(row.Name, row.Text))
            .ToList();
        string payload = ChatAttachmentRules.BuildPrompt(text, attachments);
        string memoryText = text.Length > 0 ? text : ChatAttachmentRules.AttachmentOnlyDefault;

        _cts?.Dispose();
        var cts = _cts = new CancellationTokenSource();
        Busy = true;
        Status = "Yuki 正在回复…";
        Input = "";
        PendingAttachments.Clear();
        try
        {
            await _session.SendAsync(payload, cts.Token).ConfigureAwait(true);
            Status = "回复完成。";
            await RecordMemoryAsync(memoryText, cts.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            Status = "已停止。";
        }
        catch (Exception ex)
        {
            Status = "请求失败：" + ex.Message;
        }
        finally
        {
            if (ReferenceEquals(_cts, cts))
            {
                Busy = false;
                _cts = null;
            }
            cts.Dispose();
            SyncMessages();
        }
    }

    [RelayCommand]
    private async Task RegenerateAsync()
    {
        if (Busy || _session is null) return;
        _cts?.Dispose();
        var cts = _cts = new CancellationTokenSource();
        Busy = true;
        try
        {
            Status = "正在重新生成…";
            await _session.RetryLastAsync(cts.Token).ConfigureAwait(true);
            Status = "已重新生成。";
        }
        catch (OperationCanceledException)
        {
            Status = "已停止。";
        }
        catch (Exception ex)
        {
            Status = "重新生成失败：" + ex.Message;
        }
        finally
        {
            Busy = false;
            SyncMessages();
        }
    }

    [RelayCommand]
    private void Stop()
    {
        _cts?.Cancel();
        Busy = false;
        Status = "已停止。";
    }

    /// <summary>翻到列表末端时加载更旧的一页（Android ChatPaging）。</summary>
    [RelayCommand]
    private async Task LoadMoreAsync()
    {
        if (_session is null || !HasMoreHistory) return;
        await _session.LoadMoreAsync().ConfigureAwait(true);
        SyncMessages();
    }

    [RelayCommand]
    private async Task ClearAsync()
    {
        if (_session is null) return;
        try
        {
            await _conversationStore.ClearAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            Status = "清空历史失败：" + ex.Message;
            return;
        }
        _agent?.ClearConversation();
        _session = BuildSession();
        await _session.OpenAsync().ConfigureAwait(true);
        SyncMessages();
        Status = "历史已清空。";
    }

    /// <summary>点击气泡里的歌曲卡片直接播放（Android ChatScreen 的 SongCards 点击）。</summary>
    /// <summary>朗读一条助手回复（TTS）；正在朗读时再点一次则停止。</summary>
    public async Task SpeakAsync(string? markdown)
    {
        try
        {
            if (_tts.IsSpeaking)
            {
                _tts.Stop();
                return;
            }

            TtsSettings settings = (await _settingsStore.LoadAsync().ConfigureAwait(true)).Tts.Normalize();
            string text = TtsRules.ToSpeakableText(markdown);
            if (text.Length == 0) return;
            await _tts.SpeakAsync(text, settings).ConfigureAwait(true);
        }
        catch
        {
            // 朗读失败不影响聊天。
        }
    }

    public async Task PlaySongAsync(int songId)
    {
        Song? song = await _library.GetSongAsync(songId).ConfigureAwait(true);
        if (song is null)
        {
            Status = "这首歌已经不在曲库里了。";
            return;
        }
        await _playback.PlayAsync(new[] { song }, 0).ConfigureAwait(true);
        Status = $"正在播放《{song.Title}》。";
    }

    [RelayCommand]
    private void GoBack() => _navigation.GoBack();

    // ─────────────────────────── 装配 ───────────────────────────

    private AgentService BuildAgent() => new(
        chat: async (messages, tools, onDelta, ct) =>
        {
            LlmConfig config = ResolveCurrentConfig(_settings);
            List<LlmConfig> fallbacks = _settings.AiConfigs
                .Where(item => item.FallbackEnabled && item.IsConfigured &&
                               !string.Equals(item.Name, config.Name, StringComparison.Ordinal))
                .ToList();
            return await _aiClient.ChatAsync(config, messages, tools, onDelta, fallbacks, ct)
                .ConfigureAwait(false);
        },
        tools: ActiveTools(),
        systemPrompt: () => AgentPrompts.YukiSystemPrompt,
        maxToolRounds: () => _settings.AiMaxToolRounds,
        personalityKnowledge: _ => Task.Run(BuildPersonalityKnowledge),
        memoryProvider: () => _settings.AiMemoryEnabled ? _memoryStore.PromptText : "",
        librarySnapshotProvider: BuildLibrarySnapshotAsync,
        searchSongs: (query, ct) => _library.SearchAsync(query, ct),
        volumePercent: () => (int)Math.Round(_playback.Snapshot.Volume * 100));

    /// <summary>
    /// Yuki 人格词库：取 <see cref="IYukiWordSource"/> 随机 30 条语气样本注入系统提示词。
    /// 词库缺失/读失败都返回空串，绝不影响正常对话。
    /// </summary>
    private string BuildPersonalityKnowledge()
    {
        try
        {
            return new YukiWordLibrary(_wordSource).KnowledgePrompt();
        }
        catch (Exception)
        {
            return "";
        }
    }

    /// <summary>
    /// 未配置模型时的本地兜底回复（Android YukiWordLibrary.reply 语义）：
    /// 先让本地指令（播放控制）处理，剩下的普通聊天用词库挑一条人格回复；词库无命中返回 null 交给
    /// ChatSession 的「未配置」提示。
    /// </summary>
    private async Task<ChatMessage?> LocalReplyAsync(string text, CancellationToken ct)
    {
        ChatMessage? command = await _agent!.TryLocalCommandAsync(text, ct).ConfigureAwait(true);
        if (command is not null || IsConfigured()) return command;
        try
        {
            string? reply = new YukiWordLibrary(_wordSource).Reply(text);
            return string.IsNullOrWhiteSpace(reply) ? null : new ChatMessage("assistant", reply);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// 按设置过滤工具：联网类工具（web_search / fetch_web_page）默认关闭，
    /// 只有设置页打开 AiWebSearchEnabled 才交给模型。
    /// </summary>
    private IReadOnlyList<IAgentTool> ActiveTools()
    {
        if (_settings.AiWebSearchEnabled) return _tools;
        return _tools
            .Where(tool => !IsWebTool(tool.Name))
            .ToList();
    }

    private static bool IsWebTool(string name) =>
        string.Equals(name, "web_search", StringComparison.Ordinal) ||
        string.Equals(name, "fetch_web_page", StringComparison.Ordinal);

    private ChatSession BuildSession()
    {
        var session = new ChatSession(
            agentSend: (text, onPartial, ct) => _agent!.SendMessageAsync(text, onPartial, ct),
            localCommand: LocalReplyAsync,
            isConfigured: IsConfigured,
            persist: (role, content, ct) => _conversationStore.AppendAsync(role, content, ct),
            deleteNewest: (count, ct) => _conversationStore.DeleteNewestAsync(count, ct),
            loadRecent: (limit, ct) => _conversationStore.GetRecentAsync(limit, ct),
            loadOlder: (beforeId, limit, ct) => _conversationStore.GetOlderThanAsync(beforeId, limit, ct));
        session.Changed += () => _ui.Post(SyncMessages);
        return session;
    }

    private bool IsConfigured()
    {
        LlmConfig config = ResolveCurrentConfig(_settings);
        if (string.IsNullOrWhiteSpace(config.ApiUrl)) return false;
        // 兼容本地模型（自定义 provider 允许空 Key），与旧版设置页语义一致。
        return config.Provider == "custom" || !string.IsNullOrWhiteSpace(config.ApiKey);
    }

    /// <summary>取当前生效配置（多模型优先，回落旧三字段）。</summary>
    private static LlmConfig ResolveCurrentConfig(AppSettings settings)
    {
        if (settings.AiConfigs.Count > 0)
        {
            LlmConfig? current = settings.AiConfigs.FirstOrDefault(config =>
                string.Equals(config.Name, settings.AiCurrentConfigName, StringComparison.Ordinal));
            return current ?? settings.AiConfigs[0];
        }
        return new LlmConfig
        {
            Name = "默认配置",
            Provider = "custom",
            ApiUrl = settings.AiEndpoint,
            ApiKey = settings.AiApiKey,
            Model = settings.AiModel,
            Enabled = true,
        };
    }

    /// <summary>[音乐库] 快照：概览/艺人/专辑/新增（常听排行由 Data 工具按需查询）。</summary>
    private async Task<string> BuildLibrarySnapshotAsync(CancellationToken ct)
    {
        try
        {
            int count = await _library.GetSongCountAsync(ct).ConfigureAwait(false);
            IReadOnlyList<Artist> artists = await _library.GetArtistsAsync(ct).ConfigureAwait(false);
            IReadOnlyList<Album> albums = await _library.GetAlbumsAsync(ct).ConfigureAwait(false);
            IReadOnlyList<Song> recent = await _history.GetRecentAsync(LibrarySnapshotRules.RecentCandidates, ct)
                .ConfigureAwait(false);
            return LibrarySnapshotRules.Build(
                count,
                artists.Count,
                albums.Count,
                artists.OrderByDescending(artist => artist.SongCount)
                    .Take(LibrarySnapshotRules.TopArtists)
                    .Select(artist => new SnapshotArtist(artist.Name, artist.SongCount))
                    .ToList(),
                albums.OrderByDescending(album => album.SongCount)
                    .Take(LibrarySnapshotRules.TopAlbums)
                    .Select(album => new SnapshotAlbum(
                        string.IsNullOrWhiteSpace(album.Title) ? album.Name : album.Title, album.SongCount))
                    .ToList(),
                Array.Empty<SnapshotSong>(),
                recent.Take(LibrarySnapshotRules.RecentTake)
                    .Select(song => new SnapshotSong(song.Id, song.Title, song.Artist))
                    .ToList());
        }
        catch
        {
            return "";
        }
    }

    // ─────────────────────────── 长期记忆写回 ───────────────────────────

    /// <summary>
    /// 每轮把用户/助手消息塞进记忆缓冲；缓冲攒够时用当前模型提炼一次（Android ChatViewModel 的
    /// Record/ExtractWith 语义）。记忆关闭时直接丢弃缓冲，避免后台偷偷攒数据。
    /// </summary>
    private async Task RecordMemoryAsync(string userText, CancellationToken ct)
    {
        if (_session is null) return;
        if (!_settings.AiMemoryEnabled)
        {
            _memoryStore.DropPending();
            return;
        }
        try
        {
            string reply = _session.Messages
                .FirstOrDefault(bubble => bubble.Role == "assistant")?.Content ?? "";
            bool needsExtract = _memoryStore.Record("user", userText);
            if (reply.Length > 0) needsExtract |= _memoryStore.Record("assistant", reply);
            if (!needsExtract) return;
            await _memoryStore.ExtractWithAsync(ExtractMemoryAsync, ct).ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // 用户停止本轮：缓冲留着，下一轮继续攒。
        }
        catch
        {
            // 记忆提炼失败不影响对话；丢掉缓冲避免一直卡在同一批。
            _memoryStore.DropPending();
        }
    }

    /// <summary>记忆提炼用的单次问答（不带工具，纯文本返回）。</summary>
    private async Task<string> ExtractMemoryAsync(string systemPrompt, string userPrompt, CancellationToken ct)
    {
        LlmConfig config = ResolveCurrentConfig(_settings);
        LlmResponse response = await _aiClient.ChatAsync(
            config,
            new[] { new ChatMessage("system", systemPrompt), new ChatMessage("user", userPrompt) },
            ct: ct).ConfigureAwait(false);
        return response.Content;
    }

    // ─────────────────────────── UI 投影 ───────────────────────────

    private void SyncMessages()
    {
        if (_session is null) return;
        IReadOnlyList<ChatBubble> bubbles = _session.Messages;
        while (Messages.Count > bubbles.Count) Messages.RemoveAt(Messages.Count - 1);
        for (int index = 0; index < bubbles.Count; index++)
        {
            AiChatRow row = Map(bubbles[index]);
            if (index < Messages.Count)
            {
                if (!Equals(Messages[index], row)) Messages[index] = row;
            }
            else
            {
                Messages.Add(row);
            }
        }
        Busy = _session.Thinking;
        OnPropertyChanged(nameof(HasMoreHistory));
    }

    private static AiChatRow Map(ChatBubble bubble) => new(
        bubble.Role,
        bubble.Content,
        bubble.Role == "user",
        bubble.StepList,
        bubble.Reasoning,
        bubble.Thinking,
        bubble.SongCards.Select(song => new ChatSongRow(song.Id, song.Title, song.Artist)).ToList());
}
