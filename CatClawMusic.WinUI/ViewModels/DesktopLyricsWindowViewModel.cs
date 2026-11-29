using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Lyrics;
using CatClawMusic.Core.Models;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LyricsDocument = CatClawMusic.Core.Lyrics.Lyrics;

namespace CatClawMusic.WinUI.ViewModels;

/// <summary>
/// 桌面歌词悬浮窗的展示快照。行文本/进度/样式全部来自 Core 的
/// <see cref="DesktopLyricPresenter.Build"/>，VM 只做「歌词加载 + 播放位置」的搬运。
/// </summary>
public sealed record DesktopLyricsUiState
{
    public string SongTitle { get; init; } = "CatClaw Music";
    public string CurrentText { get; init; } = "等待播放";
    public string NextText { get; init; } = "";
    public bool HasLine { get; init; }
    public bool HasSong { get; init; }
    public bool IsPlaying { get; init; }
    public string PlayGlyph { get; init; } = "\uE768";

    public double FontSize { get; init; } = DesktopLyricSettings.DefaultFontSize;
    public string TextColor { get; init; } = DesktopLyricSettings.DefaultTextColor;
    public string HighlightColor { get; init; } = DesktopLyricSettings.DefaultHighlightColor;
    public double BackgroundOpacity { get; init; } = DesktopLyricSettings.DefaultBackgroundOpacity;
    public bool ShowNextLine { get; init; }
    public bool ClickThrough { get; init; }
    public bool Topmost { get; init; } = true;
    public double PosYRatio { get; init; } = DesktopLyricSettings.DefaultPosYRatio;

    /// <summary>当前行逐字填充进度 0..1（窗口可据此画高亮，无需求时忽略）。</summary>
    public double Progress { get; init; }

    public static DesktopLyricsUiState Empty => new();
}

/// <summary>
/// 桌面歌词窗口 VM：订阅播放快照与桌面歌词设置，不引用任何 Window/XAML 类型。
/// 行索引、空行回退、下一行选择、进度、样式归一化全部交给 <see cref="DesktopLyricPresenter"/>。
/// </summary>
public sealed partial class DesktopLyricsWindowViewModel : ObservableObject
{
    private readonly IPlaybackService _playback;
    private readonly ILyricsService _lyricsService;
    private readonly IUiDispatcher _ui;
    private readonly IDesktopLyricSettingsStore _settingsStore;

    private LyricsDocument? _lyrics;
    private int _lyricsSongId = -1;
    private int _loadingSongId = -1;
    private DesktopLyricSettings _settings = new();
    private DesktopLyricsUiState _state = DesktopLyricsUiState.Empty;

    public DesktopLyricsWindowViewModel(
        IPlaybackService playback,
        ILyricsService lyricsService,
        IUiDispatcher ui,
        IDesktopLyricSettingsStore settingsStore)
    {
        _playback = playback;
        _lyricsService = lyricsService;
        _ui = ui;
        _settingsStore = settingsStore;
        _playback.Changed += OnPlaybackChanged;
        _settingsStore.Changed += OnSettingsChanged;
        _ = LoadSettingsAsync();
    }

    public DesktopLyricsUiState State
    {
        get => _state;
        private set
        {
            _state = value;
            OnPropertyChanged();
        }
    }

    /// <summary>窗口加载时调用：确保首次设置已读到（窗口据此按 PosYRatio 定位）。</summary>
    public Task InitializeAsync() => LoadSettingsAsync();

    /// <summary>拖动结束由窗口回报的新位置比例（已由 DesktopLyricGeometry 算好）。</summary>
    public async Task SavePositionRatioAsync(double ratio)
    {
        try
        {
            _settings = _settings with { PosYRatio = DesktopLyricGeometry.ClampRatio(ratio) };
            await _settingsStore.SaveAsync(_settings).ConfigureAwait(true);
        }
        catch
        {
            // 位置保存失败不影响本次拖动结果，窗口仍停在用户拖到的地方。
        }
    }

    private async Task LoadSettingsAsync()
    {
        try
        {
            _settings = await _settingsStore.GetAsync().ConfigureAwait(true);
        }
        catch
        {
            // 读不到就按默认样式显示，不阻断窗口。
            _settings = new DesktopLyricSettings();
        }

        Apply(_playback.Snapshot);
    }

    private void OnPlaybackChanged(object? sender, PlaybackSnapshot snapshot)
        => _ui.Post(() => Apply(snapshot));

    private void OnSettingsChanged(object? sender, DesktopLyricSettings settings)
        => _ui.Post(() =>
        {
            _settings = settings;
            Apply(_playback.Snapshot);
        });

    private void Apply(PlaybackSnapshot snapshot)
    {
        Song? song = snapshot.CurrentSong;
        long positionMs = (long)(snapshot.PositionSeconds * 1000);

        if (song is not null && song.Id != _lyricsSongId)
        {
            _lyricsSongId = song.Id;
            _lyrics = null;
            _loadingSongId = song.Id;
            _ = LoadLyricsAsync(song);
        }

        // 行索引/空行回退/下一行/进度/样式归一化全在 Core；这里只决定「没行时显示什么提示」。
        DesktopLyricDisplay display = DesktopLyricPresenter.Build(_lyrics, positionMs, _settings);

        string current;
        string next;
        if (display.HasLine)
        {
            current = string.IsNullOrWhiteSpace(display.CurrentText) ? "♪" : display.CurrentText;
            next = display.ShowNextLine ? display.NextText : "";
        }
        else if (song is not null && _loadingSongId == song.Id)
        {
            current = "歌词加载中…";
            next = "";
        }
        else
        {
            current = song is null ? "等待播放" : "暂无歌词";
            next = "";
        }

        State = new DesktopLyricsUiState
        {
            SongTitle = song is null
                ? "CatClaw Music"
                : song.Title + (string.IsNullOrWhiteSpace(song.Artist) ? "" : " — " + song.Artist),
            CurrentText = current,
            NextText = next,
            HasLine = display.HasLine,
            HasSong = song is not null,
            IsPlaying = snapshot.IsPlaying,
            PlayGlyph = snapshot.IsPlaying ? "\uE769" : "\uE768",
            FontSize = display.FontSize,
            TextColor = display.TextColor,
            HighlightColor = display.HighlightColor,
            BackgroundOpacity = display.BackgroundOpacity,
            ShowNextLine = display.ShowNextLine,
            ClickThrough = display.ClickThrough,
            Topmost = _settings.Topmost,
            PosYRatio = _settings.PosYRatio,
            Progress = display.Progress,
        };
    }

    private async Task LoadLyricsAsync(Song song)
    {
        try
        {
            LyricsDocument? lyrics = await _lyricsService.GetLyricsAsync(song).ConfigureAwait(true);
            if (_playback.Snapshot.CurrentSong?.Id != song.Id) return;
            _lyrics = lyrics;
            _loadingSongId = -1;
        }
        catch
        {
            _lyrics = null;
            if (_loadingSongId == song.Id) _loadingSongId = -1;
        }

        Apply(_playback.Snapshot);
    }

    /// <summary>关闭按钮：先把 Enabled 落盘为 false（否则下次启动窗口会自己回来），窗口再自关。</summary>
    [RelayCommand]
    private async Task CloseWindowAsync()
    {
        try
        {
            _settings = _settings with { Enabled = false };
            await _settingsStore.SaveAsync(_settings).ConfigureAwait(true);
        }
        catch
        {
            // 落盘失败也要让窗口关掉：用户点的是关闭。
        }
    }

    [RelayCommand]
    private void TogglePlayPause() => _playback.TogglePlayPause();

    [RelayCommand]
    private void Next() => _playback.Next();

    [RelayCommand]
    private void Previous() => _playback.Previous();
}
