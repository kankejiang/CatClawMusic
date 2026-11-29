using System.Text.Json.Nodes;
using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.AI;
using CatClawMusic.Core.Models;

namespace CatClawMusic.Data.AI;

/// <summary>
/// 播放类工具：播放指定歌、播放控制、当前曲/队列查询、入队、清空队列。
/// 名称、描述、参数形状逐条对齐 Android <c>data/ai/MusicAgentTools.kt</c> 的
/// <c>PlaySong / ControlPlayback / GetCurrentSong / GetPlayQueue / AddToPlayQueue / ClearQueue</c>。
/// </summary>
internal sealed class PlaySongTool(ILibraryRepository library, IPlaybackService playback) : AgentToolBase("song_id")
{
    public override string Name => "play_song";

    public override string Description => "播放指定歌曲（先用 search_music 拿到 song_id）";

    public override IReadOnlyDictionary<string, ToolParamSchema> Properties { get; } =
        new Dictionary<string, ToolParamSchema>(StringComparer.Ordinal)
        {
            ["song_id"] = new("integer", "要播放的歌曲 ID"),
        };

    public override bool IsReadOnly => false;

    protected override async Task<string> ExecuteCoreAsync(AgentArgs args, CancellationToken ct)
    {
        int songId = args.Integer("song_id", "songId") ?? 0;
        if (songId <= 0) return AgentJson.Error("请提供有效的歌曲 ID");

        Song? target = await library.GetSongAsync(songId, ct).ConfigureAwait(false);
        if (target is null) return AgentJson.Error("未找到该歌曲");

        // 与 Android 一致：把整个本地曲库当作播放列表再选中目标，
        // 这样「下一首/上一首」在播放器里才有后续可走，而不是只播一首就停。
        IReadOnlyList<Song> all = await library.GetSongsAsync(ct).ConfigureAwait(false);
        int index = -1;
        for (int i = 0; i < all.Count; i++)
        {
            if (all[i].Id != songId) continue;
            index = i;
            break;
        }

        if (index < 0) await playback.PlayAsync(new[] { target }, 0, ct).ConfigureAwait(false);
        else await playback.PlayAsync(all, index, ct).ConfigureAwait(false);

        return AgentJson.Write(new JsonObject
        {
            ["success"] = true,
            ["message"] = $"正在播放「{target.Title}」- {target.Artist}",
            ["song_id"] = target.Id,
        });
    }
}

/// <summary>
/// 播放控制：action 的 5 个动作与 Android 相同；音量/跳转落在 default 分支按参数试
/// （本地指令直接发 <c>{"volume":60}</c>，不走模型也不需要编造 action）。
/// </summary>
internal sealed class ControlPlaybackTool(IPlaybackService playback) : AgentToolBase("action")
{
    private static readonly string[] Actions = { "pause", "resume", "next", "previous", "stop" };

    public override string Name => "control_playback";

    public override string Description =>
        "控制音乐播放：暂停、恢复、下一首、上一首、停止；也支持传 volume（0-100）或 seek_to（秒）";

    public override IReadOnlyDictionary<string, ToolParamSchema> Properties { get; } =
        new Dictionary<string, ToolParamSchema>(StringComparer.Ordinal)
        {
            ["action"] = new("string", "操作类型", Actions),
            ["volume"] = new("integer", "音量 0-100；action 不指定时使用"),
            ["seek_to"] = new("integer", "跳转到指定秒数；action 不指定时使用"),
        };

    public override bool IsReadOnly => false;

    protected override Task<string> ExecuteCoreAsync(AgentArgs args, CancellationToken ct)
    {
        string action = args.Text("action").ToLowerInvariant();
        PlaybackSnapshot snapshot = playback.Snapshot;
        switch (action)
        {
            case "pause":
                if (snapshot.IsPlaying) playback.TogglePlayPause();
                return Task.FromResult(AgentJson.Success("已暂停播放"));
            case "resume":
                if (!snapshot.IsPlaying) playback.TogglePlayPause();
                return Task.FromResult(AgentJson.Success("已恢复播放"));
            case "next":
                playback.Next();
                return Task.FromResult(AgentJson.Success("已切到下一首"));
            case "previous":
                playback.Previous();
                return Task.FromResult(AgentJson.Success("已切到上一首"));
            case "stop":
                if (snapshot.IsPlaying) playback.TogglePlayPause();
                playback.SeekTo(0);
                return Task.FromResult(AgentJson.Success("已停止播放"));
        }

        // 与 Android 相同的容错顺序：先看 volume，再看 seek_to，都没有才报未知操作。
        int? volume = args.Integer("volume");
        if (volume is not null)
        {
            int clamped = Math.Clamp(volume.Value, 0, 100);
            playback.SetVolume(clamped / 100f);
            return Task.FromResult(AgentJson.Success($"音量已设置为 {clamped}"));
        }

        int? seekTo = args.Integer("seek_to", "seekTo");
        if (seekTo is >= 0)
        {
            playback.SeekTo(seekTo.Value);
            return Task.FromResult(AgentJson.Success($"已跳转到 {seekTo.Value} 秒"));
        }

        return Task.FromResult(AgentJson.Error(
            $"未知操作: {(action.Length == 0 ? "(空)" : action)}，支持 pause/resume/next/previous/stop，或传 volume/seek_to"));
    }
}

/// <summary>当前播放曲目快照（只读）。</summary>
internal sealed class GetCurrentSongTool(IPlaybackService playback) : AgentToolBase()
{
    public override string Name => "get_current_song";

    public override string Description => "获取当前正在播放（或队列中选中）的歌曲信息";

    public override IReadOnlyDictionary<string, ToolParamSchema> Properties { get; } =
        new Dictionary<string, ToolParamSchema>(StringComparer.Ordinal);

    public override bool IsReadOnly => true;

    protected override Task<string> ExecuteCoreAsync(AgentArgs args, CancellationToken ct)
    {
        PlaybackSnapshot snapshot = playback.Snapshot;
        Song? song = snapshot.CurrentSong;
        if (song is null) return Task.FromResult(AgentJson.Success("当前没有选中歌曲"));

        int duration = (int)Math.Round(snapshot.DurationSeconds > 0 ? snapshot.DurationSeconds : song.DurationSeconds);
        return Task.FromResult(AgentJson.Write(new JsonObject
        {
            ["success"] = true,
            ["message"] = $"「{song.Title}」- {song.Artist}",
            ["song_id"] = song.Id,
            ["playing"] = snapshot.IsPlaying,
            ["position_seconds"] = (int)Math.Round(snapshot.PositionSeconds),
            ["duration_seconds"] = duration,
        }));
    }
}

/// <summary>播放队列快照（只读），行形状 <c>序号|id|标题|歌手</c>。</summary>
internal sealed class GetPlayQueueTool(IPlaybackService playback) : AgentToolBase()
{
    private const int DefaultLimit = 20;
    private const int MaxLimit = 100;

    public override string Name => "get_play_queue";

    public override string Description => "查看当前播放队列";

    public override IReadOnlyDictionary<string, ToolParamSchema> Properties { get; } =
        new Dictionary<string, ToolParamSchema>(StringComparer.Ordinal)
        {
            ["limit"] = new("integer", "最多返回几条，默认 20"),
        };

    public override bool IsReadOnly => true;

    protected override Task<string> ExecuteCoreAsync(AgentArgs args, CancellationToken ct)
    {
        int limit = Math.Clamp(args.Integer("limit") ?? DefaultLimit, 1, MaxLimit);
        PlaybackSnapshot snapshot = playback.Snapshot;
        IReadOnlyList<Song> queue = snapshot.Queue;
        var rows = queue.Take(limit)
            .Select((song, index) => $"{index + 1}|{song.Id}|{song.Title}|{song.Artist}")
            .ToList();

        return Task.FromResult(AgentJson.Write(new JsonObject
        {
            ["success"] = true,
            ["message"] = $"队列共 {queue.Count} 首，模式 {AgentJson.PlayModeText(snapshot.Mode)}",
            ["total"] = queue.Count,
            ["songs"] = AgentJson.Rows(rows),
        }));
    }
}

/// <summary>
/// 播放入队（写）：支持按 songId 或搜索词定位，position=next/end。
///
/// 与 Android 的差异要说清楚：Windows 的 <see cref="IPlaybackService"/> 目前没有
/// 「追加到队列」的方法（只有 Play/Remove/Clear/Move），所以这里用"取快照 → 改组列表 →
/// PlayAsync 原索引 → 恢复播放位置"来等效，代价是换曲时解码管线会重建一次（几十毫秒）。
/// 等播放服务补上 <c>Enqueue</c> 后，把这里的 <see cref="AddToQueueAsync"/> 换成直接调用即可。
/// </summary>
internal sealed class AddToPlayQueueTool(ILibraryRepository library, IPlaybackService playback) : AgentToolBase()
{
    public override string Name => "add_to_play_queue";

    public override string Description =>
        "将歌曲添加到播放队列：可以设为下一首播放或添加到队列末尾。用 song_id 或 keyword 指定歌曲";

    public override IReadOnlyDictionary<string, ToolParamSchema> Properties { get; } =
        new Dictionary<string, ToolParamSchema>(StringComparer.Ordinal)
        {
            ["song_id"] = new("integer", "要添加的歌曲 ID（与 keyword 二选一）"),
            ["keyword"] = new("string", "歌曲名称/歌手关键词（与 song_id 二选一）"),
            ["position"] = new("string", "添加位置：next（下一首）或 end（队列末尾），默认 next", new[] { "next", "end" }),
        };

    public override bool IsReadOnly => false;

    protected override async Task<string> ExecuteCoreAsync(AgentArgs args, CancellationToken ct)
    {
        int songId = args.Integer("song_id", "songId") ?? 0;
        string keyword = args.Text("keyword", "query");
        if (songId <= 0 && keyword.Length == 0)
            return AgentJson.Error("请提供 song_id 或 keyword 之一");

        Song? target = null;
        if (songId > 0)
        {
            target = await library.GetSongAsync(songId, ct).ConfigureAwait(false);
        }
        else
        {
            IReadOnlyList<Song> matches = await library.SearchAsync(keyword, ct).ConfigureAwait(false);
            target = matches.FirstOrDefault();
        }
        if (target is null) return AgentJson.Error("未找到该歌曲");

        bool nextUp = !string.Equals(args.Text("position"), "end", StringComparison.OrdinalIgnoreCase);
        return await AddToQueueAsync(target, nextUp, ct).ConfigureAwait(false);
    }

    private async Task<string> AddToQueueAsync(Song song, bool nextUp, CancellationToken ct)
    {
        // 原生队列追加：只动队列、不打断当前曲（Android PlayQueue.addNext/addToEnd）。
        if (playback.Enqueue(song, nextUp))
        {
            return AgentJson.Success(nextUp
                ? $"已将「{song.Title}」设为下一首播放"
                : $"已将「{song.Title}」添加到播放队列末尾");
        }

        PlaybackSnapshot snapshot = playback.Snapshot;
        if (snapshot.Queue.Count == 0 || snapshot.CurrentSong is null)
        {
            // 空队列没有"下一首/末尾"可谈，直接起播更符合用户预期。
            await playback.PlayAsync(new[] { song }, 0, ct).ConfigureAwait(false);
            return AgentJson.Success($"队列为空，已直接播放「{song.Title}」");
        }
        return AgentJson.Error("加入播放队列失败（播放器未就绪）");
    }
}

/// <summary>清空播放队列（写）。</summary>
internal sealed class ClearPlayQueueTool(IPlaybackService playback) : AgentToolBase()
{
    public override string Name => "clear_play_queue";

    public override string Description => "清空播放队列";

    public override IReadOnlyDictionary<string, ToolParamSchema> Properties { get; } =
        new Dictionary<string, ToolParamSchema>(StringComparer.Ordinal);

    public override bool IsReadOnly => false;

    protected override Task<string> ExecuteCoreAsync(AgentArgs args, CancellationToken ct)
    {
        playback.ClearQueue();
        return Task.FromResult(AgentJson.Success("队列已清空"));
    }
}
