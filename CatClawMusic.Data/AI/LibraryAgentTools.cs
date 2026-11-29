using System.Text.Json.Nodes;
using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.AI;
using CatClawMusic.Core.Models;
using CatClawMusic.Core.Stats;

namespace CatClawMusic.Data.AI;

/// <summary>
/// 曲库/收藏/歌单类工具，名称与参数对齐 Android <c>MusicAgentTools.kt</c>：
/// <c>SearchMusic / ToggleFavorite / GetFavoriteSongs / GetRecentSongs / GetListeningStats</c>
/// 以及歌单六件套 <c>ListPlaylists / CreatePlaylist / AddSongToPlaylist /
/// RemoveSongFromPlaylist / GetPlaylistSongs / DeletePlaylist</c>。
/// 只读工具标 <see cref="IsReadOnly"/> = true，让 Agent 同轮并行分派。
/// </summary>
internal sealed class SearchMusicTool(ILibraryRepository library) : AgentToolBase("keyword")
{
    private const int MaxResults = 20;

    public override string Name => "search_music";

    public override string Description => "在本地音乐库中搜索歌曲，返回带 ID 的候选列表";

    public override IReadOnlyDictionary<string, ToolParamSchema> Properties { get; } =
        new Dictionary<string, ToolParamSchema>(StringComparer.Ordinal)
        {
            ["keyword"] = new("string", "歌名、歌手或专辑关键词"),
        };

    public override bool IsReadOnly => true;

    protected override async Task<string> ExecuteCoreAsync(AgentArgs args, CancellationToken ct)
    {
        string keyword = args.Text("keyword", "query");
        if (keyword.Length == 0) return AgentJson.Error("请提供搜索关键词");

        IReadOnlyList<Song> matches = await library.SearchAsync(keyword, ct).ConfigureAwait(false);
        List<Song> rows = matches.Take(MaxResults).ToList();
        if (rows.Count == 0)
        {
            return AgentJson.Write(new JsonObject
            {
                ["success"] = true,
                ["message"] = $"没找到与「{keyword}」相关的歌",
                ["songs"] = new JsonArray(),
            });
        }

        return AgentJson.Write(new JsonObject
        {
            ["success"] = true,
            ["message"] = $"找到 {rows.Count} 首",
            ["songs"] = AgentJson.Rows(rows.Select(AgentJson.SongRow)),
        });
    }
}

/// <summary>收藏/取消收藏（切换式，与 Android 一致：先查当前状态再反向操作）。</summary>
internal sealed class ToggleFavoriteTool(ILibraryRepository library, IFavoriteRepository favorites)
    : AgentToolBase("song_id")
{
    public override string Name => "toggle_favorite";

    public override string Description => "收藏或取消收藏一首歌（先用 search_music 拿到 song_id）";

    public override IReadOnlyDictionary<string, ToolParamSchema> Properties { get; } =
        new Dictionary<string, ToolParamSchema>(StringComparer.Ordinal)
        {
            ["song_id"] = new("integer", "歌曲 ID"),
        };

    public override bool IsReadOnly => false;

    protected override async Task<string> ExecuteCoreAsync(AgentArgs args, CancellationToken ct)
    {
        int songId = args.Integer("song_id", "songId") ?? 0;
        if (songId <= 0) return AgentJson.Error("请提供有效的歌曲 ID");

        Song? song = await library.GetSongAsync(songId, ct).ConfigureAwait(false);
        if (song is null) return AgentJson.Error("未找到该歌曲");

        IReadOnlySet<int> ids = await favorites.GetFavoriteIdsAsync(ct).ConfigureAwait(false);
        bool willFavorite = !ids.Contains(songId);
        await favorites.ToggleAsync(songId, ct).ConfigureAwait(false);

        string message = willFavorite ? $"已收藏「{song.Title}」" : $"已取消收藏「{song.Title}」";
        return AgentJson.Write(new JsonObject
        {
            ["success"] = true,
            ["message"] = message,
            ["song_id"] = songId,
            ["favorite"] = willFavorite,
        });
    }
}

/// <summary>收藏列表（只读）。</summary>
internal sealed class GetFavoriteSongsTool(IFavoriteRepository favorites) : AgentToolBase()
{
    public override string Name => "get_favorite_songs";

    public override string Description => "列出收藏的歌曲";

    public override IReadOnlyDictionary<string, ToolParamSchema> Properties { get; } =
        new Dictionary<string, ToolParamSchema>(StringComparer.Ordinal)
        {
            ["limit"] = new("integer", "最多返回几条，默认 20"),
        };

    public override bool IsReadOnly => true;

    protected override async Task<string> ExecuteCoreAsync(AgentArgs args, CancellationToken ct)
    {
        int limit = Math.Clamp(args.Integer("limit") ?? 20, 1, 200);
        IReadOnlyList<Song> songs = await favorites.GetFavoritesAsync(ct).ConfigureAwait(false);
        List<Song> rows = songs.Take(limit).ToList();
        return AgentJson.Write(new JsonObject
        {
            ["success"] = true,
            ["message"] = $"收藏了 {rows.Count} 首",
            ["songs"] = AgentJson.Rows(rows.Select(AgentJson.SongRow)),
        });
    }
}

/// <summary>最近播放（只读）。</summary>
internal sealed class GetRecentSongsTool(IHistoryRepository history) : AgentToolBase()
{
    public override string Name => "get_recent_songs";

    public override string Description => "列出最近播放过的歌曲";

    public override IReadOnlyDictionary<string, ToolParamSchema> Properties { get; } =
        new Dictionary<string, ToolParamSchema>(StringComparer.Ordinal)
        {
            ["limit"] = new("integer", "最多返回几条，默认 20"),
        };

    public override bool IsReadOnly => true;

    protected override async Task<string> ExecuteCoreAsync(AgentArgs args, CancellationToken ct)
    {
        int limit = Math.Clamp(args.Integer("limit") ?? 20, 1, 200);
        IReadOnlyList<Song> songs = await history.GetRecentAsync(limit, ct).ConfigureAwait(false);
        return AgentJson.Write(new JsonObject
        {
            ["success"] = true,
            ["message"] = $"最近播过 {songs.Count} 首",
            ["songs"] = AgentJson.Rows(songs.Select(AgentJson.SongRow)),
        });
    }
}

/// <summary>
/// 播放统计（只读）。行形状 <c>id|标题|歌手|播放次数</c>，与 Android <c>get_listening_stats</c> 一致；
/// <c>total_plays</c> 只累加榜上这几首（Android 同样口径，不是全库总播放数）。
/// </summary>
internal sealed class GetListeningStatsTool(IStatsRepository stats) : AgentToolBase()
{
    public override string Name => "get_listening_stats";

    public override string Description => "获取播放统计数据，包括播放次数最多的歌曲排行";

    public override IReadOnlyDictionary<string, ToolParamSchema> Properties { get; } =
        new Dictionary<string, ToolParamSchema>(StringComparer.Ordinal)
        {
            ["top_n"] = new("integer", "排行榜前几名，默认 10"),
        };

    public override bool IsReadOnly => true;

    protected override async Task<string> ExecuteCoreAsync(AgentArgs args, CancellationToken ct)
    {
        int topN = Math.Clamp(args.Integer("top_n", "topN") ?? 10, 1, 50);
        ListeningStatsDataset data = await stats
            .LoadAsync(StatsRange.All, DateOnly.FromDateTime(DateTime.Now), ct)
            .ConfigureAwait(false);
        List<StatsSong> rows = data.TopSongs.Take(topN).ToList();
        int totalPlays = rows.Sum(row => row.Plays);

        return AgentJson.Write(new JsonObject
        {
            ["success"] = true,
            ["message"] = $"播放最多的 {rows.Count} 首",
            ["top_n"] = topN,
            ["total_plays"] = totalPlays,
            ["songs"] = AgentJson.Rows(rows.Select(row =>
                $"{row.Song.Id}|{row.Song.Title}|{row.Song.Artist}|{row.Plays}")),
        });
    }
}

/// <summary>列出全部歌单（只读），行形状 <c>id|名称|歌曲数</c>。</summary>
internal sealed class ListPlaylistsTool(IPlaylistRepository playlists) : AgentToolBase()
{
    public override string Name => "list_playlists";

    public override string Description => "获取用户所有播放列表（歌单）";

    public override IReadOnlyDictionary<string, ToolParamSchema> Properties { get; } =
        new Dictionary<string, ToolParamSchema>(StringComparer.Ordinal);

    public override bool IsReadOnly => true;

    protected override async Task<string> ExecuteCoreAsync(AgentArgs args, CancellationToken ct)
    {
        IReadOnlyList<Playlist> rows = await playlists.GetPlaylistsAsync(ct).ConfigureAwait(false);
        return AgentJson.Write(new JsonObject
        {
            ["success"] = true,
            ["message"] = $"共有 {rows.Count} 个歌单",
            ["count"] = rows.Count,
            ["playlists"] = AgentJson.Rows(rows.Select(row => $"{row.Id}|{row.Name}|{row.SongCount}")),
        });
    }
}

/// <summary>创建歌单（写）。</summary>
internal sealed class CreatePlaylistTool(IPlaylistRepository playlists) : AgentToolBase("name")
{
    public override string Name => "create_playlist";

    public override string Description => "创建新的播放列表（歌单）";

    public override IReadOnlyDictionary<string, ToolParamSchema> Properties { get; } =
        new Dictionary<string, ToolParamSchema>(StringComparer.Ordinal)
        {
            ["name"] = new("string", "歌单名称"),
        };

    public override bool IsReadOnly => false;

    protected override async Task<string> ExecuteCoreAsync(AgentArgs args, CancellationToken ct)
    {
        string name = args.Text("name");
        if (name.Length == 0) return AgentJson.Error("请提供歌单名称");

        int playlistId = await playlists.CreateAsync(name, ct).ConfigureAwait(false);
        return AgentJson.Write(new JsonObject
        {
            ["success"] = true,
            ["message"] = $"歌单「{name}」已创建",
            ["playlistId"] = playlistId,
            ["playlistName"] = name,
        });
    }
}

/// <summary>把歌曲加入歌单（写）。</summary>
internal sealed class AddSongToPlaylistTool(IPlaylistRepository playlists, ILibraryRepository library)
    : AgentToolBase("playlist_id", "song_id")
{
    public override string Name => "add_song_to_playlist";

    public override string Description => "将歌曲添加到指定歌单中";

    public override IReadOnlyDictionary<string, ToolParamSchema> Properties { get; } =
        new Dictionary<string, ToolParamSchema>(StringComparer.Ordinal)
        {
            ["playlist_id"] = new("integer", "目标歌单 ID"),
            ["song_id"] = new("integer", "要添加的歌曲 ID"),
        };

    public override bool IsReadOnly => false;

    protected override async Task<string> ExecuteCoreAsync(AgentArgs args, CancellationToken ct)
    {
        int playlistId = args.Integer("playlist_id", "playlistId") ?? 0;
        int songId = args.Integer("song_id", "songId") ?? 0;
        if (playlistId <= 0) return AgentJson.Error("请提供有效的歌单 ID");
        if (songId <= 0) return AgentJson.Error("请提供有效的歌曲 ID");

        Playlist? playlist = await playlists.GetPlaylistAsync(playlistId, ct).ConfigureAwait(false);
        if (playlist is null) return AgentJson.Error("未找到该歌单（先用 list_playlists 查 ID）");
        Song? song = await library.GetSongAsync(songId, ct).ConfigureAwait(false);
        if (song is null) return AgentJson.Error("未找到该歌曲");

        await playlists.AddSongAsync(playlistId, songId, ct).ConfigureAwait(false);
        return AgentJson.Success($"已将「{song.Title}」添加到歌单「{playlist.Name}」");
    }
}

/// <summary>把歌曲从歌单移除（写）。</summary>
internal sealed class RemoveSongFromPlaylistTool(IPlaylistRepository playlists)
    : AgentToolBase("playlist_id", "song_id")
{
    public override string Name => "remove_song_from_playlist";

    public override string Description => "从指定歌单中移除歌曲";

    public override IReadOnlyDictionary<string, ToolParamSchema> Properties { get; } =
        new Dictionary<string, ToolParamSchema>(StringComparer.Ordinal)
        {
            ["playlist_id"] = new("integer", "歌单 ID"),
            ["song_id"] = new("integer", "要移除的歌曲 ID"),
        };

    public override bool IsReadOnly => false;

    protected override async Task<string> ExecuteCoreAsync(AgentArgs args, CancellationToken ct)
    {
        int playlistId = args.Integer("playlist_id", "playlistId") ?? 0;
        int songId = args.Integer("song_id", "songId") ?? 0;
        if (playlistId <= 0 || songId <= 0) return AgentJson.Error("请提供有效的歌单 ID 和歌曲 ID");

        Playlist? playlist = await playlists.GetPlaylistAsync(playlistId, ct).ConfigureAwait(false);
        if (playlist is null) return AgentJson.Error("未找到该歌单（先用 list_playlists 查 ID）");

        await playlists.RemoveSongAsync(playlistId, songId, ct).ConfigureAwait(false);
        return AgentJson.Success($"已从歌单「{playlist.Name}」移除该歌曲");
    }
}

/// <summary>指定歌单的歌曲列表（只读）。</summary>
internal sealed class GetPlaylistSongsTool(IPlaylistRepository playlists) : AgentToolBase("playlist_id")
{
    public override string Name => "get_playlist_songs";

    public override string Description => "获取指定歌单中的歌曲列表";

    public override IReadOnlyDictionary<string, ToolParamSchema> Properties { get; } =
        new Dictionary<string, ToolParamSchema>(StringComparer.Ordinal)
        {
            ["playlist_id"] = new("integer", "歌单 ID"),
        };

    public override bool IsReadOnly => true;

    protected override async Task<string> ExecuteCoreAsync(AgentArgs args, CancellationToken ct)
    {
        int playlistId = args.Integer("playlist_id", "playlistId") ?? 0;
        if (playlistId <= 0) return AgentJson.Error("请提供有效的歌单 ID");

        Playlist? playlist = await playlists.GetPlaylistAsync(playlistId, ct).ConfigureAwait(false);
        if (playlist is null) return AgentJson.Error("未找到该歌单（先用 list_playlists 查 ID）");

        IReadOnlyList<Song> songs = await playlists.GetSongsAsync(playlistId, ct).ConfigureAwait(false);
        return AgentJson.Write(new JsonObject
        {
            ["success"] = true,
            ["message"] = $"歌单「{playlist.Name}」有 {songs.Count} 首",
            ["count"] = songs.Count,
            ["songs"] = AgentJson.Rows(songs.Select(AgentJson.SongRow)),
        });
    }
}

/// <summary>删除歌单（写）。内置歌单（IsSystem）由仓储的 SQL 挡住，这里给出可读原因。</summary>
internal sealed class DeletePlaylistTool(IPlaylistRepository playlists) : AgentToolBase("playlist_id")
{
    public override string Name => "delete_playlist";

    public override string Description => "删除指定的播放列表（歌单）；系统内置歌单不可删除";

    public override IReadOnlyDictionary<string, ToolParamSchema> Properties { get; } =
        new Dictionary<string, ToolParamSchema>(StringComparer.Ordinal)
        {
            ["playlist_id"] = new("integer", "要删除的歌单 ID"),
        };

    public override bool IsReadOnly => false;

    protected override async Task<string> ExecuteCoreAsync(AgentArgs args, CancellationToken ct)
    {
        int playlistId = args.Integer("playlist_id", "playlistId") ?? 0;
        if (playlistId <= 0) return AgentJson.Error("请提供有效的歌单 ID");

        Playlist? playlist = await playlists.GetPlaylistAsync(playlistId, ct).ConfigureAwait(false);
        if (playlist is null) return AgentJson.Error("未找到该歌单（先用 list_playlists 查 ID）");

        bool deleted = await playlists.DeleteAsync(playlistId, ct).ConfigureAwait(false);
        return deleted
            ? AgentJson.Success($"歌单「{playlist.Name}」已删除")
            : AgentJson.Error($"歌单「{playlist.Name}」是系统内置歌单，不能删除");
    }
}
