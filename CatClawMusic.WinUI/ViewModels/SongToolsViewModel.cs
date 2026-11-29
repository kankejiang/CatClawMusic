using System.Collections.ObjectModel;
using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.IO;
using CatClawMusic.Core.Lyrics;
using CatClawMusic.Core.Models;
using CatClawMusic.Core.VideoExport;
using CatClawMusic.WinUI.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CatClawMusic.WinUI.ViewModels;

public enum SongToolsMode
{
    Lyrics,
    Cover,
    Tags,
}

public sealed record SongToolsTarget(int SongId, SongToolsMode Mode);

/// <summary>在线歌词候选行（Android LyricsMatchScreen 候选列表的桌面形态）。</summary>
public sealed record LyricsCandidateRow(
    int Index,
    string Title,
    string Artist,
    string Album,
    string DurationText,
    string Source,
    bool IsSynced)
{
    public string Subtitle => string.Join(" · ", new[]
    {
        Artist, Album, DurationText, Source, IsSynced ? "同步" : "纯文本",
    }.Where(x => !string.IsNullOrWhiteSpace(x)));

    public string Badge => IsSynced ? "带时间轴" : "纯文本";
}

/// <summary>Android LyricsMatchScreen / CoverMatchScreen / MetadataEditScreen 合并为一个歌曲工具页。</summary>
public sealed partial class SongToolsViewModel : ObservableObject
{
    private readonly ILibraryRepository _library;
    private readonly ISongFileTools _tools;
    private readonly IFilePickerService _picker;
    private readonly IMusicScanService _scanner;
    private readonly INavigationService _navigation;
    private readonly ILyricsSearchService _lyricsSearch;
    private readonly ILyricsTextRuleApplier _lyricsRules;
    private readonly ILyricsSettingsStore _lyricsSettingsStore;
    private readonly IUiDispatcher _ui;
    private readonly IMusicLibraryRefreshService _refreshBus;
    private readonly ILyricVideoExportService _videoExport;
    private readonly List<LyricsSearchCandidate> _candidateData = new();
    private LyricsSettings _lyricsSettings = new();

    private Song? _song;
    private SongToolsMode _mode = SongToolsMode.Lyrics;
    private string _title = "";
    private string _artist = "";
    private string _album = "";
    private string _genre = "";
    private string _year = "";
    private string _track = "";
    private string? _pendingLyrics;
    private string? _pendingCover;
    private string _message = "";
    private bool _busy;
    private LyricsCandidateRow? _selectedCandidate;
    private string _candidatePreview = "";
    private string _previewRuleHint = "";

    // 歌词视频导出状态（渲染/编码全在服务里，VM 只持有进度与结果）。
    private CancellationTokenSource? _videoExportCts;
    private bool _isVideoExporting;
    private bool _videoExportActive;
    private double _videoExportProgress;
    private string _videoExportStatus = "";
    private string _videoExportPath = "";
    private string _videoExportError = "";

    public SongToolsViewModel(
        ILibraryRepository library,
        ISongFileTools tools,
        IFilePickerService picker,
        IMusicScanService scanner,
        INavigationService navigation,
        ILyricsSearchService lyricsSearch,
        ILyricsTextRuleApplier lyricsRules,
        ILyricsSettingsStore lyricsSettingsStore,
        IUiDispatcher ui,
        IMusicLibraryRefreshService refreshBus,
        ILyricVideoExportService videoExport)
    {
        _library = library;
        _tools = tools;
        _picker = picker;
        _scanner = scanner;
        _navigation = navigation;
        _lyricsSearch = lyricsSearch;
        _lyricsRules = lyricsRules;
        _lyricsSettingsStore = lyricsSettingsStore;
        _ui = ui;
        _refreshBus = refreshBus;
        _videoExport = videoExport;

        // 规则在任意线程被改（设置页保存/恢复默认）时，切回 UI 线程重算预览，
        // 保证「看到的」始终等于「写进去的」。
        _lyricsSettingsStore.Changed += OnLyricsSettingsChanged;
    }

    public string Header => _mode switch
    {
        SongToolsMode.Cover => "封面匹配",
        SongToolsMode.Tags => "编辑标签",
        _ => "歌词匹配",
    };

    public string Subtitle => _mode switch
    {
        SongToolsMode.Cover => "选一张图片作为本地封面，写入缓存目录",
        SongToolsMode.Tags => "写入 Title/Artist/Album/Genre/Year/Track",
        _ => "选一个 .lrc 作为同名侧车歌词，播放页立即读取",
    };

    public bool IsLyrics => _mode == SongToolsMode.Lyrics;
    public bool IsCover => _mode == SongToolsMode.Cover;
    public bool IsTags => _mode == SongToolsMode.Tags;

    public string SongTitle { get; private set; } = "";
    public string SongArtist { get; private set; } = "";
    public string? SongCoverPath { get; private set; }
    public string LyricsPathText { get; private set; } = "未找到侧车歌词";
    public string EmbeddedLyricsText { get; private set; } = "未检测内嵌歌词";
    public string CoverPathText { get; private set; } = "使用内嵌/缓存封面";
    public ObservableCollection<LyricsCandidateRow> Candidates { get; } = new();
    public string CandidatesHeader => Candidates.Count == 0 ? "在线候选" : $"在线候选（{Candidates.Count}）";
    public bool HasCandidates => Candidates.Count > 0;
    public string CandidatePreview
    {
        get => _candidatePreview;
        private set => SetProperty(ref _candidatePreview, value);
    }

    /// <summary>预览说明：告诉用户这份预览已经套过哪份规则、按哪个格式编码。</summary>
    public string PreviewRuleHint
    {
        get => _previewRuleHint;
        private set
        {
            if (!SetProperty(ref _previewRuleHint, value)) return;
            OnPropertyChanged(nameof(HasPreviewRuleHint));
        }
    }

    public bool HasPreviewRuleHint => _previewRuleHint.Length > 0;
    public LyricsCandidateRow? SelectedCandidate
    {
        get => _selectedCandidate;
        private set
        {
            if (SetProperty(ref _selectedCandidate, value))
                OnPropertyChanged(nameof(HasSelectedCandidate));
        }
    }
    public bool HasSelectedCandidate => _selectedCandidate is not null;
    public string PendingLyricsText => _pendingLyrics is null ? "尚未选择文件" : PathText.FileName(_pendingLyrics);
    public string PendingCoverText => _pendingCover is null ? "尚未选择图片" : PathText.FileName(_pendingCover);

    public string Title { get => _title; set => SetProperty(ref _title, value); }
    public string Artist { get => _artist; set => SetProperty(ref _artist, value); }
    public string Album { get => _album; set => SetProperty(ref _album, value); }
    public string Genre { get => _genre; set => SetProperty(ref _genre, value); }
    public string Year { get => _year; set => SetProperty(ref _year, value); }
    public string Track { get => _track; set => SetProperty(ref _track, value); }

    // ---- 编辑字段可见性（来自设置页「歌曲工具编辑字段」8 个开关）----
    // 标题/歌手/专辑是必显字段（EditFieldVisibility 文档约定），不参与裁剪。

    public bool ShowAlbumArtist => IsFieldVisible("albumArtist");

    public bool ShowGenre => IsFieldVisible("genre");

    public bool ShowDate => IsFieldVisible("date");

    public bool ShowTrackNumber => IsFieldVisible("trackNumber");

    public bool ShowDiscNumber => IsFieldVisible("discNumber");

    public bool ShowComposer => IsFieldVisible("composer");

    public bool ShowLyricist => IsFieldVisible("lyricist");

    public bool ShowComment => IsFieldVisible("comment");

    /// <summary>只要有字段被隐藏就显示一行提示：保存时这些字段保持原值，不会被清空。</summary>
    public bool HasHiddenEditFields => !ShowGenre || !ShowDate || !ShowTrackNumber;

    private bool IsFieldVisible(string key) => _lyricsSettings.EditFields.IsVisible(key);

    private void NotifyEditFieldVisibility()
    {
        OnPropertyChanged(nameof(ShowAlbumArtist));
        OnPropertyChanged(nameof(ShowGenre));
        OnPropertyChanged(nameof(ShowDate));
        OnPropertyChanged(nameof(ShowTrackNumber));
        OnPropertyChanged(nameof(ShowDiscNumber));
        OnPropertyChanged(nameof(ShowComposer));
        OnPropertyChanged(nameof(ShowLyricist));
        OnPropertyChanged(nameof(ShowComment));
        OnPropertyChanged(nameof(HasHiddenEditFields));
    }

    public string Message
    {
        get => _message;
        private set => SetProperty(ref _message, value);
    }

    public bool Busy
    {
        get => _busy;
        private set => SetProperty(ref _busy, value);
    }

    // ---- 系统分享：WinRT（DataTransferManager/剪贴板）调用留在 code-behind，VM 只给数据与状态 ----

    public bool CanShareSong => _song is not null;

    public string ShareSongTitle => _song?.Title ?? "";

    /// <summary>分享文本：「标题 — 艺术家」（无艺术家时只发标题）。</summary>
    public string ShareSongText => _song is null
        ? ""
        : string.IsNullOrWhiteSpace(_song.Artist)
            ? _song.Title
            : $"{_song.Title} — {_song.Artist}";

    /// <summary>本地歌曲的文件路径；远程曲/无本地文件时为空串，分享时只发文本。</summary>
    public string ShareSongFilePath => _song?.FilePath ?? "";

    /// <summary>分享结果由视图回写到左侧状态区。</summary>
    public void SetShareStatus(string message) => Message = message;

    // ---- 歌词视频导出（MVP：竖屏 9:16、单曲；渲染与编码在 ILyricVideoExportService）----

    public bool IsVideoExporting
    {
        get => _isVideoExporting;
        private set
        {
            if (!SetProperty(ref _isVideoExporting, value)) return;
            OnPropertyChanged(nameof(IsVideoExportIdle));
        }
    }

    public bool IsVideoExportIdle => !_isVideoExporting;

    /// <summary>导出面板是否显示（开始导出/有结果时显示）。</summary>
    public bool VideoExportActive
    {
        get => _videoExportActive;
        private set => SetProperty(ref _videoExportActive, value);
    }

    public double VideoExportProgress
    {
        get => _videoExportProgress;
        private set => SetProperty(ref _videoExportProgress, value);
    }

    public string VideoExportStatus
    {
        get => _videoExportStatus;
        private set => SetProperty(ref _videoExportStatus, value);
    }

    public string VideoExportPath
    {
        get => _videoExportPath;
        private set
        {
            if (!SetProperty(ref _videoExportPath, value)) return;
            OnPropertyChanged(nameof(HasVideoExportPath));
        }
    }

    public bool HasVideoExportPath => _videoExportPath.Length > 0;

    public string VideoExportError
    {
        get => _videoExportError;
        private set
        {
            if (!SetProperty(ref _videoExportError, value)) return;
            OnPropertyChanged(nameof(HasVideoExportError));
        }
    }

    public bool HasVideoExportError => _videoExportError.Length > 0;

    /// <summary>建计划：读歌词、算时长/帧数/预估体积（不写文件，UI 先展示再让用户选路径）。</summary>
    public async Task<LyricVideoExportPlan> PlanVideoExportAsync(
        LyricVideoAspect aspect = LyricVideoAspect.Portrait9x16,
        long startMs = 0,
        long maxDurationMs = LyricVideoRules.DefaultMaxDurationMs,
        CancellationToken ct = default)
    {
        LyricVideoEncoding encoding = LyricVideoRules.Encoding(aspect);
        if (_song is null)
        {
            var empty = new LyricVideoTimeline(0, 0, 0, 0, Array.Empty<LyricVideoSegment>(), HasLyrics: false);
            return new LyricVideoExportPlan(empty, encoding, 0, 0, "歌词视频.mp4", "请先选择歌曲。");
        }

        return await _videoExport.CreatePlanAsync(_song, aspect, startMs, maxDurationMs, ct).ConfigureAwait(true);
    }

    /// <summary>开始导出：服务在后台渲染编码，进度回到 UI 线程；取消/失败都只更新状态。</summary>
    public async Task StartVideoExportAsync(LyricVideoExportPlan plan, string outputPath)
    {
        if (_song is null || _isVideoExporting) return;

        _videoExportCts?.Dispose();
        _videoExportCts = new CancellationTokenSource();
        CancellationToken ct = _videoExportCts.Token;

        IsVideoExporting = true;
        VideoExportActive = true;
        VideoExportProgress = 0;
        VideoExportPath = "";
        VideoExportError = "";
        VideoExportStatus = "准备导出…";

        var progress = new Progress<LyricVideoExportProgress>(p =>
        {
            VideoExportProgress = p.Fraction;
            VideoExportStatus = p.Status;
        });

        try
        {
            LyricVideoExportResult result = await _videoExport
                .ExportAsync(_song, plan, outputPath, progress, ct)
                .ConfigureAwait(true);

            if (result.Success && !string.IsNullOrWhiteSpace(result.Path))
            {
                VideoExportPath = result.Path!;
                VideoExportProgress = 1;
                VideoExportStatus = result.Silent
                    ? "导出完成（未含音轨：音频解码失败，已按静音视频输出）。"
                    : "导出完成。";
            }
            else
            {
                VideoExportError = result.Error ?? "导出失败。";
                VideoExportStatus = "导出失败。";
            }
        }
        catch (OperationCanceledException)
        {
            VideoExportStatus = "已取消导出。";
        }
        catch (Exception ex)
        {
            VideoExportError = ex.Message;
            VideoExportStatus = "导出失败。";
        }
        finally
        {
            IsVideoExporting = false;
        }
    }

    public void CancelVideoExport()
    {
        try
        {
            _videoExportCts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // 已完成：忽略。
        }
    }

    /// <summary>重新开始导出前清掉上一次结果（保留面板可见性由 StartVideoExportAsync 设置）。</summary>
    public void ResetVideoExportPanel()
    {
        VideoExportProgress = 0;
        VideoExportPath = "";
        VideoExportError = "";
        VideoExportStatus = "";
        VideoExportActive = false;
    }

    /// <summary>给 UI 的体积文案（1 位小数）。</summary>
    public static string FormatVideoBytes(long bytes) => bytes switch
    {
        <= 0 => "—",
        < 1024 * 1024 => $"{bytes / 1024.0:0.0} KB",
        < 1024L * 1024 * 1024 => $"{bytes / (1024.0 * 1024):0.0} MB",
        _ => $"{bytes / (1024.0 * 1024 * 1024):0.00} GB",
    };

    /// <summary>给 UI 的时长文案（分:秒）。</summary>
    public static string FormatVideoDuration(long durationMs)
    {
        TimeSpan span = TimeSpan.FromMilliseconds(Math.Max(0, durationMs));
        return span.TotalHours >= 1
            ? $"{(int)span.TotalHours}:{span.Minutes:00}:{span.Seconds:00}"
            : $"{span.Minutes}:{span.Seconds:00}";
    }

    public async Task LoadAsync(SongToolsTarget target)
    {
        _mode = target.Mode;
        OnPropertyChanged(nameof(Header));
        OnPropertyChanged(nameof(Subtitle));
        OnPropertyChanged(nameof(IsLyrics));
        OnPropertyChanged(nameof(IsCover));
        OnPropertyChanged(nameof(IsTags));

        // 预览要按当前规则算，所以先把规则读进来（store 有内存缓存，重复进入很便宜）。
        await RefreshLyricsSettingsAsync().ConfigureAwait(true);

        Song? song = await _library.GetSongAsync(target.SongId).ConfigureAwait(true);
        if (song is null)
        {
            Message = "歌曲不存在";
            return;
        }
        _song = song;
        OnPropertyChanged(nameof(CanShareSong));
        OnPropertyChanged(nameof(ShareSongTitle));
        OnPropertyChanged(nameof(ShareSongText));
        OnPropertyChanged(nameof(ShareSongFilePath));
        SongTitle = song.Title;
        _candidateData.Clear();
        Candidates.Clear();
        SelectedCandidate = null;
        CandidatePreview = "";
        PreviewRuleHint = "";
        OnPropertyChanged(nameof(HasCandidates));
        OnPropertyChanged(nameof(CandidatesHeader));
        SongArtist = string.Join(" · ", new[] { song.Artist, song.Album }.Where(x => !string.IsNullOrWhiteSpace(x)));
        SongCoverPath = song.CoverArtPath;
        LyricsPathText = string.IsNullOrWhiteSpace(song.LyricsPath) ? "未找到侧车歌词" : song.LyricsPath!;
        CoverPathText = string.IsNullOrWhiteSpace(song.CoverArtPath) ? "使用内嵌/缓存封面" : song.CoverArtPath!;
        string? embedded = null;
        try
        {
            embedded = await _tools.ReadEmbeddedLyricsAsync(song.Id).ConfigureAwait(true);
        }
        catch
        {
            // 内嵌歌词读取失败只影响提示文案，不阻断工具页。
        }
        EmbeddedLyricsText = string.IsNullOrWhiteSpace(embedded)
            ? "未检测内嵌歌词"
            : $"已检测内嵌歌词（{embedded!.Length} 字符）";
        Title = song.Title;
        Artist = song.Artist;
        Album = song.Album;
        Genre = song.Genre ?? "";
        Year = song.Year > 0 ? song.Year.ToString() : "";
        Track = song.TrackNumber > 0 ? song.TrackNumber.ToString() : "";
        OnPropertyChanged(nameof(SongTitle));
        OnPropertyChanged(nameof(SongArtist));
        OnPropertyChanged(nameof(SongCoverPath));
        OnPropertyChanged(nameof(LyricsPathText));
        OnPropertyChanged(nameof(EmbeddedLyricsText));
        OnPropertyChanged(nameof(CoverPathText));
    }

    [RelayCommand]
    private async Task PickLyricsAsync()
    {
        string? path = await _picker.PickFileAsync(new[] { ".lrc", ".txt" }).ConfigureAwait(true);
        if (path is null) return;
        _pendingLyrics = path;
        OnPropertyChanged(nameof(PendingLyricsText));
        Message = "已选择歌词，点「写入」应用";
    }

    [RelayCommand]
    private async Task ApplyLyricsAsync()
    {
        if (_song is null || _pendingLyrics is null) return;
        int songId = _song.Id;
        Busy = true;
        SongFileToolResult result = await _tools.ApplyLyricsAsync(songId, _pendingLyrics).ConfigureAwait(true);
        Message = result.Message;
        Busy = false;
        if (result.Ok)
        {
            await ReloadAsync().ConfigureAwait(true);
            NotifySongWritten(songId, "侧车歌词写回");
        }
    }

    [RelayCommand]
    private async Task ApplyEmbeddedLyricsAsync()
    {
        if (_song is null || _pendingLyrics is null) return;
        int songId = _song.Id;
        Busy = true;
        SongFileToolResult result = await _tools.ApplyEmbeddedLyricsAsync(songId, _pendingLyrics).ConfigureAwait(true);
        Message = result.Message;
        Busy = false;
        if (result.Ok)
        {
            await ReloadAsync().ConfigureAwait(true);
            NotifySongWritten(songId, "内嵌歌词写回");
        }
    }

    [RelayCommand]
    private async Task SearchLyricsAsync()
    {
        if (_song is null) return;
        Busy = true;
        _candidateData.Clear();
        Candidates.Clear();
        SelectedCandidate = null;
        CandidatePreview = "";
        Message = "正在搜索在线歌词…";
        try
        {
            LyricsSearchTarget target = LyricsSearchRules.FromSong(_song);
            IReadOnlyList<LyricsSearchCandidate> found =
                await _lyricsSearch.SearchAsync(target, 20).ConfigureAwait(true);
            foreach (LyricsSearchCandidate candidate in found)
            {
                _candidateData.Add(candidate);
                Candidates.Add(new LyricsCandidateRow(
                    _candidateData.Count - 1,
                    candidate.TrackTitle,
                    candidate.Artist,
                    candidate.Album,
                    candidate.DurationMs > 0
                        ? TimeSpan.FromMilliseconds(candidate.DurationMs).ToString(@"mm\:ss")
                        : "",
                    candidate.SourceName,
                    candidate.IsSynced));
            }
            string error = _lyricsSearch.LastError ?? "";
            Message = Candidates.Count == 0
                ? error.Length == 0 ? "没有找到在线歌词" : $"没有找到在线歌词（{error}）"
                : $"找到 {Candidates.Count} 个候选，点选后写入";
        }
        catch (Exception ex)
        {
            Message = $"搜索失败：{ex.Message}";
        }
        finally
        {
            Busy = false;
            OnPropertyChanged(nameof(HasCandidates));
            OnPropertyChanged(nameof(CandidatesHeader));
        }
    }

    /// <summary>code-behind 把候选列表点击转成这个意图（View 不直接改 State）。</summary>
    public void SelectCandidate(LyricsCandidateRow? row)
    {
        if (row is null || row.Index < 0 || row.Index >= _candidateData.Count) return;
        SelectedCandidate = row;
        RefreshCandidatePreview();
    }

    /// <summary>
    /// 预览与写入共用唯一规则入口 <see cref="ILyricsTextRuleApplier"/>：
    /// 预览先 Apply，服务端写回时也 Apply 同一份设置，所以两者内容一致。
    /// </summary>
    private void RefreshCandidatePreview()
    {
        if (SelectedCandidate is not { } row || row.Index < 0 || row.Index >= _candidateData.Count)
        {
            CandidatePreview = "";
            PreviewRuleHint = "";
            return;
        }

        string raw = _candidateData[row.Index].LyricsText;
        string applied;
        try
        {
            LyricsExportFormat format = LyricsFormatCatalog.ParseOrDefault(_lyricsSettings.DefaultLyricsFormat);
            applied = _lyricsRules.Apply(raw, _lyricsSettings, format);
            PreviewRuleHint = "预览已套用歌词规则 · " + LyricsFormatCatalog.Label(format) + "（与写入内容一致）";
        }
        catch
        {
            // 规则应用失败时退回原文，至少能看到候选内容本身。
            applied = raw;
            PreviewRuleHint = "规则应用失败，下面显示的是原始歌词";
        }

        CandidatePreview = applied.Length <= 600 ? applied : applied[..600] + "…";
    }

    private async Task RefreshLyricsSettingsAsync()
    {
        try
        {
            _lyricsSettings = await _lyricsSettingsStore.GetAsync().ConfigureAwait(true);
        }
        catch
        {
            // 读不到就按默认规则预览/默认可见性编辑，不阻断工具页。
            _lyricsSettings = new LyricsSettings();
        }

        NotifyEditFieldVisibility();
    }

    private void OnLyricsSettingsChanged(object? sender, LyricsSettings settings)
        => _ui.Post(() =>
        {
            // 设置页保存/恢复默认后重算当前预览与编辑字段可见性。
            _lyricsSettings = settings;
            RefreshCandidatePreview();
            NotifyEditFieldVisibility();
            // 歌词规则变了：让已打开的页面重读一次（规则只影响后续写盘，重读代价很小）。
            _refreshBus.NotifyLibraryChanged("歌词规则更新");
        });

    [RelayCommand]
    private async Task ApplyCandidateEmbeddedAsync()
        => await ApplyCandidateAsync(embedded: true).ConfigureAwait(true);

    [RelayCommand]
    private async Task ApplyCandidateSidecarAsync()
        => await ApplyCandidateAsync(embedded: false).ConfigureAwait(true);

    private async Task ApplyCandidateAsync(bool embedded)
    {
        if (_song is null || SelectedCandidate is null) return;
        int index = SelectedCandidate.Index;
        if (index < 0 || index >= _candidateData.Count) return;
        LyricsSearchCandidate candidate = _candidateData[index];
        int songId = _song.Id;
        Busy = true;
        SongFileToolResult result = await _tools
            .ApplyLyricsTextAsync(songId, candidate.LyricsText, embedded)
            .ConfigureAwait(true);
        Message = result.Message;
        Busy = false;
        if (result.Ok)
        {
            await ReloadAsync().ConfigureAwait(true);
            NotifySongWritten(songId, "在线歌词写回");
        }
    }

    [RelayCommand]
    private async Task PickCoverAsync()
    {
        string? path = await _picker.PickFileAsync(new[] { ".jpg", ".jpeg", ".png", ".webp" }).ConfigureAwait(true);
        if (path is null) return;
        _pendingCover = path;
        OnPropertyChanged(nameof(PendingCoverText));
        Message = "已选择图片，点「写入」应用";
    }

    [RelayCommand]
    private async Task ApplyCoverAsync()
    {
        if (_song is null || _pendingCover is null) return;
        int songId = _song.Id;
        Busy = true;
        SongFileToolResult result = await _tools.ApplyCoverAsync(songId, _pendingCover).ConfigureAwait(true);
        Message = result.Message;
        Busy = false;
        if (result.Ok)
        {
            await ReloadAsync().ConfigureAwait(true);
            NotifySongWritten(songId, "封面写回");
        }
    }

    [RelayCommand]
    private async Task SaveTagsAsync()
    {
        if (_song is null) return;

        // 隐藏字段用「当前歌曲的原值」补齐：写回是整份标签，空值会覆盖掉用户没看到的数据。
        SongTagEdit edit = BuildTagEdit(_song);
        int songId = _song.Id;

        Busy = true;
        SongFileToolResult result = await _tools.WriteTagsAsync(songId, edit, _pendingCover).ConfigureAwait(true);
        Message = result.Message;
        Busy = false;
        if (!result.Ok) return;

        // 保存成功后重读曲库行 + 重新扫描所在目录；两步都不改编辑结果，只刷新展示。
        await RefreshLibraryAsync().ConfigureAwait(true);
        await ReloadAsync().ConfigureAwait(true);
        // 通知已打开的播放页/全屏歌词页：当前曲目元数据变了（它们只重读展示，不重建队列）。
        NotifySongWritten(songId, "标签写回");

        if (_song is null) return;

        // data-layer 的「标签写入后曲库行同步」可能还未落盘：检测到重读仍是旧值就先用本次写入值显示，
        // 避免用户以为没保存。等同步生效后这段自动不再触发。
        if (IsStaleAfterWrite(_song, edit))
        {
            _song = _song with
            {
                Title = edit.Title,
                Artist = edit.Artist,
                Album = edit.Album,
                Genre = edit.Genre,
                Year = edit.Year,
                TrackNumber = edit.TrackNumber,
            };
            ApplyEditToView(edit);
            Message = result.Message + "（曲库行同步滞后，界面已按本次写入值显示）";
        }
    }

    /// <summary>组装写盘用的编辑值；不可见字段一律回填原值（Keep），不传空覆盖。</summary>
    private SongTagEdit BuildTagEdit(Song current) => new(
        Title.Trim(),
        Artist.Trim(),
        Album.Trim(),
        ShowGenre ? Genre.Trim() : current.Genre ?? "",
        ShowDate ? ParseInt(Year) : current.Year,
        ShowTrackNumber ? ParseInt(Track) : current.TrackNumber);

    /// <summary>重读后的曲库行是否还停在写入前的旧值。</summary>
    private static bool IsStaleAfterWrite(Song song, SongTagEdit edit) =>
        !string.Equals(song.Title, edit.Title, StringComparison.Ordinal) ||
        !string.Equals(song.Artist, edit.Artist, StringComparison.Ordinal) ||
        !string.Equals(song.Album, edit.Album, StringComparison.Ordinal) ||
        !string.Equals(song.Genre ?? "", edit.Genre, StringComparison.Ordinal) ||
        song.Year != edit.Year ||
        song.TrackNumber != edit.TrackNumber;

    /// <summary>把本次写入值兜到界面（左侧曲目头 + 编辑框），只在曲库行同步滞后时调用。</summary>
    private void ApplyEditToView(SongTagEdit edit)
    {
        Title = edit.Title;
        Artist = edit.Artist;
        Album = edit.Album;
        if (ShowGenre) Genre = edit.Genre;
        if (ShowDate) Year = edit.Year > 0 ? edit.Year.ToString() : "";
        if (ShowTrackNumber) Track = edit.TrackNumber > 0 ? edit.TrackNumber.ToString() : "";

        SongTitle = edit.Title;
        SongArtist = string.Join(" · ", new[] { edit.Artist, edit.Album }.Where(x => !string.IsNullOrWhiteSpace(x)));
        OnPropertyChanged(nameof(SongTitle));
        OnPropertyChanged(nameof(SongArtist));
    }

    /// <summary>写盘成功后广播一次，让已打开的播放页/歌词页重读该曲目（本页已自行重读）。</summary>
    private void NotifySongWritten(int songId, string reason)
    {
        if (songId > 0) _refreshBus.NotifySongChanged(songId, reason);
    }

    private async Task ReloadAsync()
    {
        if (_song is not null)
            await LoadAsync(new SongToolsTarget(_song.Id, _mode)).ConfigureAwait(true);
    }

    private async Task RefreshLibraryAsync()
    {
        if (_song is null || string.IsNullOrWhiteSpace(_song.FilePath)) return;
        try
        {
            string? folder = PathText.Directory(_song.FilePath);
            if (!string.IsNullOrWhiteSpace(folder))
                await _scanner.ScanAsync(new[] { folder }).ConfigureAwait(true);
        }
        catch
        {
            // 扫描失败不覆盖写标签结果。
        }
    }

    private static int ParseInt(string value)
    {
        int.TryParse(value.Trim(), out int result);
        return Math.Max(0, result);
    }

    [RelayCommand]
    private void GoBack() => _navigation.GoBack();
}
