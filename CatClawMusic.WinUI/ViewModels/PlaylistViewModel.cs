using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Models;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CatClawMusic.WinUI.ViewModels;

public sealed record PlaylistUiState
{
    public bool IsLoading { get; init; }
    public IReadOnlyList<PlaylistRow> Playlists { get; init; } = Array.Empty<PlaylistRow>();
    public int Count { get; init; }
    public string? Error { get; init; }
    public string? StatusMessage { get; init; }

    public static PlaylistUiState Empty => new();
}

/// <summary>「我的歌单」列表页：集合的读取、新建、改名、删除与打开详情。</summary>
public sealed partial class PlaylistViewModel : ObservableObject
{
    private readonly IPlaylistRepository _playlists;
    private readonly INavigationService _navigation;

    private PlaylistUiState _state = PlaylistUiState.Empty;

    public PlaylistUiState State
    {
        get => _state;
        private set
        {
            _state = value;
            OnPropertyChanged();
        }
    }

    public PlaylistViewModel(IPlaylistRepository playlists, INavigationService navigation)
    {
        _playlists = playlists;
        _navigation = navigation;
    }

    public async Task RefreshAsync()
    {
        Update(s => s with { IsLoading = true, Error = null });
        try
        {
            var playlists = await _playlists.GetPlaylistsAsync().ConfigureAwait(true);
            Update(s => s with
            {
                IsLoading = false,
                Playlists = Map(playlists),
                Count = playlists.Count,
                Error = null,
            });
        }
        catch (Exception ex)
        {
            Update(s => s with { IsLoading = false, Error = ex.Message });
        }
    }

    public async Task<bool> CreateAsync(string name)
    {
        string trimmed = name.Trim();
        if (trimmed.Length == 0)
        {
            Update(s => s with { Error = "歌单名不能为空" });
            return false;
        }
        if (State.Playlists.Any(p => p.Name.Equals(trimmed, StringComparison.OrdinalIgnoreCase)))
        {
            Update(s => s with { Error = "已经有同名歌单了" });
            return false;
        }

        try
        {
            await _playlists.CreateAsync(trimmed).ConfigureAwait(true);
            await RefreshAsync().ConfigureAwait(true);
            Update(s => s with { StatusMessage = $"已创建「{trimmed}」", Error = null });
            return true;
        }
        catch (Exception ex)
        {
            Update(s => s with { Error = ex.Message });
            return false;
        }
    }

    public async Task<bool> RenameAsync(int playlistId, string name)
    {
        string trimmed = name.Trim();
        if (trimmed.Length == 0)
        {
            Update(s => s with { Error = "歌单名不能为空" });
            return false;
        }
        if (State.Playlists.Any(p => p.Id != playlistId &&
            p.Name.Equals(trimmed, StringComparison.OrdinalIgnoreCase)))
        {
            Update(s => s with { Error = "已经有同名歌单了" });
            return false;
        }

        try
        {
            bool renamed = await _playlists.RenameAsync(playlistId, trimmed).ConfigureAwait(true);
            if (renamed)
            {
                await RefreshAsync().ConfigureAwait(true);
                Update(s => s with { StatusMessage = "歌单已改名", Error = null });
            }
            return renamed;
        }
        catch (Exception ex)
        {
            Update(s => s with { Error = ex.Message });
            return false;
        }
    }

    public async Task DeleteAsync(int playlistId)
    {
        try
        {
            bool deleted = await _playlists.DeleteAsync(playlistId).ConfigureAwait(true);
            if (deleted)
            {
                await RefreshAsync().ConfigureAwait(true);
                Update(s => s with { StatusMessage = "歌单已删除", Error = null });
            }
        }
        catch (Exception ex)
        {
            Update(s => s with { Error = ex.Message });
        }
    }

    public void OpenPlaylist(PlaylistRow row)
        => _navigation.Navigate(AppRoute.PlaylistDetail, row.Id);

    [RelayCommand]
    private async Task Refresh() => await RefreshAsync();

    [RelayCommand]
    private void OpenFavorites() => _navigation.Navigate(AppRoute.LibraryList, LibraryTab.Favorites);

    [RelayCommand]
    private void OpenRecent() => _navigation.Navigate(AppRoute.LibraryList, LibraryTab.Recent);

    [RelayCommand]
    private void OpenOnline() => _navigation.Navigate(AppRoute.Online);

    [RelayCommand]
    private void OpenSongs() => _navigation.Navigate(AppRoute.LibraryList, LibraryTab.Songs);

    private static IReadOnlyList<PlaylistRow> Map(IReadOnlyList<Playlist> playlists) =>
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

    private void Update(Func<PlaylistUiState, PlaylistUiState> mutate) => State = mutate(State);
}
