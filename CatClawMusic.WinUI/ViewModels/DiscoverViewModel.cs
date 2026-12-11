using System.Collections.ObjectModel;
using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Models;
using CatClawMusic.Core.Netease;
using CatClawMusic.Core.Settings;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CatClawMusic.WinUI.ViewModels;

/// <summary>全局搜索里的在线歌单行（来自网易云，点击跳到在线音乐页并打开歌单）。</summary>
public sealed record OnlineSearchPlaylistRow(string Id, string Name, int SongCount, long PlayCount)
{
    public string Subtitle => $"{SongCount} 首 · 播放 {FormatPlayCount(PlayCount)}";

    private static string FormatPlayCount(long count) => count switch
    {
        >= 100_000_000 => $"{count / 100_000_000.0:0.#} 亿",
        >= 10_000 => $"{count / 10_000.0:0.#} 万",
        _ => count.ToString(),
    };
}

/// <summary>全局搜索里的在线结果行（来自网易云，点击直接在线播放）。</summary>
public sealed record OnlineSearchRow(string Id, string Title, string Artist, string Album, int DurationSeconds)
{
    public string Subtitle => string.IsNullOrWhiteSpace(Album) ? Artist : $"{Artist} · {Album}";
    public string DurationText => $"{Math.Max(0, DurationSeconds) / 60}:{Math.Max(0, DurationSeconds) % 60:00}";
}

/// <summary>
/// 发现页 VM：对齐 Android SearchScreen / DiscoverScreens 的横屏舞台。
/// 数据全部来自已移植的 LibraryViewModel，不复制曲库逻辑。
/// </summary>
public sealed partial class DiscoverViewModel : ObservableObject
{
    private readonly LibraryViewModel _library;
    private readonly INavigationService _navigation;
    private readonly ISettingsStore _settingsStore;
    private readonly IUiDispatcher _ui;
    private readonly INeteaseService _netease;
    private readonly IPlaybackService _playback;

    private SongRow? _hero;
    private IReadOnlyList<SongRow> _recommendations = Array.Empty<SongRow>();
    private IReadOnlyList<AlbumRow> _albums = Array.Empty<AlbumRow>();
    private IReadOnlyList<ArtistRow> _artists = Array.Empty<ArtistRow>();
    private bool _searchOpen;
    private string _query = "";
    private int _railTab;

    public DiscoverViewModel(
        LibraryViewModel library,
        INavigationService navigation,
        ISettingsStore settingsStore,
        IUiDispatcher ui,
        INeteaseService netease,
        IPlaybackService playback)
    {
        _library = library;
        _navigation = navigation;
        _settingsStore = settingsStore;
        _ui = ui;
        _netease = netease;
        _playback = playback;
        _ = LoadSearchHistoryAsync();
    }

    public SongRow? Hero
    {
        get => _hero;
        private set
        {
            if (ReferenceEquals(_hero, value)) return;
            _hero = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasHero));
        }
    }

    public bool HasHero => _hero is not null;
    public IReadOnlyList<SongRow> Recommendations => _recommendations;
    public IReadOnlyList<AlbumRow> Albums => _albums;
    public IReadOnlyList<ArtistRow> Artists => _artists;
    public ObservableCollection<SongRow> SearchResults { get; } = new();
    public ObservableCollection<AlbumRow> SearchAlbums { get; } = new();
    public ObservableCollection<ArtistRow> SearchArtists { get; } = new();

    /// <summary>在线（网易云）歌曲搜索结果；离线/失败时为空并给状态提示。</summary>
    public ObservableCollection<OnlineSearchRow> SearchOnline { get; } = new();

    /// <summary>在线歌单搜索结果（点击跳到在线音乐页打开）。</summary>
    public ObservableCollection<OnlineSearchPlaylistRow> SearchOnlinePlaylists { get; } = new();

    private bool _hasSearchOnlinePlaylists;
    public bool HasSearchOnlinePlaylists
    {
        get => _hasSearchOnlinePlaylists;
        private set
        {
            if (_hasSearchOnlinePlaylists == value) return;
            _hasSearchOnlinePlaylists = value;
            OnPropertyChanged();
        }
    }

    private CancellationTokenSource? _onlineSearchCts;
    private bool _hasSearchOnline;
    private bool _searchOnlineLoading;
    private string _searchOnlineStatus = "";

    public bool HasSearchOnline
    {
        get => _hasSearchOnline;
        private set
        {
            if (_hasSearchOnline == value) return;
            _hasSearchOnline = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ShowSearchOnline));
        }
    }

    public bool SearchOnlineLoading
    {
        get => _searchOnlineLoading;
        private set
        {
            if (_searchOnlineLoading == value) return;
            _searchOnlineLoading = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ShowSearchOnline));
        }
    }

    public string SearchOnlineStatus
    {
        get => _searchOnlineStatus;
        private set
        {
            if (_searchOnlineStatus == value) return;
            _searchOnlineStatus = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ShowSearchOnline));
        }
    }

    /// <summary>查询非空且（有结果/正在搜/有状态）时展示在线区。</summary>
    public bool ShowSearchOnline =>
        _query.Trim().Length > 0 && (_hasSearchOnline || _hasSearchOnlinePlaylists || _searchOnlineLoading || _searchOnlineStatus.Length > 0);

    /// <summary>搜索历史（最近在前，持久化在 settings.json）。</summary>
    public ObservableCollection<string> SearchHistory { get; } = new();

    private bool _hasSearchHistory;
    public bool HasSearchHistory
    {
        get => _hasSearchHistory;
        private set
        {
            if (_hasSearchHistory == value) return;
            _hasSearchHistory = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ShowSearchHistory));
        }
    }

    /// <summary>搜索框为空、且历史非空时展示历史；对齐 Android SearchScreen 的历史区。</summary>
    public bool ShowSearchHistory => _hasSearchHistory && _searchOpen && _query.Trim().Length == 0;

    private bool _hasSearchAlbums;
    public bool HasSearchAlbums
    {
        get => _hasSearchAlbums;
        private set
        {
            if (_hasSearchAlbums == value) return;
            _hasSearchAlbums = value;
            OnPropertyChanged();
        }
    }

    private bool _hasSearchArtists;
    public bool HasSearchArtists
    {
        get => _hasSearchArtists;
        private set
        {
            if (_hasSearchArtists == value) return;
            _hasSearchArtists = value;
            OnPropertyChanged();
        }
    }

    public string Greeting
    {
        get
        {
            int hour = DateTime.Now.Hour;
            return hour switch
            {
                < 6 => "夜深了，听点安静的歌",
                < 12 => "早上好，今天想听点什么",
                < 18 => "下午好，来一首提提神",
                _ => "晚上好，慢慢听到睡前",
            };
        }
    }

    public bool SearchOpen
    {
        get => _searchOpen;
        private set
        {
            if (_searchOpen == value) return;
            _searchOpen = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(BrowseVisible));
        }
    }

    public bool BrowseVisible => !_searchOpen;
    public string Query
    {
        get => _query;
        private set
        {
            if (_query == value) return;
            _query = value;
            OnPropertyChanged();
        }
    }

    public int RailTab
    {
        get => _railTab;
        private set
        {
            int clamped = Math.Clamp(value, 0, 2);
            if (_railTab == clamped) return;
            _railTab = clamped;
            OnPropertyChanged();
            OnPropertyChanged(nameof(SongsTabActive));
            OnPropertyChanged(nameof(AlbumsTabActive));
            OnPropertyChanged(nameof(ArtistsTabActive));
            OnPropertyChanged(nameof(ShowSongs));
            OnPropertyChanged(nameof(ShowAlbums));
            OnPropertyChanged(nameof(ShowArtists));
        }
    }

    public bool SongsTabActive => _railTab == 0;
    public bool AlbumsTabActive => _railTab == 1;
    public bool ArtistsTabActive => _railTab == 2;
    public bool ShowSongs => _railTab == 0;
    public bool ShowAlbums => _railTab == 1;
    public bool ShowArtists => _railTab == 2;

    public async Task RefreshAsync()
    {
        await _library.RefreshAsync();
        Rebuild();
    }

    private void Rebuild()
    {
        LibraryUiState state = _library.State;
        Hero = state.RecentSongs.FirstOrDefault()
              ?? state.FavoriteSongs.FirstOrDefault()
              ?? state.Songs.FirstOrDefault();

        var combined = new List<SongRow>();
        combined.AddRange(state.RecentSongs.Take(4));
        combined.AddRange(state.FavoriteSongs.Take(4));
        combined.AddRange(state.Songs.Take(10));
        _recommendations = combined
            .GroupBy(song => song.Id)
            .Select(group => group.First())
            .Take(12)
            .ToList();
        _albums = state.Albums.Take(12).ToList();
        _artists = state.Artists.Take(12).ToList();

        OnPropertyChanged(nameof(Recommendations));
        OnPropertyChanged(nameof(Albums));
        OnPropertyChanged(nameof(Artists));
        UpdateSearch();
    }

    public void SetQuery(string query)
    {
        Query = query ?? "";
        UpdateSearch();
    }

    private void UpdateSearch()
    {
        SearchResults.Clear();
        SearchAlbums.Clear();
        SearchArtists.Clear();
        HasSearchAlbums = false;
        HasSearchArtists = false;

        string q = Query.Trim();
        if (q.Length == 0)
        {
            ResetOnlineSearch();
            return;
        }

        foreach (SongRow row in _library.State.Songs
                     .Where(song => song.Title.Contains(q, StringComparison.OrdinalIgnoreCase)
                                    || song.Artist.Contains(q, StringComparison.OrdinalIgnoreCase)
                                    || song.Album.Contains(q, StringComparison.OrdinalIgnoreCase))
                     .Take(80))
        {
            SearchResults.Add(row);
        }

        // 对齐 Android SearchScreen：歌手 / 专辑也一起搜（点击直接进详情页）
        foreach (AlbumRow album in _library.State.Albums
                     .Where(album => album.Title.Contains(q, StringComparison.OrdinalIgnoreCase)
                                     || (album.Artist?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false))
                     .Take(24))
        {
            SearchAlbums.Add(album);
        }
        foreach (ArtistRow artist in _library.State.Artists
                     .Where(artist => artist.Name.Contains(q, StringComparison.OrdinalIgnoreCase))
                     .Take(24))
        {
            SearchArtists.Add(artist);
        }

        HasSearchAlbums = SearchAlbums.Count > 0;
        HasSearchArtists = SearchArtists.Count > 0;
        StartOnlineSearch(q);
    }

    /// <summary>取消并清空在线搜索（查询为空/关闭搜索时）。</summary>
    private void ResetOnlineSearch()
    {
        _onlineSearchCts?.Cancel();
        _onlineSearchCts?.Dispose();
        _onlineSearchCts = null;
        SearchOnline.Clear();
        HasSearchOnline = false;
        SearchOnlineLoading = false;
        SearchOnlineStatus = "";
    }

    /// <summary>本地结果立即出，在线结果防抖后异步补进（对齐 Android SearchScreen 的在线来源）。</summary>
    private void StartOnlineSearch(string query)
    {
        _onlineSearchCts?.Cancel();
        _onlineSearchCts?.Dispose();
        var cts = new CancellationTokenSource(TimeSpan.FromSeconds(9));
        _onlineSearchCts = cts;

        SearchOnline.Clear();
        HasSearchOnline = false;
        SearchOnlineLoading = true;
        SearchOnlineStatus = "正在搜索在线音乐…";
        _ = SearchOnlineAsync(query, cts.Token);
    }

    private async Task SearchOnlineAsync(string query, CancellationToken ct)
    {
        try
        {
            await Task.Delay(450, ct).ConfigureAwait(true);

            IReadOnlyList<OnlineTrack>? tracks =
                await _netease.SearchSongsAsync(query, 1, 10, ct).ConfigureAwait(true);
            if (ct.IsCancellationRequested) return;

            SearchOnline.Clear();
            foreach (OnlineTrack track in tracks ?? Array.Empty<OnlineTrack>())
            {
                SearchOnline.Add(new OnlineSearchRow(
                    track.Id, track.Title, track.Artist, track.Album, track.DurationSeconds));
            }

            HasSearchOnline = SearchOnline.Count > 0;

            try
            {
                IReadOnlyList<OnlinePlaylist>? playlists =
                    await _netease.SearchPlaylistsAsync(query, 6, ct).ConfigureAwait(true);
                if (!ct.IsCancellationRequested)
                {
                    SearchOnlinePlaylists.Clear();
                    foreach (OnlinePlaylist playlist in playlists ?? Array.Empty<OnlinePlaylist>())
                    {
                        SearchOnlinePlaylists.Add(new OnlineSearchPlaylistRow(
                            playlist.Id, playlist.Name, playlist.SongCount, playlist.PlayCount));
                    }
                    HasSearchOnlinePlaylists = SearchOnlinePlaylists.Count > 0;
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                // 歌单搜索失败不影响歌曲结果。
                SearchOnlinePlaylists.Clear();
                HasSearchOnlinePlaylists = false;
            }

            SearchOnlineStatus = HasSearchOnline || HasSearchOnlinePlaylists
                ? "来自网易云 · 点击直接播放"
                : "没有在线结果";
            SearchOnlineLoading = false;
        }
        catch (OperationCanceledException)
        {
            // 新查询已接管，保留新状态。
        }
        catch (Exception ex)
        {
            if (ct.IsCancellationRequested) return;
            SearchOnlineStatus = "在线搜索失败：" + ex.Message;
            SearchOnlineLoading = false;
        }
    }

    /// <summary>点击在线歌单：跳到在线音乐页并让那边打开歌单。</summary>
    public void OpenOnlinePlaylist(OnlineSearchPlaylistRow? row)
    {
        if (row is null) return;
        _navigation.Navigate(AppRoute.Online, row.Id);
    }

    /// <summary>点击在线结果：解析流地址 → 映射成在线 Song（负数 id / netease: 前缀）→ 播放。</summary>
    public async Task PlayOnlineAsync(OnlineSearchRow? row)
    {
        if (row is null) return;
        try
        {
            SearchOnlineStatus = $"正在解析《{row.Title}》…";
            string streamUrl = await _netease.ResolveStreamAsync(row.Id).ConfigureAwait(true);
            string? lyricsPath = await _netease.GetLyricsFileAsync(row.Id).ConfigureAwait(true);
            var track = new OnlineTrack(
                row.Id, row.Title, row.Artist, row.Album, row.DurationSeconds, null, false, false);
            Song song = OnlineSongMap.ToSong(track, streamUrl, lyricsPath);
            await _playback.PlayAsync(new[] { song }, 0).ConfigureAwait(true);
            SearchOnlineStatus = "正在播放：" + row.Title;
        }
        catch (Exception ex)
        {
            SearchOnlineStatus = "在线播放失败：" + ex.Message;
        }
    }

    [RelayCommand]
    private void ToggleSearch()    {
        SearchOpen = !SearchOpen;
        if (!SearchOpen) SetQuery("");
    }

    [RelayCommand]
    private void CloseSearch()
    {
        SearchOpen = false;
        SetQuery("");
    }

    [RelayCommand]
    private void PlayHero() => _library.PlaySongById(Hero?.Id ?? 0);

    [RelayCommand]
    private void Shuffle() => _library.ShuffleAll();

    [RelayCommand]
    private void ShowSongsTab() => RailTab = 0;

    [RelayCommand]
    private void ShowAlbumsTab() => RailTab = 1;

    [RelayCommand]
    private void ShowArtistsTab() => RailTab = 2;

    [RelayCommand]
    private void PlaySong(SongRow? row)
    {
        if (row is not null) _library.PlaySongById(row.Id);
    }

    [RelayCommand]
    private void OpenAssistant() => _navigation.Navigate(AppRoute.Assistant);

    [RelayCommand]
    private void OpenStats() => _navigation.Navigate(AppRoute.Statistics);

    [RelayCommand]
    private void OpenFavorites() => _navigation.Navigate(AppRoute.LibraryList, LibraryTab.Favorites);

    [RelayCommand]
    private void OpenSongs() => _navigation.Navigate(AppRoute.LibraryList, LibraryTab.Songs);

    [RelayCommand]
    private void OpenAlbums() => _navigation.Navigate(AppRoute.LibraryList, LibraryTab.Albums);

    [RelayCommand]
    private void OpenArtists() => _navigation.Navigate(AppRoute.LibraryList, LibraryTab.Artists);

    [RelayCommand]
    private void OpenAlbum(AlbumRow? row)
    {
        if (row is not null) _navigation.Navigate(AppRoute.AlbumDetail,
            new LibraryDetailTarget(LibraryDetailKind.Album, row.Id));
    }

    [RelayCommand]
    private void OpenArtist(ArtistRow? row)
    {
        if (row is not null) _navigation.Navigate(AppRoute.ArtistDetail,
            new LibraryDetailTarget(LibraryDetailKind.Artist, row.Id));
    }

    private async Task LoadSearchHistoryAsync()
    {
        try
        {
            AppSettings settings = await _settingsStore.LoadAsync().ConfigureAwait(false);
            IReadOnlyList<string> history = SearchHistoryRules.Sanitize(settings.SearchHistory);
            _ui.Post(() =>
            {
                SearchHistory.Clear();
                foreach (string item in history) SearchHistory.Add(item);
                HasSearchHistory = SearchHistory.Count > 0;
            });
        }
        catch
        {
            // 历史读不出来不影响搜索本身
        }
    }

    /// <summary>记录一次有效搜索（点击结果或关闭搜索时调用），并落盘。</summary>
    public void RememberSearch(string? query)
    {
        string normalized = SearchHistoryRules.Normalize(query);
        if (normalized.Length == 0) return;

        IReadOnlyList<string> updated = SearchHistoryRules.Add(SearchHistory.ToArray(), normalized);
        SearchHistory.Clear();
        foreach (string item in updated) SearchHistory.Add(item);
        HasSearchHistory = SearchHistory.Count > 0;
        _ = PersistSearchHistoryAsync(updated);
    }

    [RelayCommand]
    private void ClearSearchHistory()
    {
        SearchHistory.Clear();
        HasSearchHistory = false;
        _ = PersistSearchHistoryAsync(Array.Empty<string>());
    }

    [RelayCommand]
    private void UseSearchHistory(string? item) => SetQuery(item ?? "");

    private async Task PersistSearchHistoryAsync(IReadOnlyList<string> history)
    {
        try
        {
            AppSettings settings = await _settingsStore.LoadAsync().ConfigureAwait(false);
            await _settingsStore.SaveAsync(settings with { SearchHistory = history }).ConfigureAwait(false);
        }
        catch
        {
            // 历史持久化失败只影响下次启动，不影响当前搜索
        }
    }
}
