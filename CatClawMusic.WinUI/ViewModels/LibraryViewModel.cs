using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Library;
using CatClawMusic.Core.Models;
using CatClawMusic.Core.Settings;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CatClawMusic.WinUI.ViewModels;

/// <summary>音乐库 hub「音质分布」的一段（Android LibraryInsightRules 的 UI 投影）。</summary>
public sealed record QualitySliceRow(string Label, int Count, double Percent, string SizeText)
{
    public string CountText => $"{Count} 首";
}

public sealed record LibraryUiState
{
    public bool IsLoading { get; init; }
    public int SongCount { get; init; }
    public int TotalSongCount { get; init; }
    public int VisibleSongCount => Songs.Count;
    public int FavoriteCount { get; init; }
    public int RecentCount { get; init; }
    public IReadOnlyList<SongRow> Songs { get; init; } = Array.Empty<SongRow>();
    public IReadOnlyList<SongRow> FavoriteSongs { get; init; } = Array.Empty<SongRow>();
    public IReadOnlyList<SongRow> RecentSongs { get; init; } = Array.Empty<SongRow>();
    public IReadOnlyList<AlbumRow> Albums { get; init; } = Array.Empty<AlbumRow>();
    public IReadOnlyList<ArtistRow> Artists { get; init; } = Array.Empty<ArtistRow>();
    public IReadOnlyList<PlaylistRow> Playlists { get; init; } = Array.Empty<PlaylistRow>();
    public LibraryTab Tab { get; init; } = LibraryTab.Songs;
    public string Query { get; init; } = "";
    public SongSortKey SortKey { get; init; } = SongSortKey.Title;
    public bool SortDescending { get; init; }
    public string? Error { get; init; }
    public string? StatusMessage { get; init; }
    public bool IsScanning { get; init; }
    public double TotalHours { get; init; }

    /// <summary>音质分布（Android LibraryInsightRules.QualityInsight 的 UI 投影）。</summary>
    public IReadOnlyList<QualitySliceRow> QualitySlices { get; init; } = Array.Empty<QualitySliceRow>();

    /// <summary>本地曲库总占用（按音质分档，Android SizeBuckets 的合计）。</summary>
    public string LibrarySizeText { get; init; } = "0 B";

    public int ArtistCount => Artists.Count;
    public int AlbumCount => Albums.Count;
    public string SongCountText => SongCount.ToString("N0");
    public string ArtistCountText => ArtistCount.ToString("N0");
    public string AlbumCountText => AlbumCount.ToString("N0");
    public string FavoriteCountText => FavoriteCount.ToString("N0");
    public string RecentCountText => RecentCount.ToString("N0");
    public string HoursText => TotalHours.ToString("0.0");
    public string ScanText => IsScanning ? "正在扫描…" : "扫描音乐";

    public static LibraryUiState Empty => new();
}

/// <summary>
/// 音乐库页 VM。只依赖 Core 的仓储/播放接口；列表投影成 SongRow 等纯展示记录，
/// 不把 Core.Song 直接交给 XAML。
/// </summary>
public partial class LibraryViewModel : ObservableObject
{
    private const int RecentLimit = 50;

    private readonly ILibraryRepository _library;
    private readonly IPlaybackService _playback;
    private readonly INavigationService _navigation;
    private readonly IFavoriteRepository _favorites;
    private readonly IHistoryRepository _history;
    private readonly IPlaylistRepository _playlists;
    private readonly IMusicScanService _scanner;
    private readonly ISettingsStore _settings;

    private IReadOnlyList<Song> _allSongs = Array.Empty<Song>();
    private IReadOnlyList<Song> _favoriteSongs = Array.Empty<Song>();
    private IReadOnlyList<Song> _recentSongs = Array.Empty<Song>();
    private IReadOnlyList<Playlist> _playlistEntities = Array.Empty<Playlist>();
    private IReadOnlyList<AlbumRow> _albumRows = Array.Empty<AlbumRow>();
    private IReadOnlyList<ArtistRow> _artistRows = Array.Empty<ArtistRow>();
    private HashSet<int> _favoriteIds = new();
    private readonly Dictionary<int, Song> _songById = new();
    private bool _refreshing;

    private LibraryUiState _state = LibraryUiState.Empty;

    public LibraryUiState State
    {
        get => _state;
        private set
        {
            _state = value;
            OnPropertyChanged();
        }
    }

    public void OpenList(LibraryTab tab) => _navigation.Navigate(AppRoute.LibraryList, tab);
    public void OpenStats() => _navigation.Navigate(AppRoute.Statistics);
    public void OpenRemote() => _navigation.Navigate(AppRoute.Remote);
    public void OpenNetease() => _navigation.Navigate(AppRoute.Online);
    public void OpenDownloads() => _navigation.Navigate(AppRoute.Downloads);
    public void OpenBatch() => _navigation.Navigate(AppRoute.Batch);

    public LibraryViewModel(
        ILibraryRepository library,
        IPlaybackService playback,
        INavigationService navigation,
        IFavoriteRepository favorites,
        IHistoryRepository history,
        IPlaylistRepository playlists,
        IMusicScanService scanner,
        ISettingsStore settings)
    {
        _library = library;
        _playback = playback;
        _navigation = navigation;
        _favorites = favorites;
        _history = history;
        _playlists = playlists;
        _scanner = scanner;
        _settings = settings;
    }

    /// <summary>每次导航到本页都重读，扫描/收藏变化无需手动刷新。</summary>
    public async Task RefreshAsync()
    {
        if (_refreshing) return;
        _refreshing = true;
        Update(s => s with { IsLoading = true, Error = null, StatusMessage = null });
        try
        {
            var songsTask = _library.GetSongsAsync();
            var albumsTask = _library.GetAlbumsAsync();
            var artistsTask = _library.GetArtistsAsync();
            var countTask = _library.GetSongCountAsync();
            var favoriteIdsTask = _favorites.GetFavoriteIdsAsync();
            var favoriteSongsTask = _favorites.GetFavoritesAsync();
            var recentTask = _history.GetRecentAsync(RecentLimit);
            var playlistsTask = _playlists.GetPlaylistsAsync();
            await Task.WhenAll(songsTask, albumsTask, artistsTask, countTask,
                favoriteIdsTask, favoriteSongsTask, recentTask, playlistsTask).ConfigureAwait(true);

            _allSongs = await songsTask.ConfigureAwait(true);
            _favoriteIds = new HashSet<int>(await favoriteIdsTask.ConfigureAwait(true));
            _favoriteSongs = await favoriteSongsTask.ConfigureAwait(true);
            _recentSongs = await recentTask.ConfigureAwait(true);
            _playlistEntities = await playlistsTask.ConfigureAwait(true);

            int count = await countTask.ConfigureAwait(true);
            var albums = await albumsTask.ConfigureAwait(true);
            var artists = await artistsTask.ConfigureAwait(true);

            _songById.Clear();
            foreach (var song in _allSongs) _songById[song.Id] = song;

            var albumRows = albums.Select(a => new AlbumRow(
                a.Id,
                string.IsNullOrWhiteSpace(a.Title) ? a.Name : a.Title,
                string.IsNullOrWhiteSpace(a.Artist) ? null : a.Artist,
                a.SongCount,
                a.Year,
                a.CoverArtPath ?? a.Cover)).ToList();

            var artistRows = artists.Select(a => new ArtistRow(
                a.Id,
                a.Name,
                a.SongCount,
                a.Cover)).ToList();
            _albumRows = albumRows;
            _artistRows = artistRows;

            (IReadOnlyList<QualitySliceRow> qualitySlices, string librarySizeText) =
                BuildQualityInsight(_allSongs);

            Update(s => s with
            {
                IsLoading = false,
                Error = null,
                SongCount = count,
                TotalSongCount = _allSongs.Count,
                Albums = albumRows,
                Artists = artistRows,
                Playlists = MapPlaylists(_playlistEntities),
                FavoriteCount = _favoriteSongs.Count,
                RecentCount = _recentSongs.Count,
                TotalHours = _allSongs.Sum(song => song.DurationSeconds) / 3600.0,
                QualitySlices = qualitySlices,
                LibrarySizeText = librarySizeText,
            });
            ApplyView();
        }
        catch (Exception ex)
        {
            Update(s => s with { IsLoading = false, Error = ex.Message });
        }
        finally
        {
            _refreshing = false;
        }
    }

    public void ShowTab(LibraryTab tab) => Update(s => s with { Tab = tab });

    public void SetQuery(string query)
    {
        Update(s => s with { Query = query });
        ApplyView();
    }

    /// <summary>排序菜单的 Tag：Title/Artist/Album/Duration/DateAdded；重复点同档翻方向。</summary>
    public void SetSortTag(string tag)
    {
        SongSortKey key = tag switch
        {
            "Artist" => SongSortKey.Artist,
            "Album" => SongSortKey.Album,
            "Duration" => SongSortKey.Duration,
            "DateAdded" => SongSortKey.DateAdded,
            _ => SongSortKey.Title,
        };
        bool descending = key == State.SortKey ? !State.SortDescending : key.DefaultDescending();
        Update(s => s with { SortKey = key, SortDescending = descending });
        ApplyView();
    }

    public void PlaySong(SongRow row)
    {
        var visible = CurrentVisibleRows();
        int index = visible.ToList().FindIndex(item => item.Id == row.Id);
        if (index < 0)
        {
            PlaySongById(row.Id);
            return;
        }

        var ordered = new List<Song>(visible.Count);
        foreach (var item in visible)
        {
            if (_songById.TryGetValue(item.Id, out var song)) ordered.Add(song);
        }
        if (ordered.Count == 0) return;
        _ = PlayAsync(ordered, index);
    }

    /// <summary>按曲库里的 canonical 顺序点播任意一首，供发现页/最近添加卡使用。</summary>
    public void PlaySongById(int songId)
    {
        int index = _allSongs.ToList().FindIndex(song => song.Id == songId);
        if (index >= 0) _ = PlayAsync(_allSongs, index);
    }

    /// <summary>发现页「随便听听」：打乱整个曲库后从第一首开始。</summary>
    public void ShuffleAll()
    {
        if (_allSongs.Count == 0) return;
        var shuffled = _allSongs.OrderBy(_ => Random.Shared.Next()).ToList();
        _ = PlayAsync(shuffled, 0);
    }

    /// <summary>Android 资料库工具组的「扫描音乐」，扫描目录沿用设置里保存的目录。</summary>
    public async Task ScanAsync()
    {
        if (State.IsScanning) return;
        AppSettings settings = await _settings.LoadAsync().ConfigureAwait(true);
        if (settings.ScanFolders.Count == 0)
        {
            _navigation.Navigate(AppRoute.Settings);
            return;
        }

        Update(state => state with { IsScanning = true, Error = null, StatusMessage = "正在扫描…" });
        try
        {
            var progress = new Progress<ScanProgress>(value =>
                Update(state => state with
                {
                    StatusMessage = value.Total > 0
                        ? $"正在扫描 {value.Scanned}/{value.Total}"
                        : "正在扫描…",
                }));
            ScanResult result = await _scanner.ScanAsync(settings.ScanFolders, progress).ConfigureAwait(true);
            Update(state => state with
            {
                IsScanning = false,
                StatusMessage = $"扫描完成：{result.Scanned} 首，新增 {result.Inserted}，更新 {result.Updated}，移除 {result.Removed}",
            });
            await RefreshAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            Update(state => state with { IsScanning = false, Error = ex.Message, StatusMessage = "扫描失败" });
        }
    }

    public void OpenAlbum(AlbumRow row)
        => _navigation.Navigate(AppRoute.AlbumDetail, new LibraryDetailTarget(LibraryDetailKind.Album, row.Id));

    public void OpenArtist(ArtistRow row)
        => _navigation.Navigate(AppRoute.ArtistDetail, new LibraryDetailTarget(LibraryDetailKind.Artist, row.Id));

    public void OpenPlaylist(PlaylistRow row)
        => _navigation.Navigate(AppRoute.PlaylistDetail, row.Id);

    public void OpenPlaylists() => _navigation.Navigate(AppRoute.Playlists);

    public async Task ToggleFavoriteAsync(int songId)
    {
        if (songId <= 0) return;
        try
        {
            await _favorites.ToggleAsync(songId).ConfigureAwait(true);
            _favoriteIds = new HashSet<int>(await _favorites.GetFavoriteIdsAsync().ConfigureAwait(true));
            _favoriteSongs = await _favorites.GetFavoritesAsync().ConfigureAwait(true);
            Update(s => s with { FavoriteCount = _favoriteSongs.Count, Error = null });
            ApplyView();
        }
        catch (Exception ex)
        {
            Update(s => s with { Error = ex.Message });
        }
    }

    public async Task AddSongToPlaylistAsync(int songId, int playlistId)
    {
        if (songId <= 0 || playlistId <= 0) return;
        try
        {
            await _playlists.AddSongAsync(playlistId, songId).ConfigureAwait(true);
            _playlistEntities = await _playlists.GetPlaylistsAsync().ConfigureAwait(true);
            string name = _playlistEntities.FirstOrDefault(p => p.Id == playlistId)?.Name ?? "歌单";
            Update(s => s with
            {
                Playlists = MapPlaylists(_playlistEntities),
                Error = null,
                StatusMessage = $"已加入「{name}」",
            });
        }
        catch (Exception ex)
        {
            Update(s => s with { Error = ex.Message, StatusMessage = null });
        }
    }

    [RelayCommand]
    private async Task Refresh() => await RefreshAsync();

    private async Task PlayAsync(IReadOnlyList<Song> songs, int index)
    {
        try
        {
            await _playback.PlayAsync(songs, index).ConfigureAwait(true);
            _navigation.Navigate(AppRoute.NowPlaying);
        }
        catch (Exception ex)
        {
            Update(s => s with { Error = ex.Message });
        }
    }

    private IReadOnlyList<SongRow> CurrentVisibleRows() => State.Tab switch
    {
        LibraryTab.Favorites => State.FavoriteSongs,
        LibraryTab.Recent => State.RecentSongs,
        _ => State.Songs,
    };

    private void ApplyView()
    {
        var ordered = SongListRules.FilterAndSortSongs(
            _allSongs,
            State.SortKey,
            State.Query,
            State.SortDescending,
            song => new SongSortFields(
                song.Title,
                song.Artist,
                song.Album,
                song.DurationSeconds,
                song.DateAdded,
                song.Id));

        Update(s => s with
        {
            Songs = ToRows(ordered),
            FavoriteSongs = ToRows(FilterOnly(_favoriteSongs, State.Query)),
            RecentSongs = ToRows(FilterOnly(_recentSongs, State.Query)),
            Albums = FilterAlbums(_albumRows, State.Query),
            Artists = FilterArtists(_artistRows, State.Query),
            FavoriteCount = _favoriteSongs.Count,
            RecentCount = _recentSongs.Count,
        });
    }

    private static IReadOnlyList<AlbumRow> FilterAlbums(IReadOnlyList<AlbumRow> albums, string query)
    {
        string q = query.Trim();
        if (q.Length == 0) return albums;
        return albums.Where(album =>
            album.Title.Contains(q, StringComparison.OrdinalIgnoreCase) ||
            (album.Artist?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false)).ToList();
    }

    private static IReadOnlyList<ArtistRow> FilterArtists(IReadOnlyList<ArtistRow> artists, string query)
    {
        string q = query.Trim();
        return q.Length == 0
            ? artists
            : artists.Where(artist => artist.Name.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    private IReadOnlyList<SongRow> ToRows(IEnumerable<Song> songs) => songs.Select(song => new SongRow(
        song.Id,
        song.Title,
        song.Artist,
        song.Album,
        song.DurationSeconds,
        song.CoverArtPath ?? song.RemoteCoverPath,
        _favoriteIds.Contains(song.Id))).ToList();

    /// <summary>收藏/最近保持数据源顺序（收藏时间 / 最近播放），只应用关键词过滤。</summary>
    private static IReadOnlyList<Song> FilterOnly(IReadOnlyList<Song> songs, string query)
    {
        string q = query.Trim();
        if (q.Length == 0) return songs;
        return songs.Where(song =>
            song.Title.Contains(q, StringComparison.OrdinalIgnoreCase) ||
            song.Artist.Contains(q, StringComparison.OrdinalIgnoreCase) ||
            song.Album.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    private static IReadOnlyList<PlaylistRow> MapPlaylists(IReadOnlyList<Playlist> playlists) =>
        playlists.Select(playlist =>
        {
            string initial = playlist.Name.Trim();
            return new PlaylistRow(
                playlist.Id,
                playlist.Name,
                playlist.SongCount,
                playlist.IsSystem,
                initial.Length > 0 ? initial[..1] : "歌",
                playlist.UpdatedAt);
        }).ToList();

    /// <summary>
    /// 音乐库 hub「音质分布」：Android LibraryInsightRules 的 QualityInsight + SizeBuckets
    /// 在内存里合成一张卡片（一次读回的四列就够用，不额外查库）。
    /// </summary>
    private static (IReadOnlyList<QualitySliceRow> Slices, string SizeText) BuildQualityInsight(
        IReadOnlyList<Song> songs)
    {
        List<SongStat> stats = songs
            .Select(song => new SongStat(song.FilePath, song.FileSizeBytes, song.BitrateKbps, song.Artist))
            .ToList();
        IReadOnlyList<LibraryInsightRules.QualityCount> quality = LibraryInsightRules.QualityInsight(stats);
        Dictionary<QualityBucket, long> sizes = LibraryInsightRules.SizeBuckets(stats)
            .ToDictionary(bucket => bucket.Bucket, bucket => bucket.Bytes);
        int total = stats.Count;
        List<QualitySliceRow> rows = quality.Select(item => new QualitySliceRow(
            QualityLabel(item.Bucket),
            item.Count,
            total == 0 ? 0 : (double)item.Count / total,
            FormatSize(sizes.TryGetValue(item.Bucket, out long bytes) ? bytes : 0))).ToList();
        long totalBytes = stats.Sum(stat => stat.FileSize);
        return (rows, FormatSize(totalBytes));
    }

    private static string QualityLabel(QualityBucket bucket) => bucket switch
    {
        QualityBucket.Kbps320 => "320k+ / 无损",
        QualityBucket.Kbps256 => "256k",
        QualityBucket.Kbps192 => "192k",
        QualityBucket.Kbps128 => "128k",
        QualityBucket.Other => "其他码率",
        _ => "未知",
    };

    private static string FormatSize(long bytes) => bytes switch
    {
        >= 1024L * 1024 * 1024 => $"{bytes / (1024.0 * 1024 * 1024):0.0} GB",
        >= 1024L * 1024 => $"{bytes / (1024.0 * 1024):0.0} MB",
        >= 1024 => $"{bytes / 1024.0:0} KB",
        _ => $"{bytes} B",
    };

    private void Update(Func<LibraryUiState, LibraryUiState> mutate) => State = mutate(State);
}
