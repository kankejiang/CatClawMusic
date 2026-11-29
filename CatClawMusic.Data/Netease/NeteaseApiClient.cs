using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CatClawMusic.Core.Abstractions;

namespace CatClawMusic.Data.Netease;

/// <summary>
/// 网易云公开网页接口 + 登录态接口。搜索/歌单/歌词/私人 FM 匿名可用；
/// 播放取链优先带登录 cookie，失败时退回 song/media 外链。
/// 所有网络失败收敛到 <see cref="LastError"/>，在线音乐接口失败不应让整页崩掉。
/// </summary>
public sealed class NeteaseApiClient : IDisposable
{
    private const string UserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) " +
        "Chrome/124.0 Safari/537.36";
    private const string AnonymousCookie = "os=pc; appver=8.9.70";

    private readonly HttpClient _http;
    private readonly bool _ownsHttp;

    public NeteaseApiClient(HttpClient? http = null)
    {
        _ownsHttp = http is null;
        _http = http ?? new HttpClient(new HttpClientHandler
        {
            UseCookies = false,
            AllowAutoRedirect = true,
            AutomaticDecompression = System.Net.DecompressionMethods.All,
        })
        {
            Timeout = TimeSpan.FromSeconds(20),
        };
    }

    public string? Cookie { get; set; }
    public string? LastError { get; private set; }

    public async Task<OnlineAccount?> AccountAsync(CancellationToken ct = default)
    {
        JsonObject? root = await GetJsonAsync("https://music.163.com/api/nuser/account/get", ct)
            .ConfigureAwait(false);
        JsonObject? profile = root?["profile"] as JsonObject;
        if (profile is null) return null;
        string uid = Str(profile, "userId");
        string nickname = Str(profile, "nickname");
        string? avatar = StrOrNull(profile, "avatarUrl");
        return uid.Length == 0 ? null : new OnlineAccount(uid, nickname, avatar);
    }

    public async Task<IReadOnlyList<OnlineTrack>?> SearchSongsAsync(
        string keyword,
        int page,
        int pageSize,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(keyword)) return Array.Empty<OnlineTrack>();
        int offset = Math.Max(0, page - 1) * pageSize;
        JsonObject? root = await PostFormAsync(
            "https://music.163.com/api/cloudsearch/pc",
            new Dictionary<string, string>
            {
                ["s"] = keyword.Trim(),
                ["type"] = "1",
                ["offset"] = offset.ToString(),
                ["limit"] = pageSize.ToString(),
            },
            ct).ConfigureAwait(false);
        JsonArray? songs = (root?["result"] as JsonObject)?["songs"] as JsonArray;
        if (songs is null) return null;
        return songs.OfType<JsonObject>().Select(ParseSong).Where(s => s is not null).Cast<OnlineTrack>().ToList();
    }

    public async Task<IReadOnlyList<OnlinePlaylist>> SearchPlaylistsAsync(
        string keyword,
        int limit,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(keyword)) return Array.Empty<OnlinePlaylist>();
        JsonObject? root = await PostFormAsync(
            "https://music.163.com/api/cloudsearch/pc",
            new Dictionary<string, string>
            {
                ["s"] = keyword.Trim(),
                ["type"] = "1000",
                ["offset"] = "0",
                ["limit"] = limit.ToString(),
            },
            ct).ConfigureAwait(false);
        JsonArray? list = (root?["result"] as JsonObject)?["playlists"] as JsonArray;
        return list is null
            ? Array.Empty<OnlinePlaylist>()
            : list.OfType<JsonObject>().Select(ParsePlaylist).Where(p => p is not null).Cast<OnlinePlaylist>().ToList();
    }

    public async Task<IReadOnlyList<OnlinePlaylist>> RecommendedPlaylistsAsync(CancellationToken ct)
    {
        JsonObject? root = await GetJsonAsync(
            "https://music.163.com/api/personalized/playlist?limit=30", ct).ConfigureAwait(false);
        JsonArray? list = root?["result"] as JsonArray;
        return list is null
            ? Array.Empty<OnlinePlaylist>()
            : list.OfType<JsonObject>().Select(ParsePlaylist).Where(p => p is not null).Cast<OnlinePlaylist>().ToList();
    }

    public async Task<IReadOnlyList<OnlinePlaylist>> UserPlaylistsAsync(string uid, CancellationToken ct)
    {
        JsonObject? root = await GetJsonAsync(
            $"https://music.163.com/api/user/playlist?uid={Uri.EscapeDataString(uid)}&offset=0&limit=200", ct)
            .ConfigureAwait(false);
        JsonArray? list = root?["playlist"] as JsonArray;
        if (list is null) return Array.Empty<OnlinePlaylist>();
        return list.OfType<JsonObject>().Select((item, index) =>
        {
            var parsed = ParsePlaylist(item);
            return parsed is null
                ? null
                : parsed with
                {
                    Description = index == 0
                        ? "我喜欢的音乐"
                        : Bool(item, "subscribed") ? "收藏的歌单" : "创建的歌单",
                };
        }).Where(p => p is not null).Cast<OnlinePlaylist>().ToList();
    }

    public async Task<IReadOnlyList<OnlineTrack>> PlaylistTracksAsync(string playlistId, CancellationToken ct)
    {
        JsonObject? root = await GetJsonAsync(
            $"https://music.163.com/api/v6/playlist/detail?id={Uri.EscapeDataString(playlistId)}&n=1000", ct)
            .ConfigureAwait(false);
        JsonObject? playlist = root?["playlist"] as JsonObject;
        if (playlist is null) return Array.Empty<OnlineTrack>();
        return await TracksFromPlaylistAsync(playlist, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// 歌单快照（元信息 + 曲目）：导入本地库要歌单名与"自称曲目数"，
    /// 与 <see cref="PlaylistTracksAsync"/> 共用同一次 playlist/detail 请求与同一份解析逻辑。
    /// 返回 null 表示响应里没有 playlist（链接无效/被风控/网络失败）。
    /// </summary>
    public async Task<NeteasePlaylistSnapshot?> PlaylistSnapshotAsync(string playlistId, CancellationToken ct)
    {
        JsonObject? root = await GetJsonAsync(
            $"https://music.163.com/api/v6/playlist/detail?id={Uri.EscapeDataString(playlistId)}&n=1000", ct)
            .ConfigureAwait(false);
        JsonObject? playlist = root?["playlist"] as JsonObject;
        if (playlist is null) return null;

        string name = Str(playlist, "name");
        string? cover = ToHttps(StrOrNull(playlist, "coverImgUrl") ?? StrOrNull(playlist, "coverUrl"));
        int trackCount = Int(playlist, "trackCount");
        if (trackCount <= 0) trackCount = Int(playlist, "songCount");
        IReadOnlyList<OnlineTrack> tracks = await TracksFromPlaylistAsync(playlist, ct).ConfigureAwait(false);
        return new NeteasePlaylistSnapshot(
            playlistId,
            name,
            cover,
            Math.Max(trackCount, tracks.Count),
            tracks);
    }

    /// <summary>解析 playlist/detail 里的曲目；tracks 缺失时按 trackIds 批量补 song/detail。</summary>
    private async Task<IReadOnlyList<OnlineTrack>> TracksFromPlaylistAsync(JsonObject playlist, CancellationToken ct)
    {
        JsonArray? tracks = playlist["tracks"] as JsonArray;
        if (tracks is { Count: > 0 })
            return tracks.OfType<JsonObject>().Select(ParseSong).Where(s => s is not null).Cast<OnlineTrack>().ToList();

        JsonArray? ids = playlist["trackIds"] as JsonArray;
        if (ids is null || ids.Count == 0) return Array.Empty<OnlineTrack>();
        var idText = string.Join(",", ids.OfType<JsonObject>()
            .Select(o => Str(o, "id"))
            .Where(s => s.Length > 0)
            .Take(500));
        if (idText.Length == 0) return Array.Empty<OnlineTrack>();
        JsonObject? detail = await GetJsonAsync(
            $"https://music.163.com/api/song/detail?ids=[{idText}]", ct).ConfigureAwait(false);
        JsonArray? songs = detail?["songs"] as JsonArray;
        return songs is null
            ? Array.Empty<OnlineTrack>()
            : songs.OfType<JsonObject>().Select(ParseSong).Where(s => s is not null).Cast<OnlineTrack>().ToList();
    }

    public async Task<IReadOnlyList<OnlineTrack>> PrivateFmAsync(int count, CancellationToken ct)
        => await PrivateFmAsync(count, null, null, ct).ConfigureAwait(false);

    public async Task<IReadOnlyList<OnlineTrack>> PrivateFmAsync(int count, string? mode, string? subMode, CancellationToken ct)
    {
        var collected = new List<OnlineTrack>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        int attempts = 0;
        string modeQuery = mode is null ? "" : $"&mode={Uri.EscapeDataString(mode)}";
        string sceneQuery = subMode is null ? "" : $"&subMode={Uri.EscapeDataString(subMode)}";
        while (collected.Count < count && attempts < Math.Max(3, count * 2))
        {
            attempts++;
            JsonObject? root = await GetJsonAsync(
                $"https://music.163.com/api/v1/radio/get?limit={count}{modeQuery}{sceneQuery}", ct).ConfigureAwait(false);
            JsonArray? data = root?["data"] as JsonArray;
            if (data is null) break;
            foreach (JsonObject item in data.OfType<JsonObject>())
            {
                var song = ParseSong(item);
                if (song is not null && seen.Add(song.Id)) collected.Add(song);
            }
        }
        return collected.Take(count).ToList();
    }

    /// <summary>播放直链：优先增强接口，失败退免登录外链；返回的都是可交给下载器的 URL。</summary>
    public async Task<string?> ResolveStreamAsync(string trackId, CancellationToken ct)
    {
        long id;
        try { id = long.Parse(trackId); } catch { return null; }

        try
        {
            string url = $"https://music.163.com/api/song/enhance/player/url?id={id}&ids=[{id}]&br=320000";
            JsonObject? root = await GetJsonAsync(url, ct).ConfigureAwait(false);
            JsonArray? data = root?["data"] as JsonArray;
            foreach (JsonObject item in data?.OfType<JsonObject>() ?? Enumerable.Empty<JsonObject>())
            {
                int code = Int(item, "code");
                bool trial = item["freeTrialInfo"] is not null && item["freeTrialInfo"]!.GetValueKind() != JsonValueKind.Null;
                string? play = StrOrNull(item, "url");
                if (code == 200 && !trial && play is { Length: > 10 })
                    return ToHttps(play);
            }
        }
        catch (Exception) when (ct.IsCancellationRequested is false)
        {
            // 增强接口常被风控，继续走外链探测。
        }

        return await OuterUrlAsync(id, ct).ConfigureAwait(false);
    }

    public async Task<NeteaseActionResult> LikeSongAsync(
        string trackId,
        bool like,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(Cookie))
            return new NeteaseActionResult(false, "登录后才能同步红心");
        var account = await AccountAsync(ct).ConfigureAwait(false);
        if (account is null) return new NeteaseActionResult(false, LastError ?? "登录状态已失效");
        var playlists = await UserPlaylistsAsync(account.UserId, ct).ConfigureAwait(false);
        string? likedId = playlists.FirstOrDefault()?.Id;
        if (string.IsNullOrWhiteSpace(likedId))
            return new NeteaseActionResult(false, "没有找到「我喜欢的音乐」歌单");

        JsonObject? root = await PostFormAsync(
            "https://music.163.com/api/playlist/manipulate/tracks",
            new Dictionary<string, string>
            {
                ["csrf_token"] = CsrfToken(Cookie),
                ["op"] = like ? "add" : "del",
                ["trackId"] = trackId,
                ["pid"] = likedId,
                ["trackIds"] = "[" + trackId + "]",
                ["imme"] = "true",
            },
            ct).ConfigureAwait(false);
        int code = Int(root, "code");
        return code == 200
            ? new NeteaseActionResult(true, like ? "已加入红心" : "已取消红心")
            : new NeteaseActionResult(false, $"红心操作失败（code={code}）");
    }

    public async Task<NeteaseActionResult> ScrobbleAsync(
        string trackId,
        int durationSeconds,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(Cookie)) return new NeteaseActionResult(false, "未登录");
        int seconds = Math.Max(1, durationSeconds);
        string logs =
            "[{\"action\":\"play\",\"json\":{\"download\":0,\"end\":\"playend\",\"id\":\"" +
            trackId.Replace("\"", "") + "\",\"source\":\"list\",\"sourceId\":\"0\",\"time\":\"" +
            seconds + "\",\"type\":\"song\",\"wifi\":0}}]";
        JsonObject? root = await PostFormAsync(
            "https://music.163.com/api/feedback/weblog",
            new Dictionary<string, string>
            {
                ["csrf_token"] = CsrfToken(Cookie),
                ["logs"] = logs,
            },
            ct).ConfigureAwait(false);
        int code = Int(root, "code");
        return code == 200
            ? new NeteaseActionResult(true, "已记录听歌打卡")
            : new NeteaseActionResult(false, $"听歌打卡失败（code={code}）");
    }

    public async Task<NeteaseActionResult> FmLikeAsync(
        string trackId,
        bool like,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(Cookie)) return new NeteaseActionResult(false, "未登录");
        JsonObject? root = await GetJsonAsync(
            $"https://music.163.com/api/radio/like?alg=itembased&songId={Uri.EscapeDataString(trackId)}&time=25&like={like.ToString().ToLowerInvariant()}",
            ct).ConfigureAwait(false);
        int code = Int(root, "code");
        return code == 200
            ? new NeteaseActionResult(true, like ? "FM 红心已同步" : "FM 红心已取消")
            : new NeteaseActionResult(false, $"FM 红心失败（code={code}）");
    }

    public async Task<NeteaseActionResult> FmTrashAsync(string trackId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(Cookie)) return new NeteaseActionResult(false, "未登录");
        JsonObject? root = await GetJsonAsync(
            $"https://music.163.com/api/radio/trash?songId={Uri.EscapeDataString(trackId)}&time=25",
            ct).ConfigureAwait(false);
        int code = Int(root, "code");
        return code == 200
            ? new NeteaseActionResult(true, "已加入 FM 垃圾桶")
            : new NeteaseActionResult(false, $"FM 垃圾桶失败（code={code}）");
    }

    private static string CsrfToken(string cookie)
    {
        foreach (var part in cookie.Split(';'))
        {
            var kv = part.Trim().Split('=', 2);
            if (kv.Length == 2 && kv[0] == "__csrf") return kv[1];
        }
        return "";
    }

    private async Task<string?> OuterUrlAsync(long id, CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(
                HttpMethod.Get, $"https://music.163.com/song/media/outer/url?id={id}.mp3");
            AddHeaders(request, null);
            using var response = await _http.SendAsync(
                request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return null;
            string type = response.Content.Headers.ContentType?.MediaType?.ToLowerInvariant() ?? "";
            bool audio = type.StartsWith("audio/", StringComparison.Ordinal) ||
                         type.Contains("octet-stream", StringComparison.Ordinal) ||
                         type.Contains("mpegurl", StringComparison.Ordinal);
            if (!audio) return null;
            return response.RequestMessage?.RequestUri?.ToString();
        }
        catch (Exception) when (ct.IsCancellationRequested is false)
        {
            return null;
        }
    }

    public async Task<OnlineLyrics?> LyricsAsync(string trackId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(trackId)) return null;
        JsonObject? root = await GetJsonAsync(
            $"https://music.163.com/api/song/lyric?id={Uri.EscapeDataString(trackId)}&lv=-1&tv=-1&rv=-1", ct)
            .ConfigureAwait(false);
        return ParseLyrics(root);
    }

    internal static OnlineLyrics? ParseLyrics(JsonObject? root)
    {
        if (root is null) return null;
        string? lrc = StrOrNull(root["lrc"] as JsonObject, "lyric");
        if (string.IsNullOrWhiteSpace(lrc)) return null;
        string? translation = StrOrNull(root["tlyric"] as JsonObject, "lyric");
        string? roma = StrOrNull(root["romalrc"] as JsonObject, "lyric");
        return new OnlineLyrics(lrc, translation, roma);
    }

    internal static OnlineTrack? ParseSong(JsonObject? source)
    {
        if (source is null) return null;
        string id = Str(source, "id");
        if (id.Length == 0) return null;
        string artist = string.Join(" / ", (source["ar"] as JsonArray ?? source["artists"] as JsonArray ?? new JsonArray())
            .OfType<JsonObject>()
            .Select(a => Str(a, "name"))
            .Where(n => n.Length > 0));
        JsonObject? album = source["al"] as JsonObject ?? source["album"] as JsonObject;
        string albumName = album is null ? "" : Str(album, "name");
        string? cover = ToHttps(StrOrNull(album, "picUrl"));
        long duration = Long(source, "dt");
        if (duration <= 0) duration = Long(source, "duration");
        if (duration <= 0) duration = Long(source, "durationMs");
        int seconds = duration <= 0 ? 0 : duration >= 10_000 ? (int)Math.Round(duration / 1000.0) : (int)duration;
        JsonObject? privilege = source["privilege"] as JsonObject;
        int fee = Int(privilege, "fee");
        if (fee == 0) fee = Int(source, "fee");
        int status = Int(privilege, "st");
        if (status == 0) status = Int(source, "st");
        return new OnlineTrack(
            id,
            Str(source, "name"),
            artist,
            albumName,
            Math.Max(0, seconds),
            cover,
            fee is 1 or 4,
            status == -1);
    }

    internal static OnlinePlaylist? ParsePlaylist(JsonObject? source)
    {
        if (source is null) return null;
        string id = Str(source, "id");
        if (id.Length == 0) return null;
        string? cover = ToHttps(StrOrNull(source, "coverImgUrl") ?? StrOrNull(source, "picUrl"));
        int trackCount = Int(source, "trackCount");
        if (trackCount <= 0) trackCount = Int(source, "songCount");
        return new OnlinePlaylist(
            id,
            Str(source, "name"),
            cover,
            StrOrNull(source, "description"),
            trackCount,
            Long(source, "playCount"));
    }

    private async Task<JsonObject?> GetJsonAsync(string url, CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            AddHeaders(request, Cookie);
            using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
            string text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                LastError = $"网易云 HTTP {(int)response.StatusCode}";
                return null;
            }
            return ParseObject(text);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or TaskCanceledException or JsonException)
        {
            LastError = "网易云网络请求失败：" + ex.Message;
            return null;
        }
    }

    private async Task<JsonObject?> PostFormAsync(
        string url,
        IReadOnlyDictionary<string, string> form,
        CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, url);
            AddHeaders(request, Cookie);
            request.Content = new FormUrlEncodedContent(form);
            using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
            string text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                LastError = $"网易云 HTTP {(int)response.StatusCode}";
                return null;
            }
            return ParseObject(text);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or TaskCanceledException or JsonException)
        {
            LastError = "网易云网络请求失败：" + ex.Message;
            return null;
        }
    }

    private void AddHeaders(HttpRequestMessage request, string? cookie)
    {
        request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
        request.Headers.TryAddWithoutValidation("Referer", "https://music.163.com/");
        request.Headers.TryAddWithoutValidation(
            "Cookie",
            string.IsNullOrWhiteSpace(cookie) ? AnonymousCookie : cookie);
    }

    private static JsonObject? ParseObject(string text)
    {
        try { return JsonNode.Parse(text) as JsonObject; } catch (JsonException) { return null; }
    }

    private static string Str(JsonObject? obj, string key) => StrOrNull(obj, key) ?? "";

    private static string? StrOrNull(JsonObject? obj, string key)
    {
        JsonNode? value = obj?[key];
        if (value is null) return null;
        return value.GetValueKind() is JsonValueKind.String or JsonValueKind.Number
            ? value.ToString()
            : null;
    }

    private static long Long(JsonObject? obj, string key)
    {
        JsonNode? value = obj?[key];
        if (value is null) return 0;
        return long.TryParse(value.ToString(), out long parsed) ? parsed : 0;
    }

    private static int Int(JsonObject? obj, string key)
    {
        long value = Long(obj, key);
        return value is > int.MaxValue or < int.MinValue ? 0 : (int)value;
    }

    private static bool Bool(JsonObject? obj, string key) =>
        obj?[key]?.GetValueKind() == JsonValueKind.True;

    private static string? ToHttps(string? value) =>
        value?.Replace("http://", "https://", StringComparison.OrdinalIgnoreCase);

    public void Dispose()
    {
        if (_ownsHttp) _http.Dispose();
    }
}
