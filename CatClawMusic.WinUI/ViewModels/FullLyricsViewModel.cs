using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Lyrics;
using CatClawMusic.Core.Models;
using CatClawMusic.WinUI.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LyricsDocument = CatClawMusic.Core.Lyrics.Lyrics;

namespace CatClawMusic.WinUI.ViewModels;

public sealed record FullLyricsUiState
{
    public bool HasSong { get; init; }
    public int SongId { get; init; }
    public string Title { get; init; } = "";
    public string Artist { get; init; } = "";
    public string? CoverPath { get; init; }
    public bool IsPlaying { get; init; }
    public double PositionSeconds { get; init; }
    public double DurationSeconds { get; init; }
    public IReadOnlyList<LyricRow> Lines { get; init; } = Array.Empty<LyricRow>();
    public int ActiveIndex { get; init; } = -1;
    public string? Message { get; init; }

    public static FullLyricsUiState Empty => new();
}

/// <summary>
/// 全屏歌词 VM。只依赖 Core 的播放/歌词接口；行列表保持稳定，位置更新只刷新当前行进度，
/// 因此全列表滚动不会被每帧的重建打断。
/// </summary>
public sealed partial class FullLyricsViewModel : ObservableObject
{
    private readonly IPlaybackService _playback;
    private readonly ILyricsService _lyricsService;
    private readonly INavigationService _navigation;
    private readonly IUiDispatcher _ui;
    private readonly ILibraryRepository _library;
    private readonly IMusicLibraryRefreshService _refreshBus;
    private readonly ILyricsSettingsStore _lyricsSettingsStore;

    /// <summary>写回总线重读到的曲目行：id 与快照一致时覆盖展示（不替换播放队列）。</summary>
    private Song? _refreshedSong;

    /// <summary>是否对歌词去空行（来自设置，默认开）。</summary>
    private bool _removeEmptyLines = true;

    private LyricsDocument? _lyrics;

    /// <summary>过滤后的展示歌词；<see cref="_lyrics"/> 始终保存原始行。</summary>
    private LyricsDocument? _displayLyrics;

    private int _lyricsSongId = -1;
    private bool _loading;
    private IReadOnlyList<LyricRow> _rows = Array.Empty<LyricRow>();
    private int _activeIndex = -2;
    private int _lastSongId;

    private FullLyricsUiState _state = FullLyricsUiState.Empty;

    public FullLyricsUiState State
    {
        get => _state;
        private set
        {
            _state = value;
            OnPropertyChanged();
        }
    }

    public FullLyricsViewModel(
        IPlaybackService playback,
        ILyricsService lyricsService,
        INavigationService navigation,
        IUiDispatcher ui,
        ILibraryRepository library,
        IMusicLibraryRefreshService refreshBus,
        ILyricsSettingsStore lyricsSettingsStore)
    {
        _playback = playback;
        _lyricsService = lyricsService;
        _navigation = navigation;
        _ui = ui;
        _library = library;
        _refreshBus = refreshBus;
        _lyricsSettingsStore = lyricsSettingsStore;
        _playback.Changed += OnPlaybackChanged;
        _refreshBus.SongChanged += OnSongMetadataChanged;
        _lyricsSettingsStore.Changed += OnLyricsSettingsChanged;
        _ = LoadLyricsFilterAsync();
        Apply(_playback.Snapshot);
    }

    // ---- 歌词空行过滤（设置页「歌词规则 → 去掉空行」，默认开）----
    // 只在加载歌词 / 设置变更时过滤一次；每帧只改高亮，不做过滤。

    private async Task LoadLyricsFilterAsync()
    {
        try
        {
            LyricsSettings settings = await _lyricsSettingsStore.GetAsync().ConfigureAwait(true);
            ApplyLyricsFilter(settings);
        }
        catch
        {
            // 读不到设置就按默认（去空行）显示。
        }
    }

    private void OnLyricsSettingsChanged(object? sender, LyricsSettings settings)
        => _ui.Post(() => ApplyLyricsFilter(settings));

    /// <summary>过滤开关变化：重算展示歌词与行，立即按当前进度重投影。</summary>
    private void ApplyLyricsFilter(LyricsSettings settings)
    {
        bool remove = settings.Cleanup.RemoveEmptyLines;
        if (remove == _removeEmptyLines && _displayLyrics is not null) return;

        _removeEmptyLines = remove;
        _displayLyrics = FilterEmptyLines(_lyrics);
        _activeIndex = -2;
        _rows = BuildRows(_displayLyrics);
        Apply(_playback.Snapshot);
    }

    private LyricsDocument? FilterEmptyLines(LyricsDocument? lyrics) =>
        lyrics is null || !_removeEmptyLines ? lyrics : LyricsFilter.WithoutEmptyLines(lyrics);

    private static IReadOnlyList<LyricRow> BuildRows(LyricsDocument? lyrics) => lyrics is null
        ? Array.Empty<LyricRow>()
        : lyrics.Lines.Select(line => new LyricRow(line.StartMs, line.Text, line.Translation, false, line.Roma))
            .ToList();

    /// <summary>写回总线通知：当前曲目被写回就重读一次，只换展示的标题/歌手/封面。</summary>
    private void OnSongMetadataChanged(object? sender, SongRefreshEventArgs args)
        => _ui.Post(() =>
        {
            int currentId = _playback.Snapshot.CurrentSong?.Id ?? 0;
            if (currentId <= 0 || !args.Matches(currentId)) return;
            _ = ReloadCurrentSongAsync(currentId);
        });

    private async Task ReloadCurrentSongAsync(int songId)
    {
        try
        {
            Song? song = await _library.GetSongAsync(songId).ConfigureAwait(true);
            if (song is null || _playback.Snapshot.CurrentSong?.Id != songId) return;
            _refreshedSong = song;
            Apply(_playback.Snapshot);
        }
        catch
        {
            // 刷新失败不影响歌词页，下一条快照仍按旧对象展示。
        }
    }

    public Task RefreshAsync()
    {
        var song = _playback.Snapshot.CurrentSong;
        if (song is not null && song.Id != _lyricsSongId) _ = LoadLyricsAsync(song.Id);
        else Apply(_playback.Snapshot);
        return Task.CompletedTask;
    }

    private void OnPlaybackChanged(object? sender, PlaybackSnapshot snapshot)
        => _ui.Post(() => Apply(snapshot));

    private void Apply(PlaybackSnapshot snapshot)
    {
        var song = snapshot.CurrentSong;
        if (song is null)
        {
            _lastSongId = 0;
            _lyricsSongId = -1;
            _lyrics = null;
            _displayLyrics = null;
            _rows = Array.Empty<LyricRow>();
            _activeIndex = -2;
            _loading = false;
            State = FullLyricsUiState.Empty;
            return;
        }

        if (song.Id != _lastSongId)
        {
            _lastSongId = song.Id;
            if (song.Id != _lyricsSongId)
            {
                _lyricsSongId = song.Id;
                _lyrics = null;
                _displayLyrics = null;
                _rows = Array.Empty<LyricRow>();
                _activeIndex = -2;
                _loading = true;
                _ = LoadLyricsAsync(song.Id);
            }
        }

        // 写回总线重读到的行优先用于展示；切歌后自然失效。
        if (_refreshedSong is { } refreshed && refreshed.Id == song.Id) song = refreshed;
        else _refreshedSong = null;

        long positionMs = (long)(snapshot.PositionSeconds * 1000);
        int active = _displayLyrics is { Lines.Count: > 0 }
            ? LyricsState.FindLineIndex(_displayLyrics.Lines, positionMs)
            : -1;
        UpdateRowProgress(active, positionMs);

        double duration = snapshot.DurationSeconds > 0 ? snapshot.DurationSeconds : song.DurationSeconds;
        State = new FullLyricsUiState
        {
            HasSong = true,
            SongId = song.Id,
            Title = song.Title,
            Artist = song.Artist,
            CoverPath = song.CoverArtPath ?? song.RemoteCoverPath,
            IsPlaying = snapshot.IsPlaying,
            PositionSeconds = snapshot.PositionSeconds,
            DurationSeconds = duration,
            Lines = _rows,
            ActiveIndex = active,
            Message = BuildMessage(),
        };
    }

    private string? BuildMessage()
    {
        if (_loading) return "歌词加载中…";
        if (_displayLyrics is null || _displayLyrics.Lines.Count == 0) return "暂无歌词";
        return null;
    }

    private void UpdateRowProgress(int active, long positionMs)
    {
        if (_displayLyrics is null)
        {
            if (_activeIndex != -2) _activeIndex = -2;
            return;
        }

        if (active != _activeIndex)
        {
            if (_activeIndex >= 0 && _activeIndex < _rows.Count) _rows[_activeIndex].FillProgress = 0.0;
            _activeIndex = active;
        }

        for (int i = 0; i < _rows.Count; i++) _rows[i].IsActive = i == active;
        if (active >= 0 && active < _rows.Count)
        {
            double progress = LyricFillCalculator.ComputeFillProgress(
                _displayLyrics.Lines[active], active, _displayLyrics.Lines, positionMs);
            _rows[active].FillProgress = progress;
        }
    }

    private async Task LoadLyricsAsync(int songId)
    {
        var song = _playback.Snapshot.CurrentSong;
        if (song is null || song.Id != songId) return;
        LyricsDocument? lyrics = null;
        try
        {
            lyrics = await _lyricsService.GetLyricsAsync(song).ConfigureAwait(true);
        }
        catch
        {
            lyrics = null;
        }
        if (_lyricsSongId != songId) return;
        _lyrics = lyrics;
        _displayLyrics = FilterEmptyLines(lyrics);
        _loading = false;
        _activeIndex = -2;
        _rows = BuildRows(_displayLyrics);
        Apply(_playback.Snapshot);
    }

    public void SeekTo(double seconds) => _playback.SeekTo(seconds);

    [RelayCommand]
    private void TogglePlayPause() => _playback.TogglePlayPause();

    [RelayCommand]
    private void Close() => _navigation.GoBack();
}
