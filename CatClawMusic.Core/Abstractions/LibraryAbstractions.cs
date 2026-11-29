using CatClawMusic.Core.Models;
using LyricsDocument = CatClawMusic.Core.Lyrics.Lyrics;

namespace CatClawMusic.Core.Abstractions;

/// <summary>曲库读取入口。实现放 Data 层；ViewModel 只见接口。</summary>
public interface ILibraryRepository
{
    Task<IReadOnlyList<Song>> GetSongsAsync(CancellationToken ct = default);
    Task<IReadOnlyList<Album>> GetAlbumsAsync(CancellationToken ct = default);
    Task<IReadOnlyList<Artist>> GetArtistsAsync(CancellationToken ct = default);
    Task<Album?> GetAlbumAsync(int id, CancellationToken ct = default);
    Task<Artist?> GetArtistAsync(int id, CancellationToken ct = default);
    Task<IReadOnlyList<Album>> GetAlbumsByArtistAsync(int artistId, CancellationToken ct = default);
    Task<Song?> GetSongAsync(int id, CancellationToken ct = default);
    Task<IReadOnlyList<Song>> GetSongsByAlbumAsync(int albumId, CancellationToken ct = default);
    Task<IReadOnlyList<Song>> GetSongsByArtistAsync(int artistId, CancellationToken ct = default);
    Task<IReadOnlyList<Song>> SearchAsync(string query, CancellationToken ct = default);
    Task<int> GetSongCountAsync(CancellationToken ct = default);
}

public interface IFavoriteRepository
{
    Task<IReadOnlySet<int>> GetFavoriteIdsAsync(CancellationToken ct = default);
    Task<IReadOnlyList<Song>> GetFavoritesAsync(CancellationToken ct = default);
    Task ToggleAsync(int songId, CancellationToken ct = default);
}

public interface IHistoryRepository
{
    Task<IReadOnlyList<Song>> GetRecentAsync(int limit, CancellationToken ct = default);
    Task RecordAsync(int songId, CancellationToken ct = default);
}

public interface IPlaylistRepository
{
    Task<IReadOnlyList<Playlist>> GetPlaylistsAsync(CancellationToken ct = default);
    Task<Playlist?> GetPlaylistAsync(int id, CancellationToken ct = default);
    Task<int> CreateAsync(string name, CancellationToken ct = default);
    Task<bool> RenameAsync(int id, string name, CancellationToken ct = default);
    Task<bool> DeleteAsync(int id, CancellationToken ct = default);
    Task AddSongAsync(int playlistId, int songId, CancellationToken ct = default);
    Task RemoveSongAsync(int playlistId, int songId, CancellationToken ct = default);
    Task<IReadOnlyList<Song>> GetSongsAsync(int playlistId, CancellationToken ct = default);
}

public interface IMusicScanService
{
    Task<ScanResult> ScanAsync(IReadOnlyList<string> folders, IProgress<ScanProgress>? progress = null,
        CancellationToken ct = default);
}

public interface ILyricsService
{
    Task<LyricsDocument?> GetLyricsAsync(Song song, CancellationToken ct = default);
}

public sealed record ScanResult(int Scanned, int Inserted, int Updated, int Removed);

public sealed record ScanProgress(int Scanned, int Total, string CurrentFile);
