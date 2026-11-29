using System.Text.Json;
using System.Text.Json.Nodes;

namespace CatClawMusic.Core.Plugins;

/// <summary>
/// v2 协议各方法的**参数与返回值形状**（第 3 层：信封里装什么）。
///
/// 对齐 Android <c>PluginPayloads.kt</c> 与 C# <c>IOnlineMusicPlugin</c> 的签名
/// （<c>SearchAsync(kw, page=1, pageSize=8)</c>、<c>GetPlayUrlAsync(song, quality=0)</c>、
/// <c>GetLyricsWithRomaAsync</c> 的 (Lrc, TLrc, RLrc) 三流）。
///
/// 形状不定下来，插件作者与宿主就会各自猜一套 —— 而「猜错」的症状是**空结果**，
/// 不是报错（宿主说「没搜到」，作者说「我明明返回了」）。顺手钉死几个易错点：
/// <list type="bullet">
/// <item>页码从 <see cref="FirstPage"/>=1 开始（从 0 开始会让第一页永远空）；</item>
/// <item>取流结果既可能是裸字符串，也可能被包成 <c>{"url": …}</c>，两种都认；</item>
/// <item>歌词三流是 <c>lrc</c>/<c>tlrc</c>/<c>rlrc</c>，也接受 lx-music 的别名
///   <c>translation</c>/<c>roma</c>；</item>
/// <item>歌单条目缺 <c>id</c> 直接丢弃（没有 id 的条目无法再取歌曲列表）。</item>
/// </list>
/// </summary>
public static class PluginPayloads
{
    /// <summary>C# <c>SearchAsync</c> 的页码约定：第一页是 1。</summary>
    public const int FirstPage = 1;

    public const int DefaultSearchPageSize = 8;
    public const int DefaultPlaylistPageSize = 50;

    /// <summary>页码下限钳制：插件收到 0 页会返回空数组，宿主侧先钳掉。</summary>
    public static int NormalizePage(int page) => Math.Max(FirstPage, page);

    /// <summary>页大小下限钳制。</summary>
    public static int NormalizePageSize(int pageSize) => Math.Max(1, pageSize);

    public static JsonObject SearchParams(
        string keyword,
        int page = FirstPage,
        int pageSize = DefaultSearchPageSize) => new()
        {
            ["keyword"] = keyword ?? "",
            ["page"] = NormalizePage(page),
            ["page_size"] = NormalizePageSize(pageSize),
        };

    /// <summary>取流参数。<c>extra</c> 常放平台侧关键 id（如网易云 songId 与 albumId 不同），丢了就取不到直链。</summary>
    public static JsonObject PlayUrlParams(PluginRpcSong song, int quality = 0)
    {
        ArgumentNullException.ThrowIfNull(song);
        var parameters = new JsonObject
        {
            ["id"] = song.Id,
            ["platform"] = song.Platform,
            ["quality"] = quality,
        };
        if (song.Extra is { Count: > 0 })
        {
            var extra = new JsonObject();
            foreach ((string key, string value) in song.Extra) extra[key] = value;
            parameters["extra"] = extra;
        }
        return parameters;
    }

    public static JsonObject LyricsParams(PluginRpcSong song)
    {
        ArgumentNullException.ThrowIfNull(song);
        return new JsonObject
        {
            ["id"] = song.Id,
            ["platform"] = song.Platform,
            ["title"] = song.Title,
            ["artist"] = song.Artist,
            ["duration_ms"] = song.DurationMs,
        };
    }

    public static JsonObject PlaylistsParams(string? category = null)
    {
        var parameters = new JsonObject();
        if (!string.IsNullOrWhiteSpace(category)) parameters["category"] = category.Trim();
        return parameters;
    }

    public static JsonObject PlaylistSongsParams(
        string playlistId,
        int page = FirstPage,
        int pageSize = DefaultPlaylistPageSize) => new()
        {
            ["playlist_id"] = playlistId ?? "",
            ["page"] = NormalizePage(page),
            ["page_size"] = NormalizePageSize(pageSize),
        };

    /// <summary>
    /// 取直链的返回值：裸字符串，或 <c>{"url": …}</c>。
    /// 空串、null、只有空白都算「没取到」—— 返回空串当 URL 会让播放器静默失败。
    /// </summary>
    public static string? PlayUrlFrom(JsonNode? result)
    {
        string? raw = result switch
        {
            JsonValue value when value.GetValueKind() == JsonValueKind.String => value.GetValue<string>(),
            JsonObject obj when obj["url"] is JsonValue url && url.GetValueKind() == JsonValueKind.String
                => url.GetValue<string>(),
            _ => null,
        };
        string? trimmed = raw?.Trim();
        return string.IsNullOrEmpty(trimmed) ? null : trimmed;
    }

    /// <summary>
    /// 三流歌词。任一流缺失就是 null（歌词解析按「没有这一流」处理）。
    /// </summary>
    public sealed record LyricsStreams(string? Lrc, string? Translation, string? Roma)
    {
        public bool IsEmpty =>
            string.IsNullOrWhiteSpace(Lrc) &&
            string.IsNullOrWhiteSpace(Translation) &&
            string.IsNullOrWhiteSpace(Roma);

        /// <summary>作为候选歌词正文的那一流：主歌词优先，其次翻译，最后罗马音。</summary>
        public string? PrimaryText => Lrc ?? Translation ?? Roma;
    }

    /// <summary>
    /// 取歌词的返回值：<c>{"lrc": …, "tlrc": …, "rlrc": …}</c>，或整段就是歌词文本的裸字符串。
    /// 三流都没有（或只有空白）返回 null。
    /// </summary>
    public static LyricsStreams? LyricsFrom(JsonNode? result)
    {
        LyricsStreams? streams = result switch
        {
            JsonValue value when value.GetValueKind() == JsonValueKind.String =>
                new LyricsStreams(Text(value.GetValue<string>()), null, null),
            JsonObject obj => new LyricsStreams(
                Text(Str(obj, "lrc")),
                Text(Str(obj, "tlrc") ?? Str(obj, "translation")),
                Text(Str(obj, "rlrc") ?? Str(obj, "roma"))),
            _ => null,
        };
        return streams is null || streams.IsEmpty ? null : streams;
    }

    /// <summary>歌单列表条目：<c>OnlinePlaylist</c> 的可序列化子集（id / name / cover_url / count）。</summary>
    public sealed record PluginRpcPlaylist(
        string Id,
        string Name = "",
        string CoverUrl = "",
        int Count = 0)
    {
        public JsonObject ToJson() => new()
        {
            ["id"] = Id,
            ["name"] = Name,
            ["cover_url"] = CoverUrl,
            ["count"] = Count,
        };

        public static PluginRpcPlaylist? FromJson(JsonNode? node)
        {
            if (node is not JsonObject obj) return null;
            string? id = Str(obj, "id");
            if (string.IsNullOrWhiteSpace(id)) return null;
            return new PluginRpcPlaylist(
                id,
                Str(obj, "name") ?? "",
                Str(obj, "cover_url") ?? "",
                Int(obj, "count") ?? 0);
        }

        public static IReadOnlyList<PluginRpcPlaylist> ListFrom(JsonNode? node) =>
            node is JsonArray array
                ? array.Select(FromJson).Where(item => item is not null).Cast<PluginRpcPlaylist>().ToList()
                : Array.Empty<PluginRpcPlaylist>();
    }

    /// <summary>插件把数字也写成字符串的情况很常见（Kotlin 侧 <c>intOrNullSafe</c> 同逻辑）。</summary>
    public static int? IntOrNull(JsonNode? node) => node switch
    {
        null => null,
        JsonValue value when value.TryGetValue(out int number) => number,
        JsonValue value when value.GetValueKind() == JsonValueKind.String &&
                              int.TryParse(value.GetValue<string>(), out int parsed) => parsed,
        _ => null,
    };

    private static int? Int(JsonObject obj, string key) => IntOrNull(obj[key]);

    private static string? Str(JsonObject obj, string key) =>
        obj[key] is JsonValue value && value.GetValueKind() == JsonValueKind.String
            ? value.GetValue<string>()
            : null;

    private static string? Text(string? raw)
    {
        string? trimmed = raw?.Trim();
        return string.IsNullOrEmpty(trimmed) ? null : raw;
    }
}
