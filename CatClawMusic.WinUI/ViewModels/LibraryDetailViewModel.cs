using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Models;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CatClawMusic.WinUI.ViewModels;

public enum LibraryDetailTab
{
    Songs,
    Albums,
}

public sealed record LibraryDetailUiState
{
    public bool IsLoading { get; init; }
    public bool IsArtist { get; init; }
    public string Title { get; init; } = "";
    public string Subtitle { get; init; } = "";
    public string? CoverPath { get; init; }
    public int SongCount { get; init; }
    public int AlbumCount { get; init; }
    public IReadOnlyList<SongRow> Songs { get; init; } = Array.Empty<SongRow>();
    public IReadOnlyList<AlbumRow> Albums { get; init; } = Array.Empty<AlbumRow>();
    public IReadOnlyList<PlaylistRow> Playlists { get; init; } = Array.Empty<PlaylistRow>();
    public LibraryDetailTab Tab { get; init; } = LibraryDetailTab.Songs;
    public bool CanOpenArtist { get; init; }
    public string? Error { get; init; }
    public string? StatusMessage { get; init; }

    public static LibraryDetailUiState Empty => new();
}

/// <summary>
/// 专辑 / 艺人二级页共用 VM。导航参数只带 kind + id，页面打开时现读元数据与曲目；
/// 播放、收藏、加入歌单全部走 Core 接口。
/// </summary>
public sealed partial class LibraryDetailViewModel : ObservableObject
{
    private readonly ILibraryRepository _library;
    private readonly IPlaybackService _playback;
    private readonly INavigationService _navigation;
    private readonly IFavoriteRepository _favorites;
    private readonly IPlaylistRepository _playlists;

    private LibraryDetailTarget? _target;
    private IReadOnlyList<Song> _songs = Array.Empty<Song>();
    private IReadOnlyList<Album> _albums = Array.Empty<Album>();
    private IReadOnlyList<Playlist> _playlistEntities = Array.Empty<Playlist>();
    private HashSet<int> _favoriteIds = new();
    private bool _loading;

    private LibraryDetailUiState _state = LibraryDetailUiState.Empty;

    public LibraryDetailUiState State
    {
        get => _state;
        private set
        {
            _state = value;
            OnPropertyChanged();
        }
    }

    public LibraryDetailViewModel(
        ILibraryRepository library,
        IPlaybackService playback,
        INavigationService navigation,
        IFavoriteRepository favorites,
        IPlaylistRepository playlists)
    {
        _library = library;
        _playback = playback;
        _navigation = navigation;
        _favorites = favorites;
        _playlists = playlists;
    }

    public async Task LoadAsync(LibraryDetailTarget target)
    {
        if (_loading) return;
        _loading = true;
        _target = target;
        Update(s => s with
        {
            IsLoading = true,
            IsArtist = target.Kind == LibraryDetailKind.Artist,
            Error = null,
            StatusMessage = null,
            Tab = LibraryDetailTab.Songs,
        });

        try
        {
            var favoriteIdsTask = _favorites.GetFavoriteIdsAsync();
            var playlistsTask = _playlists.GetPlaylistsAsync();

            string title = "";
            string subtitle = "";
            string? cover = null;
            bool canOpenArtist = false;
            int songCount = 0;
            int albumCount = 0;

            if (target.Kind == LibraryDetailKind.Album)
            {
                var album = await _library.GetAlbumAsync(target.Id).ConfigureAwait(true);
                if (album is null)
                {
                    Update(s => s with { IsLoading = false, Error = "找不到这张专辑" });
                    return;
                }
                _songs = await _library.GetSongsByAlbumAsync(target.Id).ConfigureAwait(true);
                _albums = Array.Empty<Album>();
                title = string.IsNullOrWhiteSpace(album.Title) ? album.Name : album.Title;
                subtitle = BuildAlbumSubtitle(album.Artist, album.Year);
                cover = album.CoverArtPath ?? album.Cover ??
                        _songs.FirstOrDefault(song => song.CoverArtPath is not null)?.CoverArtPath;
                canOpenArtist = album.ArtistId > 0;
                songCount = _songs.Count;
            }
            else
            {
                var artist = await _library.GetArtistAsync(target.Id).ConfigureAwait(true);
                if (artist is null)
                {
                    Update(s => s with { IsLoading = false, Error = "找不到这位艺人" });
                    return;
                }
                _songs = await _library.GetSongsByArtistAsync(target.Id).ConfigureAwait(true);
                _albums = await _library.GetAlbumsByArtistAsync(target.Id).ConfigureAwait(true);
                title = artist.Name;
                subtitle = BuildArtistSubtitle(_songs.Count, _albums.Count, artist.Region, artist.Description);
                cover = artist.Cover ??
                        _songs.FirstOrDefault(song => song.CoverArtPath is not null)?.CoverArtPath;
                songCount = _songs.Count;
                albumCount = _albums.Count;
            }

            _favoriteIds = new HashSet<int>(await favoriteIdsTask.ConfigureAwait(true));
            _playlistEntities = await playlistsTask.ConfigureAwait(true);

            Update(s => s with
            {
                IsLoading = false,
                Title = title,
                Subtitle = subtitle,
                CoverPath = cover,
                SongCount = songCount,
                AlbumCount = albumCount,
                CanOpenArtist = canOpenArtist,
                Playlists = MapPlaylists(_playlistEntities),
                Songs = ToRows(_songs),
                Albums = ToAlbumRows(_albums),
                Error = null,
            });
        }
        catch (Exception ex)
        {
            Update(s => s with { IsLoading = false, Error = ex.Message });
        }
        finally
        {
            _loading = false;
        }
    }

    public void ShowTab(LibraryDetailTab tab) => Update(s => s with { Tab = tab });

    public void PlaySong(SongRow row)
    {
        int index = _songs.ToList().FindIndex(song => song.Id == row.Id);
        if (index < 0) return;
        _ = PlayAsync(_songs, index);
    }

    [RelayCommand]
    private async Task PlayAll()
    {
        if (_songs.Count == 0) return;
        await PlayAsync(_songs, 0).ConfigureAwait(true);
    }

    public void OpenAlbum(AlbumRow row)
        => _navigation.Navigate(AppRoute.AlbumDetail, new LibraryDetailTarget(LibraryDetailKind.Album, row.Id));

    public async Task OpenCurrentArtistAsync()
    {
        if (_target?.Kind != LibraryDetailKind.Album) return;
        var album = await _library.GetAlbumAsync(_target.Id).ConfigureAwait(true);
        if (album is null || album.ArtistId <= 0) return;
        _navigation.Navigate(AppRoute.ArtistDetail, new LibraryDetailTarget(LibraryDetailKind.Artist, album.ArtistId));
    }

    public async Task ToggleFavoriteAsync(int songId)
    {
        if (songId <= 0) return;
        try
        {
            await _favorites.ToggleAsync(songId).ConfigureAwait(true);
            _favoriteIds = new HashSet<int>(await _favorites.GetFavoriteIdsAsync().ConfigureAwait(true));
            Update(s => s with { Songs = ToRows(_songs) });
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
                StatusMessage = $"已加入「{name}」",
                Error = null,
            });
        }
        catch (Exception ex)
        {
            Update(s => s with { Error = ex.Message, StatusMessage = null });
        }
    }

    public async Task AddAllToPlaylistAsync(int playlistId)
    {
        if (playlistId <= 0 || _songs.Count == 0) return;
        try
        {
            foreach (var song in _songs)
                await _playlists.AddSongAsync(playlistId, song.Id).ConfigureAwait(true);
            _playlistEntities = await _playlists.GetPlaylistsAsync().ConfigureAwait(true);
            string name = _playlistEntities.FirstOrDefault(p => p.Id == playlistId)?.Name ?? "歌单";
            Update(s => s with
            {
                Playlists = MapPlaylists(_playlistEntities),
                StatusMessage = $"已把 {_songs.Count} 首加入「{name}」",
                Error = null,
            });
        }
        catch (Exception ex)
        {
            Update(s => s with { Error = ex.Message, StatusMessage = null });
        }
    }

    [RelayCommand]
    private void GoBack() => _navigation.GoBack();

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

    private IReadOnlyList<SongRow> ToRows(IEnumerable<Song> songs) => songs.Select(song => new SongRow(
        song.Id,
        song.Title,
        song.Artist,
        song.Album,
        song.DurationSeconds,
        song.CoverArtPath ?? song.RemoteCoverPath,
        _favoriteIds.Contains(song.Id))).ToList();

    private static IReadOnlyList<AlbumRow> ToAlbumRows(IEnumerable<Album> albums) => albums.Select(album =>
        new AlbumRow(
            album.Id,
            string.IsNullOrWhiteSpace(album.Title) ? album.Name : album.Title,
            string.IsNullOrWhiteSpace(album.Artist) ? null : album.Artist,
            album.SongCount,
            album.Year,
            album.CoverArtPath ?? album.Cover)).ToList();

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

    private static string BuildAlbumSubtitle(string artist, int year)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(artist)) parts.Add(artist);
        if (year > 0) parts.Add(year.ToString());
        return string.Join(" · ", parts);
    }

    private static string BuildArtistSubtitle(int songs, int albums, string? region, string? description)
    {
        var parts = new List<string> { $"{songs} 首歌曲", $"{albums} 张专辑" };
        if (!string.IsNullOrWhiteSpace(region)) parts.Add(region);
        if (!string.IsNullOrWhiteSpace(description)) parts.Add(description);
        return string.Join(" · ", parts);
    }

    private void Update(Func<LibraryDetailUiState, LibraryDetailUiState> mutate) => State = mutate(State);
}
