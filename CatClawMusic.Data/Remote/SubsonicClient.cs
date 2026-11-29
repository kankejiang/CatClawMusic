using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Models;

namespace CatClawMusic.Data.Remote;

/// <summary>
/// Subsonic / OpenSubsonic（Navidrome）客户端。认证参数走 query，数组/单对象两种响应都兼容。
/// </summary>
public sealed class SubsonicClient : IDisposable
{
    private readonly ConnectionProfile _profile;
    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly string _salt;
    private readonly string _token;

    public SubsonicClient(ConnectionProfile profile, HttpClient? http = null, string? salt = null)
    {
        _profile = profile;
        _ownsHttp = http is null;
        _http = http ?? new HttpClient();
        _salt = salt ?? Guid.NewGuid().ToString("N")[..12];
        _token = Md5Hex(profile.Password + _salt);
    }

    public async Task<RemoteTestResult> PingAsync(CancellationToken ct = default)
    {
        try
        {
            var root = await RequestAsync("ping.view", ct).ConfigureAwait(false);
            string type = Str(root, "type");
            string version = Str(root, "serverVersion");
            string message = string.Join(' ', new[] { type, version }.Where(s => s.Length > 0));
            return new RemoteTestResult(true, message.Length == 0 ? "subsonic ok" : message);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException or SubsonicException)
        {
            return new RemoteTestResult(false, ex.Message);
        }
    }

    public async Task<IReadOnlyList<RemoteTrack>> GetAllTracksAsync(
        IProgress<(int Albums, int Tracks)>? progress = null,
        CancellationToken ct = default)
    {
        var albums = new List<string>();
        for (int page = 0; page < 50; page++)
        {
            var root = await RequestAsync(
                $"getAlbumList2.view?type=alphabeticalByArtist&size=200&offset={page * 200}", ct)
                .ConfigureAwait(false);
            var list = Obj(Obj(root, "albumList2"), "album");
            var pageAlbums = Objects(list);
            if (pageAlbums.Count == 0) break;
            foreach (var album in pageAlbums)
            {
                string id = Str(album, "id");
                if (id.Length > 0) albums.Add(id);
            }
            if (pageAlbums.Count < 200) break;
        }

        var tracks = new List<RemoteTrack>();
        using var gate = new SemaphoreSlim(8, 8);
        var tasks = albums.Select(async albumId =>
        {
            await gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                return await AlbumTracksAsync(albumId, ct).ConfigureAwait(false);
            }
            catch (Exception)
            {
                return Array.Empty<RemoteTrack>();
            }
            finally
            {
                gate.Release();
            }
        }).ToArray();
        var batches = await Task.WhenAll(tasks).ConfigureAwait(false);
        foreach (var batch in batches)
        {
            foreach (var track in batch)
            {
                if (track.RemoteId.Length > 0 && !tracks.Any(t => t.RemoteId == track.RemoteId))
                    tracks.Add(track);
            }
        }
        progress?.Report((albums.Count, tracks.Count));
        return tracks;
    }

    public async Task<IReadOnlyList<RemoteTrack>> AlbumTracksAsync(string albumId, CancellationToken ct = default)
    {
        var root = await RequestAsync($"getAlbum.view?id={Uri.EscapeDataString(albumId)}", ct).ConfigureAwait(false);
        var album = Obj(root, "album");
        return Objects(Obj(album, "song")).Select(track => Track(track)).ToList();
    }

    public string StreamUrl(string trackId) => ApiUrl($"stream.view?id={Uri.EscapeDataString(trackId)}");

    /// <summary>
    /// Navidrome/OpenSubsonic 歌词。返回三种形态：
    /// lyricsList.structuredLyrics.line[]（毫秒时间轴）、lyricsList.lyrics.value、lyrics.value。
    /// 结构化行统一转成 LRC，交给本地解析器，避免在 Data 层再造一种歌词格式。
    /// </summary>
    public async Task<string?> LyricsAsync(string trackId, CancellationToken ct = default)
    {
        try
        {
            var root = await RequestAsync(
                $"getLyricsBySongId.view?id={Uri.EscapeDataString(trackId)}", ct).ConfigureAwait(false);
            return ParseLyrics(root);
        }
        catch (Exception) when (ct.IsCancellationRequested is false)
        {
            return null;
        }
    }

    internal static string? ParseLyrics(JsonElement root)
    {
        var list = Obj(root, "lyricsList");
        var structured = ObjectsAt(list, "structuredLyrics").FirstOrDefault();
        var lines = structured.ValueKind == JsonValueKind.Object
            ? ObjectsAt(structured, "line")
            : Array.Empty<JsonElement>();
        if (lines.Count > 0)
        {
            var builder = new StringBuilder();
            foreach (var line in lines)
            {
                string value = Str(line, "value");
                if (value.Length == 0) continue;
                long start = Long(line, "start");
                if (start <= 0) start = Long(line, "startTime");
                if (builder.Length > 0) builder.Append('\n');
                builder.Append('[').Append(LrcTimestamp(start)).Append(']').Append(value);
            }
            if (builder.Length > 0) return builder.ToString();
        }

        var inline = ObjectsAt(list, "lyrics").FirstOrDefault();
        string value2 = inline.ValueKind == JsonValueKind.Object ? Str(inline, "value") : "";
        if (value2.Length > 0) return value2;
        string value3 = Str(Obj(root, "lyrics"), "value");
        return value3.Length > 0 ? value3 : null;
    }

    /// <summary>取对象的子字段，并把数组/单对象都摊成列表。</summary>
    private static IReadOnlyList<JsonElement> ObjectsAt(JsonElement? parent, string key)
    {
        if (parent is not { } value || value.ValueKind != JsonValueKind.Object) return Array.Empty<JsonElement>();
        return value.TryGetProperty(key, out var child) ? Objects(child) : Array.Empty<JsonElement>();
    }

    private static string LrcTimestamp(long milliseconds)
    {
        long total = Math.Max(0, milliseconds);
        long minutes = total / 60_000;
        long seconds = total / 1_000 % 60;
        long millis = total % 1_000;
        return $"{minutes:00}:{seconds:00}.{millis:000}";
    }

    public string? CoverUrl(string? coverArtId) =>
        string.IsNullOrWhiteSpace(coverArtId)
            ? null
            : ApiUrl($"getCoverArt.view?id={Uri.EscapeDataString(coverArtId)}");

    public string ApiUrl(string endpointWithQuery)
    {
        string separator = endpointWithQuery.Contains('?') ? "&" : "?";
        string auth =
            $"u={Uri.EscapeDataString(_profile.UserName)}&t={_token}&s={_salt}" +
            $"&v={Uri.EscapeDataString(_profile.ApiVersion ?? "1.16.1")}" +
            $"&c={Uri.EscapeDataString(_profile.ClientName ?? "CatClawMusic")}&f=json";
        return $"{_profile.BaseUrl()}/rest/{endpointWithQuery}{separator}{auth}";
    }

    private async Task<JsonElement> RequestAsync(string endpointWithQuery, CancellationToken ct)
    {
        string url = ApiUrl(endpointWithQuery);
        using var response = await _http.GetAsync(url, ct).ConfigureAwait(false);
        string body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new RemoteHttpException((int)response.StatusCode, url);
        using var document = JsonDocument.Parse(body);
        var root = document.RootElement.TryGetProperty("subsonic-response", out var responseElement)
            ? responseElement
            : throw new SubsonicException("不是 Subsonic 响应");
        string status = Str(root, "status");
        if (status != "ok")
        {
            string type = Obj(root, "error") is { } error ? Str(error, "type") : "";
            string message = Obj(root, "error") is { } error2 ? Str(error2, "message") : "";
            throw new SubsonicException($"subsonic {type} {message}".Trim());
        }
        return root.Clone();
    }

    private RemoteTrack Track(JsonElement o)
    {
        string remoteId = Str(o, "id");
        string coverId = Str(o, "coverArt");
        return new RemoteTrack(
            RemoteId: remoteId,
            Title: Str(o, "title"),
            Artist: Str(o, "artist"),
            Album: Str(o, "album"),
            DurationSeconds: Int(o, "duration"),
            StreamUrl: StreamUrl(remoteId),
            CoverArtUrl: CoverUrl(coverId),
            SizeBytes: Long(o, "size"),
            BitrateKbps: Int(o, "bitRate"));
    }

    private static JsonElement? Obj(JsonElement parent, string key) =>
        parent.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.Object ? value : null;

    private static JsonElement? Obj(JsonElement? parent, string key) =>
        parent is { } value ? Obj(value, key) : null;

    /// <summary>数组 / 单对象都归一成列表；Subsonic 只有一项时会退化成对象。</summary>
    private static IReadOnlyList<JsonElement> Objects(JsonElement? value)
    {
        if (value is null) return Array.Empty<JsonElement>();
        if (value.Value.ValueKind == JsonValueKind.Array)
            return value.Value.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Object).ToList();
        if (value.Value.ValueKind == JsonValueKind.Object) return new[] { value.Value };
        return Array.Empty<JsonElement>();
    }

    private static string Str(JsonElement parent, string key) =>
        parent.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? ""
            : "";

    private static string Str(JsonElement? parent, string key) =>
        parent is { } value ? Str(value, key) : "";

    private static int Int(JsonElement parent, string key) =>
        parent.TryGetProperty(key, out var value) && value.TryGetInt32(out int parsed) ? parsed : 0;

    private static long Long(JsonElement parent, string key) =>
        parent.TryGetProperty(key, out var value) && value.TryGetInt64(out long parsed) ? parsed : 0;

    private static string Md5Hex(string value)
    {
        byte[] bytes = MD5.HashData(Encoding.UTF8.GetBytes(value));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    public void Dispose()
    {
        if (_ownsHttp) _http.Dispose();
    }

    private sealed class SubsonicException(string message) : IOException(message);

    private sealed class RemoteHttpException(int statusCode, string url)
        : IOException($"HTTP {statusCode} for {url}")
    {
        public int StatusCode { get; } = statusCode;
    }
}
