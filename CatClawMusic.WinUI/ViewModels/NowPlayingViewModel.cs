using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Lyrics;
using CatClawMusic.Core.Models;
using CatClawMusic.Core.Playback;
using CatClawMusic.Core.Settings;
using CatClawMusic.WinUI.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LyricsDocument = CatClawMusic.Core.Lyrics.Lyrics;

namespace CatClawMusic.WinUI.ViewModels;

public sealed record NowPlayingUiState
{
    public bool HasSong { get; init; }
    public int SongId { get; init; }
    public string Title { get; init; } = "";
    public string Artist { get; init; } = "";
    public string Album { get; init; } = "";
    /// <summary>Android songMenuSubtitle(artist, album)：缺一段就少一段，不留「·」断口。</summary>
    public string MenuSubtitle
    {
        get
        {
            if (string.IsNullOrWhiteSpace(Artist)) return Album;
            if (string.IsNullOrWhiteSpace(Album)) return Artist;
            return $"{Artist} · {Album}";
        }
    }
    public string? CoverPath { get; init; }
    public bool IsPlaying { get; init; }
    public bool IsFavorite { get; init; }
    public bool IsOnlineSong { get; init; }
    public int ArtistId { get; init; }
    public int AlbumId { get; init; }
    public double PositionSeconds { get; init; }
    public double DurationSeconds { get; init; }
    public PlayMode Mode { get; init; } = PlayMode.ListRepeat;
    public SleepTimerRules.State SleepTimer { get; init; } = new();
    public bool DesktopLyricsVisible { get; init; }
    public IReadOnlyList<SpectrumBar> SpectrumBars { get; init; } = Array.Empty<SpectrumBar>();
    public IReadOnlyList<LyricRow> Lyrics { get; init; } = Array.Empty<LyricRow>();
    public bool LyricsLoading { get; init; }
    public string? LyricsMessage { get; init; }
    public string? Diagnostics { get; init; }
    public int QueueCount { get; init; }

    public static NowPlayingUiState Empty => new();
}

/// <summary>
/// 正在播放 VM：播放器快照 + 歌词预览。所有更新经 IUiDispatcher 回到 UI 线程，
/// 不在 VM 里引用任何 WinUI/Win2D 类型。
/// </summary>
public sealed partial class NowPlayingViewModel : ObservableObject
{
    private readonly IPlaybackService _playback;
    private readonly ILyricsService _lyricsService;
    private readonly IPlaybackHistoryRecorder _recorder;
    private readonly INavigationService _navigation;
    private readonly IFavoriteRepository _favorites;
    private readonly IPlaylistRepository _playlists;
    private readonly INeteaseService _netease;
    private readonly IDesktopLyricsService _desktopLyrics;
    private readonly ISettingsStore _settings;
    private readonly IUiDispatcher _ui;
    private readonly ILibraryRepository _library;
    private readonly IMusicLibraryRefreshService _refreshBus;
    private readonly ILyricsSettingsStore _lyricsSettingsStore;
    private readonly ListenCounter _listenCounter = new();

    /// <summary>写回总线重读到的曲目行：id 与快照一致时覆盖展示（不替换播放队列）。</summary>
    private Song? _refreshedSong;

    /// <summary>是否对歌词去空行（来自设置，默认开）。</summary>
    private bool _removeEmptyLines = true;

    /// <summary>过滤后的展示歌词；<see cref="_lyrics"/> 始终保存原始行。</summary>
    private LyricsDocument? _displayLyrics;

    private LyricsDocument? _lyrics;
    private int _lyricsSongId = -1;
    private bool _lyricsLoading;
    private int _activeLyricIndex = -2;
    private IReadOnlyList<LyricRow> _lyricRows = Array.Empty<LyricRow>();
    private int _lastSongId;
    private HashSet<int> _favoriteIds = new();
    private int _favoriteSongId = -1;
    private HashSet<string> _neteaseLikedIds = new(StringComparer.Ordinal);
    private bool _neteaseLikesLoaded;
    private bool _desktopLyricsVisible;

    private NowPlayingUiState _state = NowPlayingUiState.Empty;

    public NowPlayingUiState State
    {
        get => _state;
        private set
        {
            _state = value;
            OnPropertyChanged();
        }
    }

    /// <summary>歌曲信息弹窗用的只读快照；不把播放服务暴露给 View。</summary>
    public Song? CurrentSong => _refreshedSong is { } refreshed
                                && refreshed.Id == _playback.Snapshot.CurrentSong?.Id
        ? refreshed
        : _playback.Snapshot.CurrentSong;

    /// <summary>
    /// Android PlayingViewModel 的 queueSongs/historySongs 由播放页直接持有；
    /// 这里复用队列页同一个 QueueViewModel，View 只通过本 VM 访问队列弹层。
    /// </summary>
    public IQueueViewModel Queue { get; }

    public NowPlayingViewModel(
        IPlaybackService playback,
        ILyricsService lyricsService,
        IPlaybackHistoryRecorder recorder,
        INavigationService navigation,
        IFavoriteRepository favorites,
        IPlaylistRepository playlists,
        INeteaseService netease,
        IDesktopLyricsService desktopLyrics,
        ISettingsStore settings,
        IUiDispatcher ui,
        IQueueViewModel queue,
        ILibraryRepository library,
        IMusicLibraryRefreshService refreshBus,
        ILyricsSettingsStore lyricsSettingsStore)
    {
        _playback = playback;
        _lyricsService = lyricsService;
        _recorder = recorder;
        _navigation = navigation;
        _favorites = favorites;
        _playlists = playlists;
        _netease = netease;
        _desktopLyrics = desktopLyrics;
        _settings = settings;
        _ui = ui;
        Queue = queue;
        _library = library;
        _refreshBus = refreshBus;
        _lyricsSettingsStore = lyricsSettingsStore;
        _desktopLyricsVisible = desktopLyrics.IsVisible;
        _playback.Changed += OnPlaybackChanged;
        _refreshBus.SongChanged += OnSongMetadataChanged;
        _lyricsSettingsStore.Changed += OnLyricsSettingsChanged;
        _ = LoadLyricsFilterAsync();
        Apply(_playback.Snapshot);
    }

    // ---- 歌词空行过滤（设置页「歌词规则 → 去掉空行」，默认开）----
    // 只在加载歌词 / 设置变更时过滤一次，之后每帧只移动高亮，不做过滤。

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

    /// <summary>过滤开关变化：重算展示用歌词、清掉旧行并立即按当前进度重投影。</summary>
    private void ApplyLyricsFilter(LyricsSettings settings)
    {
        bool remove = settings.Cleanup.RemoveEmptyLines;
        if (remove == _removeEmptyLines && _displayLyrics is not null) return;

        _removeEmptyLines = remove;
        _displayLyrics = FilterEmptyLines(_lyrics);
        _lyricRows = Array.Empty<LyricRow>();
        _activeLyricIndex = -2;
        Apply(_playback.Snapshot);
    }

    private LyricsDocument? FilterEmptyLines(LyricsDocument? lyrics) =>
        lyrics is null || !_removeEmptyLines ? lyrics : LyricsFilter.WithoutEmptyLines(lyrics);

    /// <summary>
    /// 写回总线通知：当前曲目被写回（id 匹配，或通知方说「当前曲目」）就重读一次库里的行。
    /// 只刷新展示用的元数据，不动播放队列、不打断播放。
    /// </summary>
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
            // 期间可能又切歌了：不是同一首就丢弃这次结果。
            if (song is null || _playback.Snapshot.CurrentSong?.Id != songId) return;
            _refreshedSong = song;
            Apply(_playback.Snapshot);
        }
        catch
        {
            // 刷新失败不影响播放页，下一条快照仍按快照里的旧对象展示。
        }
    }

    private void OnPlaybackChanged(object? sender, PlaybackSnapshot snapshot)
        => _ui.Post(() => Apply(snapshot));

    private void Apply(PlaybackSnapshot snapshot)
    {
        var song = snapshot.CurrentSong;
        if (song is null)
        {
            _activeLyricIndex = -2;
            _lyricRows = Array.Empty<LyricRow>();
            State = NowPlayingUiState.Empty;
            _lastSongId = 0;
            _favoriteSongId = -1;
            return;
        }

        if (song.Id != _lastSongId)
        {
            _lastSongId = song.Id;
        }

        // 写回总线重读到的行优先用于展示（id 必须与快照一致）；切歌后自然失效。
        if (_refreshedSong is { } refreshed && refreshed.Id == song.Id) song = refreshed;
        else _refreshedSong = null;

        if (song.Id != _favoriteSongId)
        {
            _favoriteSongId = song.Id;
            _ = LoadFavoriteAsync(song);
        }

        _desktopLyricsVisible = _desktopLyrics.IsVisible;

        if (song.Id != _lyricsSongId)
        {
            _lyricsSongId = song.Id;
            _lyrics = null;
            _displayLyrics = null;
            _lyricsLoading = true;
            _activeLyricIndex = -2;
            _lyricRows = Array.Empty<LyricRow>();
            _ = LoadLyricsAsync(song.Id);
        }

        long positionMs = (long)(snapshot.PositionSeconds * 1000);
        int? listened = _listenCounter.OnPublish(song.Id, snapshot.IsPlaying);
        if (listened is int id) _ = RecordHistoryAsync(id);
        _recorder.Sample(song.Id, positionMs, snapshot.IsPlaying);

        RebuildLyricRows(positionMs);

        double duration = snapshot.DurationSeconds > 0
            ? snapshot.DurationSeconds
            : song.DurationSeconds;

        State = new NowPlayingUiState
        {
            HasSong = true,
            SongId = song.Id,
            Title = song.Title,
            Artist = song.Artist,
            Album = song.Album,
            CoverPath = song.CoverArtPath ?? song.RemoteCoverPath,
            IsPlaying = snapshot.IsPlaying,
            IsFavorite = IsFavoriteOf(song),
            IsOnlineSong = IsNeteaseSong(song),
            ArtistId = song.ArtistId,
            AlbumId = song.AlbumId,
            PositionSeconds = snapshot.PositionSeconds,
            DurationSeconds = duration,
            Mode = snapshot.Mode,
            SleepTimer = snapshot.SleepTimer,
            DesktopLyricsVisible = _desktopLyricsVisible,
            SpectrumBars = snapshot.Spectrum.Select(v => new SpectrumBar(Math.Max(1, v * 54))).ToList(),
            Lyrics = _lyricRows,
            LyricsLoading = _lyricsLoading,
            LyricsMessage = BuildLyricsMessage(),
            Diagnostics = snapshot.Diagnostics,
            QueueCount = snapshot.Queue.Count,
        };
    }

    private string? BuildLyricsMessage()
    {
        if (_lyricsLoading) return "歌词加载中…";
        if (_displayLyrics is null) return "暂无歌词";
        if (_displayLyrics.Lines.Count == 0) return "暂无歌词";
        return null;
    }

    private void RebuildLyricRows(long positionMs)
    {
        var lyrics = _displayLyrics;
        if (lyrics is null || lyrics.Lines.Count == 0)
        {
            if (_lyricRows.Count > 0) _lyricRows = Array.Empty<LyricRow>();
            _activeLyricIndex = -2;
            return;
        }

        int active = LyricsState.FindLineIndex(lyrics.Lines, positionMs);

        // 歌词对象没变时只移动高亮，不整批重建列表，避免滚动位置随每句歌词跳变。
        if (_lyricRows.Count == lyrics.Lines.Count)
        {
            if (active == _activeLyricIndex)
            {
                UpdateActiveLyricProgress(lyrics, positionMs, active);
                return;
            }

            _activeLyricIndex = active;
            UpdateActiveLyricRows(lyrics, positionMs, active);
            return;
        }

        _activeLyricIndex = active;
        var rows = new List<LyricRow>(lyrics.Lines.Count);
        for (int i = 0; i < lyrics.Lines.Count; i++)
        {
            var line = lyrics.Lines[i];
            // 空行已在加载/设置变更时按 LyricsFilter 去掉了，这里直接投影，不再做空格占位。
            int distance = active < 0 ? i + 1 : Math.Abs(i - active);
            var row = new LyricRow(line.StartMs, line.Text, line.Translation, i == active, line.Roma, distance);
            row.FillProgress = i == active && active >= 0
                ? LyricFillCalculator.ComputeFillProgress(line, i, lyrics.Lines, positionMs)
                : 0.0;
            rows.Add(row);
        }
        _lyricRows = rows;
    }

    /// <summary>当前行变化时只改每行的高亮/距离，不重建集合，让列表自己保持滚动位置。</summary>
    private void UpdateActiveLyricRows(LyricsDocument lyrics, long positionMs, int active)
    {
        for (int i = 0; i < _lyricRows.Count; i++)
        {
            var row = _lyricRows[i];
            row.Distance = active < 0 ? i + 1 : Math.Abs(i - active);
            bool isActive = i == active;
            if (row.IsActive != isActive) row.IsActive = isActive;
            if (isActive && active >= 0)
            {
                var line = lyrics.Lines[active];
                row.FillProgress = LyricFillCalculator.ComputeFillProgress(line, active, lyrics.Lines, positionMs);
            }
            else if (row.FillProgress != 0.0)
            {
                row.FillProgress = 0.0;
            }
        }
    }

    /// <summary>位置每 tick 变化时只改当前行的填充比例，列表本身不重建。</summary>
    private void UpdateActiveLyricProgress(LyricsDocument lyrics, long positionMs, int active)
    {
        if (active < 0 || active >= _lyricRows.Count) return;
        var row = _lyricRows[active];
        if (!row.IsActive) return;
        var line = lyrics.Lines[active];
        row.FillProgress = LyricFillCalculator.ComputeFillProgress(line, active, lyrics.Lines, positionMs);
    }

    private async Task LoadLyricsAsync(int songId)
    {
        Song? song = _playback.Snapshot.CurrentSong;
        if (song is null || song.Id != songId) return;
        try
        {
            var lyrics = await _lyricsService.GetLyricsAsync(song).ConfigureAwait(true);
            if (_lyricsSongId != songId) return;
            _lyrics = lyrics;
            _displayLyrics = FilterEmptyLines(lyrics);
        }
        catch
        {
            _lyrics = null;
            _displayLyrics = null;
        }
        finally
        {
            if (_lyricsSongId == songId) _lyricsLoading = false;
        }
        Apply(_playback.Snapshot);
    }

    private async Task RecordHistoryAsync(int songId)
    {
        try
        {
            await _recorder.RecordAsync(songId).ConfigureAwait(false);
        }
        catch
        {
            // 历史失败不能影响播放
        }
    }

    private static bool IsNeteaseSong(Song song) =>
        song.RemoteId?.StartsWith("netease:", StringComparison.Ordinal) == true;

    private static string? NeteaseTrackId(Song song) =>
        IsNeteaseSong(song) ? song.RemoteId!["netease:".Length..] : null;

    private bool IsFavoriteOf(Song song)
    {
        string? trackId = NeteaseTrackId(song);
        return trackId is not null
            ? _neteaseLikedIds.Contains(trackId)
            : _favoriteIds.Contains(song.Id);
    }

    private async Task LoadFavoriteAsync(Song song)
    {
        try
        {
            string? trackId = NeteaseTrackId(song);
            if (trackId is not null)
            {
                // 在线曲红心只镜像网易云「我喜欢的音乐」，绝不写本地 Favorites。
                if (!_neteaseLikesLoaded)
                {
                    var liked = await _netease.GetLikedSongsAsync().ConfigureAwait(true);
                    _neteaseLikedIds = new HashSet<string>(liked.Select(t => t.Id), StringComparer.Ordinal);
                    _neteaseLikesLoaded = true;
                }
                if (_favoriteSongId != song.Id) return;
                UpdateFavoriteState();
                return;
            }

            var ids = await _favorites.GetFavoriteIdsAsync().ConfigureAwait(true);
            if (_favoriteSongId != song.Id) return;
            _favoriteIds = new HashSet<int>(ids);
            UpdateFavoriteState();
        }
        catch
        {
            // 收藏读取失败不影响播放
        }
    }

    /// <summary>Android PlayingViewModel.setPlayingSurfaceVisible：可见 16ms、离开 250ms。</summary>
    public void SetSurfaceVisible(bool visible) => _playback.SetSurfaceVisible(visible);

    public async Task RefreshFavoriteAsync()
    {
        if (!_state.HasSong) return;
        var song = _playback.Snapshot.CurrentSong;
        if (song is null) return;
        await LoadFavoriteAsync(song).ConfigureAwait(true);
    }

    private void UpdateFavoriteState()
    {
        if (!_state.HasSong) return;
        var song = _playback.Snapshot.CurrentSong;
        if (song is null) return;
        bool favorite = IsFavoriteOf(song);
        if (_state.IsFavorite == favorite) return;
        State = _state with { IsFavorite = favorite };
    }

    [RelayCommand]
    private async Task ToggleFavorite()
    {
        if (!_state.HasSong) return;
        var song = _playback.Snapshot.CurrentSong;
        if (song is null) return;

        try
        {
            string? trackId = NeteaseTrackId(song);
            if (trackId is not null)
            {
                bool next = !_neteaseLikedIds.Contains(trackId);
                var result = await _netease.LikeSongAsync(trackId, next).ConfigureAwait(true);
                if (!result.Ok) return;
                if (next) _neteaseLikedIds.Add(trackId);
                else _neteaseLikedIds.Remove(trackId);
                _neteaseLikesLoaded = true;
            }
            else
            {
                await _favorites.ToggleAsync(song.Id).ConfigureAwait(true);
                _favoriteIds = new HashSet<int>(await _favorites.GetFavoriteIdsAsync().ConfigureAwait(true));
            }
            UpdateFavoriteState();
        }
        catch
        {
            // 收藏写失败不回滚播放状态
        }
    }

    [RelayCommand]
    private void Collapse() => _navigation.Navigate(AppRoute.Discover);

    [RelayCommand]
    private void TogglePlayPause() => _playback.TogglePlayPause();

    [RelayCommand]
    private void Next() => _playback.Next();

    [RelayCommand]
    private void Previous() => _playback.Previous();

    [RelayCommand]
    private void CycleMode() => _playback.CycleMode();

    [RelayCommand]
    private void OpenQueue() => _navigation.Navigate(AppRoute.Queue);

    [RelayCommand]
    private void OpenFullLyrics() => _navigation.Navigate(AppRoute.FullLyrics);

    [RelayCommand]
    private void OpenSoundEffects() => _navigation.Navigate(AppRoute.Settings, "equalizer");

    public void StartSleepTimer(int minutes, bool stopAfterSong, bool fadeOut)
        => _playback.StartSleepTimer(minutes, stopAfterSong, fadeOut);

    public void CancelSleepTimer() => _playback.CancelSleepTimer();

    public void ToggleDesktopLyrics()
    {
        bool next = !_desktopLyrics.IsVisible;
        _desktopLyrics.SetEnabled(next);
        _desktopLyricsVisible = next;
        State = _state with { DesktopLyricsVisible = next };
        _ = SaveDesktopLyricsAsync(next);
    }

    private async Task SaveDesktopLyricsAsync(bool enabled)
    {
        try
        {
            var settings = await _settings.LoadAsync().ConfigureAwait(true);
            await _settings.SaveAsync(settings with { DesktopLyricsEnabled = enabled }).ConfigureAwait(true);
        }
        catch
        {
            // 设置落盘失败不影响本次显示
        }
    }

    public bool OpenSongDetail()
    {
        if (_state.SongId <= 0) return false;
        _navigation.Navigate(AppRoute.SongDetail, _state.SongId);
        return true;
    }
    public bool OpenArtist()
    {
        if (_state.ArtistId <= 0) return false;
        _navigation.Navigate(AppRoute.ArtistDetail, new LibraryDetailTarget(LibraryDetailKind.Artist, _state.ArtistId));
        return true;
    }

    public bool OpenAlbum()
    {
        if (_state.AlbumId <= 0) return false;
        _navigation.Navigate(AppRoute.AlbumDetail, new LibraryDetailTarget(LibraryDetailKind.Album, _state.AlbumId));
        return true;
    }

    public Task<IReadOnlyList<Playlist>> GetPlaylistsAsync() => _playlists.GetPlaylistsAsync();

    public async Task<int> GetPlaylistCountAsync()
    {
        try
        {
            return (await _playlists.GetPlaylistsAsync().ConfigureAwait(true)).Count;
        }
        catch
        {
            return 0;
        }
    }

    public async Task<bool> AddToPlaylistAsync(int playlistId)
    {
        if (!_state.HasSong || _state.IsOnlineSong) return false;
        try
        {
            await _playlists.AddSongAsync(playlistId, _state.SongId).ConfigureAwait(true);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public void SeekTo(double seconds) => _playback.SeekTo(seconds);
}
