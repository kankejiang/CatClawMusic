using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Models;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CatClawMusic.WinUI.ViewModels;

public sealed record PlaylistDetailUiState
{
    public bool IsLoading { get; init; }
    public int PlaylistId { get; init; }
    public string Title { get; init; } = "";
    public string Initial { get; init; } = "歌";
    public int SongCount { get; init; }
    public IReadOnlyList<SongRow> Songs { get; init; } = Array.Empty<SongRow>();
    public string? Error { get; init; }
    public string? StatusMessage { get; init; }

    public static PlaylistDetailUiState Empty => new();
}

/// <summary>自定义歌单详情：按 Position 顺序展示，支持点播、播放全部、移除与收藏。</summary>
public sealed partial class PlaylistDetailViewModel : ObservableObject
{
    private readonly IPlaylistRepository _playlists;
    private readonly IPlaybackService _playback;
    private readonly INavigationService _navigation;
    private readonly IFavoriteRepository _favorites;

    private IReadOnlyList<Song> _songs = Array.Empty<Song>();
    private HashSet<int> _favoriteIds = new();
    private int _playlistId;
    private string _title = "";

    private PlaylistDetailUiState _state = PlaylistDetailUiState.Empty;

    public PlaylistDetailUiState State
    {
        get => _state;
        private set
        {
            _state = value;
            OnPropertyChanged();
        }
    }

    public PlaylistDetailViewModel(
        IPlaylistRepository playlists,
        IPlaybackService playback,
        INavigationService navigation,
        IFavoriteRepository favorites)
    {
        _playlists = playlists;
        _playback = playback;
        _navigation = navigation;
        _favorites = favorites;
    }

    public async Task LoadAsync(int playlistId)
    {
        _playlistId = playlistId;
        Update(s => s with { IsLoading = true, Error = null, StatusMessage = null });
        try
        {
            var playlist = await _playlists.GetPlaylistAsync(playlistId).ConfigureAwait(true);
            if (playlist is null)
            {
                Update(s => s with { IsLoading = false, Error = "找不到这个歌单" });
                return;
            }

            var songsTask = _playlists.GetSongsAsync(playlistId);
            var favoriteIdsTask = _favorites.GetFavoriteIdsAsync();
            await Task.WhenAll(songsTask, favoriteIdsTask).ConfigureAwait(true);

            _songs = await songsTask.ConfigureAwait(true);
            _favoriteIds = new HashSet<int>(await favoriteIdsTask.ConfigureAwait(true));
            _title = playlist.Name;
            string initial = playlist.Name.Trim();

            Update(s => s with
            {
                IsLoading = false,
                PlaylistId = playlistId,
                Title = playlist.Name,
                Initial = initial.Length > 0 ? initial[..1] : "歌",
                SongCount = _songs.Count,
                Songs = ToRows(_songs),
                Error = null,
            });
        }
        catch (Exception ex)
        {
            Update(s => s with { IsLoading = false, Error = ex.Message });
        }
    }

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

    public async Task RemoveSongAsync(int songId)
    {
        if (_playlistId <= 0 || songId <= 0) return;
        try
        {
            await _playlists.RemoveSongAsync(_playlistId, songId).ConfigureAwait(true);
            await LoadAsync(_playlistId).ConfigureAwait(true);
            Update(s => s with { StatusMessage = "已从歌单移除" });
        }
        catch (Exception ex)
        {
            Update(s => s with { Error = ex.Message });
        }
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

    private void Update(Func<PlaylistDetailUiState, PlaylistDetailUiState> mutate) => State = mutate(State);
}
