using System.Text.Json.Nodes;
using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.AI;
using CatClawMusic.Core.Equalizer;
using CatClawMusic.Core.Models;
using CatClawMusic.Core.Playback;
using CatClawMusic.Core.Settings;
using CatClawMusic.Data.AI;
using CatClawMusic.Data.Repositories;
using Xunit;

namespace CatClawMusic.Tests.Data;

/// <summary>
/// AI Agent 音乐工具集的端到端闸门：工具表形状、搜索/播放/控制/队列/收藏/歌单/统计，
/// 以及 <see cref="AiAgentFactory"/> 的 LLM 配置、工具接线、曲库快照与记忆注入。
///
/// 全部用 TestDatabase（真仓储 + 真 SQLite）与测试文件内的播放器/LLM 替身，不联网、不出声。
/// </summary>
public sealed class AiToolsTests
{
    // ── 数据播种 ────────────────────────────────────────────────────────────

    private static int SeedSong(TestDatabase test, string title, string artist = "Artist")
    {
        using var connection = test.Open();

        using (var insertArtist = connection.CreateCommand())
        {
            insertArtist.CommandText = "INSERT INTO Artists (Name) VALUES ($name)";
            insertArtist.Parameters.AddWithValue("$name", artist);
            insertArtist.ExecuteNonQuery();
        }

        long artistId;
        using (var artistIdQuery = connection.CreateCommand())
        {
            artistIdQuery.CommandText = "SELECT last_insert_rowid()";
            artistId = Convert.ToInt64(artistIdQuery.ExecuteScalar());
        }

        using var insertSong = connection.CreateCommand();
        insertSong.CommandText = """
            INSERT INTO Songs (Title, ArtistId, Duration, FilePath, FileSize, DateAdded, DateModified, Source, Protocol)
            VALUES ($title, $artist, 180, $path, 1024, 1000, 1000, 0, 0)
            """;
        insertSong.Parameters.AddWithValue("$title", title);
        insertSong.Parameters.AddWithValue("$artist", artistId);
        insertSong.Parameters.AddWithValue("$path", "/music/" + Guid.NewGuid().ToString("N") + ".mp3");
        insertSong.ExecuteNonQuery();

        using var songIdQuery = connection.CreateCommand();
        songIdQuery.CommandText = "SELECT last_insert_rowid()";
        return Convert.ToInt32(songIdQuery.ExecuteScalar());
    }

    private static void SeedHistory(TestDatabase test, int songId, long playedAtMs, int playCount = 1)
    {
        using var connection = test.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "INSERT INTO PlayHistory (SongId, PlayedAt, PlayCount) VALUES ($song, $at, $count)";
        cmd.Parameters.AddWithValue("$song", songId);
        cmd.Parameters.AddWithValue("$at", playedAtMs);
        cmd.Parameters.AddWithValue("$count", playCount);
        cmd.ExecuteNonQuery();
    }

    // ── 工具与结果辅助 ──────────────────────────────────────────────────────

    private sealed class ToolBag : IDisposable
    {
        private readonly TestDatabase _test = new();

        public ToolBag()
        {
            Library = new LibraryRepository(_test.Db);
            Favorites = new FavoriteRepository(_test.Db);
            History = new HistoryRepository(_test.Db);
            Stats = new StatsRepository(_test.Db);
            Playlists = new PlaylistRepository(_test.Db);
            Playback = new FakePlaybackService();
            Tools = MusicAgentTools.Create(Library, History, Stats, Playback, Playlists, Favorites)
                .ToDictionary(tool => tool.Name, StringComparer.Ordinal);
        }

        public TestDatabase Test => _test;
        public LibraryRepository Library { get; }
        public FavoriteRepository Favorites { get; }
        public HistoryRepository History { get; }
        public StatsRepository Stats { get; }
        public PlaylistRepository Playlists { get; }
        public FakePlaybackService Playback { get; }
        public IReadOnlyDictionary<string, IAgentTool> Tools { get; }

        public IAgentTool Tool(string name) => Tools[name];

        public Task<string> CallAsync(string name, string argumentsJson, CancellationToken ct = default) =>
            Tools[name].ExecuteAsync(argumentsJson, ct);

        public void Dispose() => _test.Dispose();
    }

    private static JsonObject Parse(string json) =>
        JsonNode.Parse(json) as JsonObject ?? throw new Xunit.Sdk.XunitException("工具结果不是 JSON 对象: " + json);

    private static string Field(JsonNode node, string key) =>
        node[key] is JsonValue value && value.TryGetValue(out string? text) ? text : "";

    private static List<string> Rows(JsonNode node, string key) =>
        (node[key] as JsonArray ?? new JsonArray())
            .Select(item => item is JsonValue value && value.TryGetValue(out string? text) ? text : "")
            .Where(text => text.Length > 0)
            .ToList();

    // ── 工具表 ──────────────────────────────────────────────────────────────

    [Fact]
    public void ToolCatalogueHasExpectedNamesAndReadOnlySemantics()
    {
        using var bag = new ToolBag();

        string[] readOnly =
        {
            "search_music", "get_current_song", "get_play_queue", "get_favorite_songs",
            "get_recent_songs", "get_listening_stats", "list_playlists", "get_playlist_songs",
        };
        string[] writable =
        {
            "play_song", "control_playback", "add_to_play_queue", "clear_play_queue",
            "toggle_favorite", "create_playlist", "add_song_to_playlist",
            "remove_song_from_playlist", "delete_playlist",
        };

        Assert.Equal(readOnly.Length + writable.Length, bag.Tools.Count);
        foreach (string name in readOnly)
        {
            Assert.True(bag.Tools.ContainsKey(name), $"缺少只读工具 {name}");
            Assert.True(bag.Tool(name).IsReadOnly, $"{name} 应标记为只读（同轮可并行）");
        }
        foreach (string name in writable)
        {
            Assert.True(bag.Tools.ContainsKey(name), $"缺少写工具 {name}");
            Assert.False(bag.Tool(name).IsReadOnly, $"{name} 会改状态，不能并行");
        }
    }

    [Fact]
    public void ToolSchemasDeclareRequiredParametersAndTypes()
    {
        using var bag = new ToolBag();

        IAgentTool search = bag.Tool("search_music");
        Assert.Equal(new[] { "keyword" }, search.Required);
        Assert.Equal("string", search.Properties["keyword"].Type);

        IAgentTool play = bag.Tool("play_song");
        Assert.Equal(new[] { "song_id" }, play.Required);
        Assert.Equal("integer", play.Properties["song_id"].Type);

        IAgentTool control = bag.Tool("control_playback");
        Assert.Equal(new[] { "action" }, control.Required);
        Assert.Equal(new[] { "pause", "resume", "next", "previous", "stop" }, control.Properties["action"].EnumValues);

        // 入队支持 song_id 与 keyword 二选一，因此两者都不能是"必填"（必填会让另一种写法被校验拒绝）。
        IAgentTool enqueue = bag.Tool("add_to_play_queue");
        Assert.Empty(enqueue.Required);
        Assert.True(enqueue.Properties.ContainsKey("song_id"));
        Assert.True(enqueue.Properties.ContainsKey("keyword"));

        Assert.Empty(bag.Tool("get_current_song").Required);
        Assert.Empty(bag.Tool("clear_play_queue").Required);
    }

    // ── 搜索 ────────────────────────────────────────────────────────────────

    [Fact]
    public async Task SearchMusicMatchesTitleAndArtistAndReturnsSongRows()
    {
        using var bag = new ToolBag();
        int songId = SeedSong(bag.Test, "夜航西飞", "陈粒");

        var byTitle = Parse(await bag.CallAsync("search_music", """{"keyword":"夜航"}"""));
        Assert.True(byTitle["success"]!.GetValue<bool>());
        string row = Assert.Single(Rows(byTitle, "songs"));
        Assert.Equal($"{songId}|夜航西飞|陈粒|", row);

        var byArtist = Parse(await bag.CallAsync("search_music", """{"keyword":"陈粒"}"""));
        Assert.Single(Rows(byArtist, "songs"));
    }

    [Fact]
    public async Task SearchMusicReportsEmptyResultWithoutError()
    {
        using var bag = new ToolBag();
        SeedSong(bag.Test, "夜航西飞", "陈粒");

        var result = Parse(await bag.CallAsync("search_music", """{"keyword":"不存在的歌"}"""));

        Assert.True(result["success"]!.GetValue<bool>());
        Assert.Contains("没找到", Field(result, "message"));
        Assert.Empty(Rows(result, "songs"));
    }

    [Fact]
    public async Task SearchMusicRejectsBlankOrBrokenArguments()
    {
        using var bag = new ToolBag();

        var blank = Parse(await bag.CallAsync("search_music", "{}"));
        Assert.Contains("搜索关键词", Field(blank, "error"));

        // 坏 JSON 不能被解析器抛穿：工具自己给出可重试的错误。
        var broken = Parse(await bag.CallAsync("search_music", "这不是 JSON"));
        Assert.Contains("搜索关键词", Field(broken, "error"));
    }

    // ── 播放与控制 ──────────────────────────────────────────────────────────

    [Fact]
    public async Task PlaySongStartsWholeLibraryAtRequestedIndex()
    {
        using var bag = new ToolBag();
        SeedSong(bag.Test, "第一首", "A");
        SeedSong(bag.Test, "第二首", "B");
        int target = SeedSong(bag.Test, "第三首", "C");

        var result = Parse(await bag.CallAsync("play_song", $$"""{"song_id":{{target}}}"""));

        Assert.True(result["success"]!.GetValue<bool>());
        Assert.Contains("第三首", Field(result, "message"));
        var call = Assert.Single(bag.Playback.PlayCalls);
        Assert.Equal(3, call.Songs.Count);
        // 顺序是 SQL 的 `ORDER BY Title COLLATE NOCASE`，本测试不假设中文排序；
        // 只要求"选中项就是目标曲"。
        Assert.Equal(target, call.Songs[call.StartIndex].Id);
    }

    [Fact]
    public async Task PlaySongRejectsUnknownSongId()
    {
        using var bag = new ToolBag();
        SeedSong(bag.Test, "第一首");

        var result = Parse(await bag.CallAsync("play_song", """{"song_id":999}"""));

        Assert.Contains("未找到", Field(result, "error"));
        Assert.Empty(bag.Playback.PlayCalls);
    }

    [Fact]
    public async Task ControlPlaybackPauseAndResumeFollowPlayerState()
    {
        using var bag = new ToolBag();
        bag.Playback.SetState(Array.Empty<Song>(), -1, playing: true);

        await bag.CallAsync("control_playback", """{"action":"pause"}""");
        Assert.False(bag.Playback.Snapshot.IsPlaying);

        await bag.CallAsync("control_playback", """{"action":"resume"}""");
        Assert.True(bag.Playback.Snapshot.IsPlaying);
    }

    [Fact]
    public async Task ControlPlaybackNextPreviousStop()
    {
        using var bag = new ToolBag();
        bag.Playback.SetState(Array.Empty<Song>(), -1, playing: true);

        await bag.CallAsync("control_playback", """{"action":"next"}""");
        await bag.CallAsync("control_playback", """{"action":"previous"}""");
        Assert.Equal(1, bag.Playback.NextCalls);
        Assert.Equal(1, bag.Playback.PreviousCalls);

        await bag.CallAsync("control_playback", """{"action":"stop"}""");
        Assert.False(bag.Playback.Snapshot.IsPlaying);
        Assert.Contains(0, bag.Playback.SeekCalls);
    }

    [Fact]
    public async Task ControlPlaybackClampsVolumeToRange()
    {
        using var bag = new ToolBag();

        var loud = Parse(await bag.CallAsync("control_playback", """{"action":"volume","volume":150}"""));
        Assert.Equal(1.0f, bag.Playback.VolumeCalls[^1]);
        Assert.Contains("100", Field(loud, "message"));

        await bag.CallAsync("control_playback", """{"action":"volume","volume":-5}""");
        Assert.Equal(0.0f, bag.Playback.VolumeCalls[^1]);

        await bag.CallAsync("control_playback", """{"action":"volume","volume":42}""");
        Assert.Equal(0.42f, bag.Playback.VolumeCalls[^1], 6);
    }

    [Fact]
    public async Task ControlPlaybackSupportsBareVolumeAndSeekLocalCommands()
    {
        using var bag = new ToolBag();

        // AgentService 的本地指令就是不带 action 的形状（{"volume":60} / {"seek_to":30}）。
        await bag.CallAsync("control_playback", """{"volume":60}""");
        Assert.Equal(0.6f, bag.Playback.VolumeCalls[^1], 6);

        await bag.CallAsync("control_playback", """{"seek_to":30}""");
        Assert.Contains(30, bag.Playback.SeekCalls);

        var unknown = Parse(await bag.CallAsync("control_playback", """{"action":"fly"}"""));
        Assert.Contains("未知操作", Field(unknown, "error"));
    }

    // ── 当前曲 / 队列 ───────────────────────────────────────────────────────

    [Fact]
    public async Task GetCurrentSongReportsSnapshotFields()
    {
        using var bag = new ToolBag();
        int songId = SeedSong(bag.Test, "晴天", "周杰伦");
        Song song = (await bag.Library.GetSongAsync(songId))!;
        bag.Playback.SetState(new[] { song }, 0, playing: true, position: 12);

        var result = Parse(await bag.CallAsync("get_current_song", "{}"));

        Assert.Contains("晴天", Field(result, "message"));
        Assert.Equal(songId, result["song_id"]!.GetValue<int>());
        Assert.True(result["playing"]!.GetValue<bool>());
        Assert.Equal(12, result["position_seconds"]!.GetValue<int>());
        Assert.Equal(180, result["duration_seconds"]!.GetValue<int>());
    }

    [Fact]
    public async Task GetCurrentSongHandlesEmptyPlayer()
    {
        using var bag = new ToolBag();
        var result = Parse(await bag.CallAsync("get_current_song", "{}"));
        Assert.Contains("当前没有选中歌曲", Field(result, "message"));
    }

    [Fact]
    public async Task GetPlayQueueReturnsIndexedRowsAndModeText()
    {
        using var bag = new ToolBag();
        int first = SeedSong(bag.Test, "第一首");
        int second = SeedSong(bag.Test, "第二首");
        int third = SeedSong(bag.Test, "第三首");
        var queue = new[] { (await bag.Library.GetSongAsync(first))!, (await bag.Library.GetSongAsync(second))!, (await bag.Library.GetSongAsync(third))! };
        bag.Playback.SetState(queue, 1, playing: true);
        bag.Playback.SetMode(PlayMode.Shuffle);

        var result = Parse(await bag.CallAsync("get_play_queue", """{"limit":2}"""));

        Assert.Equal(3, result["total"]!.GetValue<int>());
        Assert.Contains("随机播放", Field(result, "message"));
        List<string> rows = Rows(result, "songs");
        Assert.Equal(2, rows.Count);
        Assert.StartsWith($"1|{first}|第一首|", rows[0]);
        Assert.StartsWith($"2|{second}|第二首|", rows[1]);
    }

    // ── 入队 ────────────────────────────────────────────────────────────────

    [Fact]
    public async Task AddToPlayQueueNextInsertsAfterCurrentAndKeepsPosition()
    {
        using var bag = new ToolBag();
        int first = SeedSong(bag.Test, "第一首");
        int second = SeedSong(bag.Test, "第二首");
        int target = SeedSong(bag.Test, "插队曲");
        Song firstSong = (await bag.Library.GetSongAsync(first))!;
        Song secondSong = (await bag.Library.GetSongAsync(second))!;
        bag.Playback.SetState(new[] { firstSong, secondSong }, 0, playing: true, position: 30);

        var result = Parse(await bag.CallAsync("add_to_play_queue", $$"""{"song_id":{{target}},"position":"next"}"""));

        Assert.True(result["success"]!.GetValue<bool>());
        Assert.Contains("下一首", Field(result, "message"));
        var call = Assert.Single(bag.Playback.EnqueueCalls);
        Assert.Equal(target, call.Song.Id);
        Assert.True(call.NextUp);
        // 原生入队不重建管线：不重播、不 seek，当前播放位置与状态原样保留。
        Assert.Empty(bag.Playback.PlayCalls);
        Assert.Empty(bag.Playback.SeekCalls);
        Assert.Equal(new[] { first, target, second }, bag.Playback.Snapshot.Queue.Select(song => song.Id));
        Assert.True(bag.Playback.Snapshot.IsPlaying);
        Assert.Equal(30, bag.Playback.Snapshot.PositionSeconds);
    }

    [Fact]
    public async Task AddToPlayQueueEndAppendsToTail()
    {
        using var bag = new ToolBag();
        int first = SeedSong(bag.Test, "第一首");
        int target = SeedSong(bag.Test, "末尾曲");
        Song firstSong = (await bag.Library.GetSongAsync(first))!;
        bag.Playback.SetState(new[] { firstSong }, 0, playing: false, position: 8);

        var result = Parse(await bag.CallAsync("add_to_play_queue", $$"""{"song_id":{{target}},"position":"end"}"""));

        Assert.Contains("末尾", Field(result, "message"));
        var call = Assert.Single(bag.Playback.EnqueueCalls);
        Assert.Equal(target, call.Song.Id);
        Assert.False(call.NextUp);
        Assert.Equal(new[] { first, target }, bag.Playback.Snapshot.Queue.Select(song => song.Id));
        // 原本暂停：入队后仍应保持暂停；位置也不该被重置。
        Assert.False(bag.Playback.Snapshot.IsPlaying);
        Assert.Equal(8, bag.Playback.Snapshot.PositionSeconds);
    }

    [Fact]
    public async Task AddToPlayQueueResolvesKeywordOnEmptyQueue()
    {
        using var bag = new ToolBag();
        int songId = SeedSong(bag.Test, "夜航西飞", "陈粒");
        bag.Playback.SetState(Array.Empty<Song>(), -1, playing: false);

        var result = Parse(await bag.CallAsync("add_to_play_queue", """{"keyword":"夜航"}"""));

        Assert.Contains("直接播放", Field(result, "message"));
        var call = Assert.Single(bag.Playback.PlayCalls);
        Assert.Equal(songId, Assert.Single(call.Songs).Id);
    }

    [Fact]
    public async Task AddToPlayQueueRequiresSongIdentifier()
    {
        using var bag = new ToolBag();
        var empty = Parse(await bag.CallAsync("add_to_play_queue", "{}"));
        Assert.Contains("song_id 或 keyword", Field(empty, "error"));

        var unknown = Parse(await bag.CallAsync("add_to_play_queue", """{"keyword":"没有这首歌"}"""));
        Assert.Contains("未找到", Field(unknown, "error"));
        Assert.Empty(bag.Playback.PlayCalls);
    }

    [Fact]
    public async Task ClearPlayQueueClearsPlayerQueue()
    {
        using var bag = new ToolBag();
        int first = SeedSong(bag.Test, "第一首");
        bag.Playback.SetState(new[] { (await bag.Library.GetSongAsync(first))! }, 0, playing: true);

        var result = Parse(await bag.CallAsync("clear_play_queue", "{}"));

        Assert.True(result["success"]!.GetValue<bool>());
        Assert.Equal(1, bag.Playback.ClearQueueCalls);
        Assert.Empty(bag.Playback.Snapshot.Queue);
    }

    // ── 收藏 ────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ToggleFavoriteFlipsStateBothWays()
    {
        using var bag = new ToolBag();
        int songId = SeedSong(bag.Test, "夜航西飞", "陈粒");

        var favorite = Parse(await bag.CallAsync("toggle_favorite", $$"""{"song_id":{{songId}}}"""));
        Assert.True(favorite["favorite"]!.GetValue<bool>());
        Assert.Contains("已收藏", Field(favorite, "message"));
        Assert.Contains(songId, await bag.Favorites.GetFavoriteIdsAsync());

        var unfavorite = Parse(await bag.CallAsync("toggle_favorite", $$"""{"song_id":{{songId}}}"""));
        Assert.False(unfavorite["favorite"]!.GetValue<bool>());
        Assert.Contains("取消收藏", Field(unfavorite, "message"));
        Assert.Empty(await bag.Favorites.GetFavoriteIdsAsync());
    }

    [Fact]
    public async Task GetFavoriteSongsListsRows()
    {
        using var bag = new ToolBag();
        int songId = SeedSong(bag.Test, "夜航西飞", "陈粒");
        await bag.Favorites.ToggleAsync(songId);

        var result = Parse(await bag.CallAsync("get_favorite_songs", """{"limit":5}"""));

        Assert.Contains("收藏了 1 首", Field(result, "message"));
        Assert.Contains($"|夜航西飞|陈粒|", Assert.Single(Rows(result, "songs")));
    }

    // ── 歌单 ────────────────────────────────────────────────────────────────

    [Fact]
    public async Task PlaylistCreateListAddAndReadSongs()
    {
        using var bag = new ToolBag();
        int songId = SeedSong(bag.Test, "夜航西飞", "陈粒");

        var created = Parse(await bag.CallAsync("create_playlist", """{"name":"驾驶歌单"}"""));
        int playlistId = created["playlistId"]!.GetValue<int>();
        Assert.True(playlistId > 0);
        Assert.Equal("驾驶歌单", Field(created, "playlistName"));

        var listed = Parse(await bag.CallAsync("list_playlists", "{}"));
        Assert.Contains($"|驾驶歌单|0", Assert.Single(Rows(listed, "playlists")));

        var added = Parse(await bag.CallAsync(
            "add_song_to_playlist", $$"""{"playlist_id":{{playlistId}},"song_id":{{songId}}}"""));
        Assert.True(added["success"]!.GetValue<bool>());

        var songs = Parse(await bag.CallAsync("get_playlist_songs", $$"""{"playlist_id":{{playlistId}}}"""));
        Assert.Equal(1, songs["count"]!.GetValue<int>());
        Assert.Contains("|夜航西飞|陈粒|", Assert.Single(Rows(songs, "songs")));

        var relisted = Parse(await bag.CallAsync("list_playlists", "{}"));
        Assert.Contains($"|驾驶歌单|1", Assert.Single(Rows(relisted, "playlists")));
    }

    [Fact]
    public async Task PlaylistRemoveSongAndDelete()
    {
        using var bag = new ToolBag();
        int songId = SeedSong(bag.Test, "夜航西飞");
        int playlistId = await bag.Playlists.CreateAsync("临时歌单");
        await bag.Playlists.AddSongAsync(playlistId, songId);

        var removed = Parse(await bag.CallAsync(
            "remove_song_from_playlist", $$"""{"playlist_id":{{playlistId}},"song_id":{{songId}}}"""));
        Assert.True(removed["success"]!.GetValue<bool>());
        Assert.Empty(await bag.Playlists.GetSongsAsync(playlistId));

        var deleted = Parse(await bag.CallAsync("delete_playlist", $$"""{"playlist_id":{{playlistId}}}"""));
        Assert.True(deleted["success"]!.GetValue<bool>());

        var again = Parse(await bag.CallAsync("delete_playlist", $$"""{"playlist_id":{{playlistId}}}"""));
        Assert.Contains("未找到", Field(again, "error"));
    }

    [Fact]
    public async Task DeleteSystemPlaylistIsRejectedWithReason()
    {
        using var bag = new ToolBag();
        using (var connection = bag.Test.Open())
        {
            using var insert = connection.CreateCommand();
            insert.CommandText = "INSERT INTO Playlists (Name, CreatedAt, UpdatedAt, SongCount, IsSystem, SortOrder) VALUES ('我的收藏', 0, 0, 0, 1, 0)";
            insert.ExecuteNonQuery();
        }
        int playlistId = (await bag.Playlists.GetPlaylistsAsync()).Single(playlist => playlist.Name == "我的收藏").Id;

        var result = Parse(await bag.CallAsync("delete_playlist", $$"""{"playlist_id":{{playlistId}}}"""));

        Assert.Contains("系统内置", Field(result, "error"));
        Assert.NotNull(await bag.Playlists.GetPlaylistAsync(playlistId));
    }

    [Fact]
    public async Task PlaylistToolsRequireValidIds()
    {
        using var bag = new ToolBag();

        var add = Parse(await bag.CallAsync("add_song_to_playlist", "{}"));
        Assert.Contains("歌单 ID", Field(add, "error"));

        var create = Parse(await bag.CallAsync("create_playlist", """{"name":"  "}"""));
        Assert.Contains("歌单名称", Field(create, "error"));

        var songs = Parse(await bag.CallAsync("get_playlist_songs", """{"playlist_id":999}"""));
        Assert.Contains("未找到", Field(songs, "error"));
    }

    // ── 统计 / 最近 ─────────────────────────────────────────────────────────

    [Fact]
    public async Task GetListeningStatsReturnsTopSongsWithPlayCounts()
    {
        using var bag = new ToolBag();
        int first = SeedSong(bag.Test, "第一首", "A");
        int second = SeedSong(bag.Test, "第二首", "B");
        SeedHistory(bag.Test, first, 1_700_000_000_000, playCount: 5);
        SeedHistory(bag.Test, second, 1_700_000_100_000, playCount: 2);

        var result = Parse(await bag.CallAsync("get_listening_stats", """{"top_n":5}"""));

        Assert.True(result["success"]!.GetValue<bool>());
        List<string> rows = Rows(result, "songs");
        Assert.Equal(2, rows.Count);
        Assert.Contains("第一首|A|5", rows[0]);
        Assert.Equal(7, result["total_plays"]!.GetValue<int>());
    }

    [Fact]
    public async Task GetRecentSongsReturnsNewestFirst()
    {
        using var bag = new ToolBag();
        int older = SeedSong(bag.Test, "老歌");
        int newer = SeedSong(bag.Test, "新歌");
        SeedHistory(bag.Test, older, 1_700_000_000_000);
        SeedHistory(bag.Test, newer, 1_700_100_000_000);

        var result = Parse(await bag.CallAsync("get_recent_songs", """{"limit":5}"""));

        List<string> rows = Rows(result, "songs");
        Assert.Equal(2, rows.Count);
        Assert.Contains("|新歌|", rows[0]);
        Assert.Contains("|老歌|", rows[1]);
    }

    // ── 装配工厂 ────────────────────────────────────────────────────────────

    [Fact]
    public async Task LocalCommandsReuseToolsWithoutCallingLlm()
    {
        using var bag = new ToolBag();
        int songId = SeedSong(bag.Test, "夜航西飞", "陈粒");
        Song song = (await bag.Library.GetSongAsync(songId))!;
        bag.Playback.SetState(new[] { song }, 0, playing: true, position: 5);
        var chat = new FakeChatClient(new Queue<LlmResponse>());

        AgentService agent = AiAgentFactory.Create(
            chat, bag.Library, bag.History, bag.Stats, bag.Playback, bag.Playlists, bag.Favorites,
            settingsProvider: () => new AppSettings());

        ChatMessage paused = (await agent.TryLocalCommandAsync("暂停一下"))!;
        Assert.Equal("已暂停播放", paused.Content);
        Assert.False(bag.Playback.Snapshot.IsPlaying);

        ChatMessage current = (await agent.TryLocalCommandAsync("现在在放什么"))!;
        Assert.Contains("夜航西飞", current.Content);

        ChatMessage searched = (await agent.TryLocalCommandAsync("搜索夜航"))!;
        Assert.Contains("找到 1 首", searched.Content);
        Assert.Single(searched.SongCards);

        // 本地指令全部走工厂注入的 searchSongs/tool 表，一次 LLM 都不该发。
        Assert.Equal(0, chat.CallCount);
    }

    [Fact]
    public void ResolveCurrentConfigPrefersNamedThenLegacy()
    {
        var legacy = AiAgentFactory.ResolveCurrentConfig(new AppSettings
        {
            AiEndpoint = "https://api.example.com/v1",
            AiApiKey = "sk-legacy",
            AiModel = "legacy-model",
        });
        Assert.Equal("https://api.example.com/v1", legacy.ApiUrl);
        Assert.Equal("sk-legacy", legacy.ApiKey);
        Assert.Equal("legacy-model", legacy.Model);
        Assert.True(legacy.Enabled);

        var settings = new AppSettings
        {
            AiConfigs = new[]
            {
                new LlmConfig { Name = "备用", ApiKey = "sk-b", Provider = "deepseek", Enabled = true },
                new LlmConfig { Name = "当前", ApiKey = "sk-cur", Provider = "qwen", Enabled = true },
            },
            AiCurrentConfigName = "当前",
        };
        LlmConfig current = AiAgentFactory.ResolveCurrentConfig(settings);
        Assert.Equal("当前", current.Name);
        Assert.Equal("sk-cur", current.ApiKey);

        // 名字对不上时退到第一个启用项，而不是崩。
        var renamed = AiAgentFactory.ResolveCurrentConfig(settings with { AiCurrentConfigName = "不存在" });
        Assert.Equal("备用", renamed.Name);
    }

    [Fact]
    public async Task FactoryWiresChatConfigToolsAndLibrarySnapshot()
    {
        using var bag = new ToolBag();
        SeedSong(bag.Test, "夜航西飞", "陈粒");
        var chat = new FakeChatClient(new Queue<LlmResponse>(new[]
        {
            new LlmResponse(ToolCalls: new[]
            {
                new ToolCall("c1", "function", "search_music", """{"keyword":"夜航"}"""),
            }),
            new LlmResponse("找到啦~"),
        }));
        var settings = new AppSettings
        {
            AiEndpoint = "https://api.example.com/v1",
            AiApiKey = "sk-test",
            AiModel = "test-model",
            AiMaxToolRounds = 5,
        };

        AgentService agent = AiAgentFactory.Create(
            chat, bag.Library, bag.History, bag.Stats, bag.Playback, bag.Playlists, bag.Favorites,
            settingsProvider: () => settings);
        ChatMessage reply = await agent.SendMessageAsync("帮我搜一下夜航");

        Assert.Equal("找到啦~", reply.Content);
        Assert.Equal("sk-test", chat.Configs[0].ApiKey);
        Assert.Equal("test-model", chat.Configs[0].Model);
        Assert.Contains(chat.ToolSets[0]!, definition => definition.Name == "search_music");
        Assert.Contains(agent.History, message => message.Role == "tool" && message.Content.Contains("夜航西飞"));
        Assert.Contains(agent.History, message => message.Role == "system" && message.Content.StartsWith("[音乐库]"));
    }

    [Fact]
    public async Task FactoryPassesFallbackConfigsAndHonoursToolRoundLimit()
    {
        using var bag = new ToolBag();
        SeedSong(bag.Test, "夜航西飞", "陈粒");
        var chat = new FakeChatClient(new Queue<LlmResponse>(new[]
        {
            new LlmResponse(ToolCalls: new[] { new ToolCall("c1", "function", "get_current_song", "{}") }),
        }));
        var settings = new AppSettings
        {
            AiMaxToolRounds = 1,
            AiConfigs = new[]
            {
                new LlmConfig { Name = "主", ApiKey = "sk-main", ApiUrl = "https://main/v1", Enabled = true },
                new LlmConfig
                {
                    Name = "备用", ApiKey = "sk-backup", ApiUrl = "https://backup/v1",
                    Enabled = true, FallbackEnabled = true,
                },
            },
            AiCurrentConfigName = "主",
        };

        AgentService agent = AiAgentFactory.Create(
            chat, bag.Library, bag.History, bag.Stats, bag.Playback, bag.Playlists, bag.Favorites,
            settingsProvider: () => settings);
        ChatMessage reply = await agent.SendMessageAsync("现在在放什么");

        // AiMaxToolRounds=1：跑完一轮工具就收尾，不会再发起第二次 LLM 调用。
        Assert.Equal("操作步骤过多，已停止执行。请尝试简化你的请求。", reply.Content);
        Assert.Equal(1, chat.CallCount);
        Assert.Equal("sk-main", chat.Configs[0].ApiKey);
        Assert.Contains(chat.Fallbacks[0]!, config => config.Name == "备用");
    }

    [Fact]
    public async Task FactoryInjectsMemoryOnlyWhenEnabledAndNotEmpty()
    {
        using var bag = new ToolBag();
        SeedSong(bag.Test, "夜航西飞", "陈粒");
        var memory = new FakeMemoryStore(new[]
        {
            new ChatMemoryItem("m1", Content: "喜欢雨天听陈粒", Importance: 8),
        });

        AgentService enabled = AiAgentFactory.Create(
            new FakeChatClient(new Queue<LlmResponse>(new[] { new LlmResponse("好呀") })),
            bag.Library, bag.History, bag.Stats, bag.Playback, bag.Playlists, bag.Favorites,
            settingsProvider: () => new AppSettings { AiMemoryEnabled = true },
            memoryStore: () => memory);
        await enabled.SendMessageAsync("在吗");
        Assert.Contains(enabled.History, message =>
            message.Role == "system" && message.Content.StartsWith("[记忆]") && message.Content.Contains("喜欢雨天"));

        AgentService disabled = AiAgentFactory.Create(
            new FakeChatClient(new Queue<LlmResponse>(new[] { new LlmResponse("好呀") })),
            bag.Library, bag.History, bag.Stats, bag.Playback, bag.Playlists, bag.Favorites,
            settingsProvider: () => new AppSettings { AiMemoryEnabled = false },
            memoryStore: () => memory);
        await disabled.SendMessageAsync("在吗");
        Assert.DoesNotContain(disabled.History, message =>
            message.Role == "system" && message.Content.StartsWith("[记忆]"));
    }

    // ── 测试替身 ────────────────────────────────────────────────────────────

    private sealed class FakePlaybackService : IPlaybackService
    {
        public List<(IReadOnlyList<Song> Songs, int StartIndex)> PlayCalls { get; } = new();
        public List<double> SeekCalls { get; } = new();
        public List<float> VolumeCalls { get; } = new();
        public int NextCalls { get; private set; }
        public int PreviousCalls { get; private set; }
        public int ClearQueueCalls { get; private set; }

        public PlaybackSnapshot Snapshot { get; private set; } = new();

        public event EventHandler<PlaybackSnapshot>? Changed;

        public void SetState(IReadOnlyList<Song> queue, int index, bool playing, double position = 0)
        {
            var list = queue.ToList();
            Snapshot = Snapshot with
            {
                Queue = list,
                CurrentIndex = index,
                CurrentSong = index >= 0 && index < list.Count ? list[index] : null,
                IsPlaying = playing,
                PositionSeconds = position,
            };
            Changed?.Invoke(this, Snapshot);
        }

        public void SetMode(PlayMode mode) => Snapshot = Snapshot with { Mode = mode };

        public Task PlayAsync(IReadOnlyList<Song> songs, int startIndex, CancellationToken ct = default)
        {
            PlayCalls.Add((songs, startIndex));
            var list = songs.ToList();
            int index = list.Count == 0 ? -1 : Math.Clamp(startIndex, 0, list.Count - 1);
            Snapshot = Snapshot with
            {
                Queue = list,
                CurrentIndex = index,
                CurrentSong = index >= 0 ? list[index] : null,
                IsPlaying = list.Count > 0,
                PositionSeconds = 0,
            };
            Changed?.Invoke(this, Snapshot);
            return Task.CompletedTask;
        }

        public void TogglePlayPause()
        {
            Snapshot = Snapshot with { IsPlaying = !Snapshot.IsPlaying };
            Changed?.Invoke(this, Snapshot);
        }

        public void Next() => NextCalls++;

        public void Previous() => PreviousCalls++;

        public void SeekTo(double seconds)
        {
            SeekCalls.Add(seconds);
            Snapshot = Snapshot with { PositionSeconds = seconds };
        }

        public void CycleMode() { }

        public void SetVolume(float volume)
        {
            float clamped = Math.Clamp(volume, 0f, 1f);
            VolumeCalls.Add(clamped);
            Snapshot = Snapshot with { Volume = clamped };
        }

        public void SetSurfaceVisible(bool visible) { }

        public void StartSleepTimer(int minutes, bool stopAfterSong, bool fadeOut) { }

        public void CancelSleepTimer() { }

        public void SetEqualizer(bool enabled, IReadOnlyList<double> gains) { }

        public void SetSoundEffects(SoundEffectsSettings settings) { }

        public void PlayAt(int index)
        {
            Snapshot = Snapshot with
            {
                CurrentIndex = index,
                CurrentSong = index >= 0 && index < Snapshot.Queue.Count ? Snapshot.Queue[index] : null,
            };
        }

        public void RemoveFromQueue(int songId) { }

        public void ClearQueue()
        {
            ClearQueueCalls++;
            Snapshot = Snapshot with
            {
                Queue = Array.Empty<Song>(),
                CurrentIndex = -1,
                CurrentSong = null,
                IsPlaying = false,
            };
        }

        public bool MoveInQueue(int from, int to) => false;

        public List<(Song Song, bool NextUp)> EnqueueCalls { get; } = new();

        /// <summary>原生队列追加（Android PlayQueue.addNext/addToEnd）：空队列返回 false 由工具退化为起播。</summary>
        public bool Enqueue(Song song, bool nextUp)
        {
            if (Snapshot.CurrentSong is null) return false;
            EnqueueCalls.Add((song, nextUp));
            var queue = Snapshot.Queue.ToList();
            int at = nextUp
                ? Math.Clamp(Snapshot.CurrentIndex + 1, 0, queue.Count)
                : queue.Count;
            queue.Insert(at, song);
            Snapshot = Snapshot with { Queue = queue };
            Changed?.Invoke(this, Snapshot);
            return true;
        }

        public void Dispose() { }
    }

    private sealed class FakeChatClient : IAiChatClient
    {
        private readonly Queue<LlmResponse> _responses;

        public FakeChatClient(Queue<LlmResponse> responses) => _responses = responses;

        public List<LlmConfig> Configs { get; } = new();
        public List<IReadOnlyList<ToolDefinition>?> ToolSets { get; } = new();
        public List<IReadOnlyList<LlmConfig>?> Fallbacks { get; } = new();
        public int CallCount { get; private set; }

        public Task<LlmResponse> ChatAsync(
            LlmConfig config,
            IReadOnlyList<ChatMessage> messages,
            IReadOnlyList<ToolDefinition>? tools = null,
            Action<LlmStreamDelta>? onDelta = null,
            IReadOnlyList<LlmConfig>? fallbacks = null,
            CancellationToken ct = default)
        {
            CallCount++;
            Configs.Add(config);
            ToolSets.Add(tools);
            Fallbacks.Add(fallbacks);
            LlmResponse response = _responses.Count > 0 ? _responses.Dequeue() : new LlmResponse("(没有更多脚本)");
            return Task.FromResult(response);
        }

        public Task<bool> TestConnectionAsync(LlmConfig config, CancellationToken ct = default) =>
            Task.FromResult(true);

        public Task<IReadOnlyList<string>> ListModelsAsync(LlmConfig config, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
    }

    private sealed class FakeMemoryStore(IReadOnlyList<ChatMemoryItem> items) : IAiMemoryStore
    {
        public IReadOnlyList<ChatMemoryItem> Items { get; } = items;

        public string PromptText => ChatMemoryRules.RenderAgentMemory(Items);

        public Task LoadAsync(CancellationToken ct = default) => Task.CompletedTask;

        public Task<bool> AddAsync(
            string content,
            string category = ChatMemoryRules.CategoryPreference,
            int importance = ChatMemoryRules.DefaultImportance,
            CancellationToken ct = default) => Task.FromResult(false);

        public Task RemoveAsync(string id, CancellationToken ct = default) => Task.CompletedTask;

        public Task ClearAsync(CancellationToken ct = default) => Task.CompletedTask;

        public Task<int> ImportTextAsync(string text, CancellationToken ct = default) => Task.FromResult(0);

        public Task<int> AbsorbExtractionAsync(string raw, CancellationToken ct = default) => Task.FromResult(0);

        public bool Record(string role, string content) => false;

        public void DropPending() { }

        public Task<int> ExtractWithAsync(
            Func<string, string, CancellationToken, Task<string>> ask,
            CancellationToken ct = default) => Task.FromResult(0);

        public string ExportText() => "[]";
    }
}
