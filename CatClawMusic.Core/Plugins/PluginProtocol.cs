using System.Text.Json;
using System.Text.Json.Nodes;

namespace CatClawMusic.Core.Plugins;

/// <summary>插件协议 v2 的换行分隔 JSON（JSON-RPC 风格）报文层。</summary>
public static class PluginProtocol
{
    public const int Version = 2;
    public const string MethodInitialize = "initialize";
    public const string MethodShutdown = "shutdown";
    public const string MethodSearch = "search";
    public const string MethodGetPlayUrl = "get_play_url";
    public const string MethodGetLyrics = "get_lyrics";
    public const string MethodGetPlaylists = "get_playlists";
    public const string MethodGetPlaylistSongs = "get_playlist_songs";

    public const int ErrParse = -32700;
    public const int ErrMethodNotFound = -32601;
    public const int ErrInvalidParams = -32602;
    public const int ErrPlugin = -32000;

    public static string EncodeRequest(int id, string method, JsonObject? parameters = null) =>
        new JsonObject
        {
            ["protocol"] = Version,
            ["id"] = id,
            ["method"] = method,
            ["params"] = parameters ?? new JsonObject(),
        }.ToJsonString();

    public static PluginRpcRequest? DecodeRequest(string line)
    {
        try
        {
            var obj = JsonNode.Parse(line) as JsonObject;
            string? method = obj?["method"]?.GetValue<string>();
            if (obj is null || method is null) return null;
            return new PluginRpcRequest(
                obj["protocol"]?.GetValue<int>() ?? 0,
                obj["id"]?.GetValue<int>() ?? 0,
                method,
                obj["params"] as JsonObject ?? new JsonObject());
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static string EncodeResult(int id, JsonNode result) => new JsonObject
    {
        ["protocol"] = Version,
        ["id"] = id,
        ["result"] = result,
    }.ToJsonString();

    public static string EncodeError(int id, int code, string message, bool retryable = false) => new JsonObject
    {
        ["protocol"] = Version,
        ["id"] = id,
        ["error"] = new JsonObject
        {
            ["code"] = code,
            ["message"] = message,
            ["retryable"] = retryable,
        },
    }.ToJsonString();

    public static PluginRpcResponse? DecodeResponse(string line)
    {
        try
        {
            var obj = JsonNode.Parse(line) as JsonObject;
            if (obj is null) return null;
            var error = obj["error"] as JsonObject;
            if (error is not null)
            {
                return new PluginRpcResponse(
                    obj["id"]?.GetValue<int>() ?? 0,
                    null,
                    error["code"]?.GetValue<int>() ?? ErrPlugin,
                    error["message"]?.GetValue<string>() ?? "",
                    error["retryable"]?.GetValue<bool>() ?? false);
            }
            if (!obj.ContainsKey("result")) return null;
            return new PluginRpcResponse(
                obj["id"]?.GetValue<int>() ?? 0,
                obj["result"],
                null,
                "",
                false);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static bool Negotiate(int pluginProtocol) => pluginProtocol == Version;
}

public sealed record PluginRpcRequest(int Protocol, int Id, string Method, JsonObject Params);

public sealed record PluginRpcResponse(
    int Id,
    JsonNode? Result,
    int? ErrorCode,
    string ErrorMessage,
    bool Retryable)
{
    public bool IsError => ErrorCode is not null;
}

/// <summary>跨进程的在线歌曲子集，RemoteId = platform:id。</summary>
public sealed record PluginRpcSong(
    string Id,
    string Platform,
    string Title,
    string Artist = "",
    string Album = "",
    long DurationMs = 0,
    string CoverUrl = "",
    IReadOnlyDictionary<string, string>? Extra = null)
{
    public string RemoteId => Platform + ":" + Id;

    public JsonObject ToJson()
    {
        var obj = new JsonObject
        {
            ["id"] = Id,
            ["platform"] = Platform,
            ["title"] = Title,
            ["artist"] = Artist,
            ["album"] = Album,
            ["duration_ms"] = DurationMs,
            ["cover_url"] = CoverUrl,
        };
        if (Extra is { Count: > 0 })
        {
            var extra = new JsonObject();
            foreach (var (key, value) in Extra) extra[key] = value;
            obj["extra"] = extra;
        }
        return obj;
    }

    public static PluginRpcSong? FromJson(JsonNode? node)
    {
        if (node is not JsonObject obj) return null;
        string id = obj["id"]?.GetValue<string>() ?? "";
        if (id.Length == 0) return null;
        var extra = new Dictionary<string, string>(StringComparer.Ordinal);
        if (obj["extra"] is JsonObject extraObj)
        {
            foreach (var (key, value) in extraObj)
                if (value is JsonValue v && v.GetValueKind() == JsonValueKind.String)
                    extra[key] = v.GetValue<string>();
        }
        return new PluginRpcSong(
            id,
            obj["platform"]?.GetValue<string>() ?? "",
            obj["title"]?.GetValue<string>() ?? "",
            obj["artist"]?.GetValue<string>() ?? "",
            obj["album"]?.GetValue<string>() ?? "",
            obj["duration_ms"]?.GetValue<long>() ?? 0,
            obj["cover_url"]?.GetValue<string>() ?? "",
            extra);
    }

    public static IReadOnlyList<PluginRpcSong> ListFrom(JsonNode? node) =>
        node is JsonArray array
            ? array.Select(FromJson).Where(s => s is not null).Cast<PluginRpcSong>().ToList()
            : Array.Empty<PluginRpcSong>();
}
