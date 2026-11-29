using CatClawMusic.Core.Abstractions;

namespace CatClawMusic.Data.AI;

/// <summary>
/// Agent 音乐工具集的总装：把仓储/播放器拼成一组 <see cref="IAgentTool"/>。
///
/// 工具清单（名称与 Android <c>MusicAgentTools</c> 对齐）：
/// <list type="table">
/// <item><term>只读（同轮可并行）</term><description>
/// search_music / get_current_song / get_play_queue / get_favorite_songs /
/// get_recent_songs / get_listening_stats / list_playlists / get_playlist_songs
/// </description></item>
/// <item><term>写（串行执行）</term><description>
/// play_song / control_playback / add_to_play_queue / clear_play_queue / toggle_favorite /
/// create_playlist / add_song_to_playlist / remove_song_from_playlist / delete_playlist
/// </description></item>
/// </list>
///
/// 本轮未移植 Android 的联网/下载/音乐源类工具（web_search、fetch_web_page、browser_open、
/// kuwo_download、netease_download、download_file、update_music_source）——Windows 没有对应网关，
/// 注册进去只会让模型调到一个永远失败的洞。
/// </summary>
public static class MusicAgentTools
{
    /// <summary>构造完整工具表。各个服务都可为 null 时请别调用（工具会空引用），装配工厂保证非空。</summary>
    public static IReadOnlyList<IAgentTool> Create(
        ILibraryRepository library,
        IHistoryRepository history,
        IStatsRepository stats,
        IPlaybackService playback,
        IPlaylistRepository playlists,
        IFavoriteRepository favorites)
    {
        ArgumentNullException.ThrowIfNull(library);
        ArgumentNullException.ThrowIfNull(history);
        ArgumentNullException.ThrowIfNull(stats);
        ArgumentNullException.ThrowIfNull(playback);
        ArgumentNullException.ThrowIfNull(playlists);
        ArgumentNullException.ThrowIfNull(favorites);

        return new IAgentTool[]
        {
            // ── 曲库 / 收藏 / 统计（只读为主） ─────────────────────────────
            new SearchMusicTool(library),
            new ToggleFavoriteTool(library, favorites),
            new GetFavoriteSongsTool(favorites),
            new GetRecentSongsTool(history),
            new GetListeningStatsTool(stats),

            // ── 歌单 ──────────────────────────────────────────────────────
            new ListPlaylistsTool(playlists),
            new CreatePlaylistTool(playlists),
            new AddSongToPlaylistTool(playlists, library),
            new RemoveSongFromPlaylistTool(playlists),
            new GetPlaylistSongsTool(playlists),
            new DeletePlaylistTool(playlists),

            // ── 播放 / 队列 ───────────────────────────────────────────────
            new PlaySongTool(library, playback),
            new ControlPlaybackTool(playback),
            new GetCurrentSongTool(playback),
            new GetPlayQueueTool(playback),
            new AddToPlayQueueTool(library, playback),
            new ClearPlayQueueTool(playback),
        };
    }
}
