using System.Collections.Concurrent;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Netease;

namespace CatClawMusic.Data.Netease;

/// <summary>
/// 网易云在线音乐服务：登录态持久化、公开接口、播放取链和歌词落盘。
/// 失败时返回空集合并写 LastError；播放取链失败抛 IOException，让 UI 给出可读提示。
/// </summary>
public sealed class NeteaseService : INeteaseService, IDisposable
{
    private readonly NeteaseApiClient _api;
    private readonly NeteaseEapi _eapi;
    private readonly NeteaseWeapi _weapi;
    private readonly NeteaseSessionStore _store;
    private readonly IAppPaths _paths;
    private readonly SemaphoreSlim _sessionGate = new(1, 1);
    private readonly ConcurrentDictionary<string, (string Url, DateTimeOffset ExpireAt)> _streamCache = new();
    private readonly SemaphoreSlim _refreshGate = new(1, 1);
    private DateTimeOffset _lastRefreshAt = DateTimeOffset.MinValue;
    private OnlineQuality _quality = OnlineQuality.Exhigh;

    public NeteaseService(IAppPaths paths, HttpClient? http = null, HttpClient? weapiHttp = null, HttpClient? eapiHttp = null)
    {
        _paths = paths;
        _api = new NeteaseApiClient(http);
        _eapi = new NeteaseEapi(paths, eapiHttp);
        _weapi = new NeteaseWeapi(weapiHttp);
        _store = new NeteaseSessionStore(paths);
    }

    public string? LastError { get; private set; }

    public OnlineQuality Quality => _quality;

    public bool IsLoggedIn => !string.IsNullOrWhiteSpace(_api.Cookie);

    public async Task<OnlineAccount?> RestoreSessionAsync(CancellationToken ct = default)
    {
        await _sessionGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var session = await _store.LoadAsync(ct).ConfigureAwait(false);
            if (session is null) return null;
            _api.Cookie = session.Cookie;
            _quality = ParseQuality(session.Quality);
            var account = await _api.AccountAsync(ct).ConfigureAwait(false);
            if (account is null)
            {
                LastError = _api.LastError ?? "网易云登录状态已过期，请重新登录";
                return null;
            }
            LastError = null;
            await _store.SaveAsync(session with
            {
                UserId = account.UserId,
                Nickname = account.Nickname,
            }, ct).ConfigureAwait(false);
            return account;
        }
        finally
        {
            _sessionGate.Release();
        }
    }

    public async Task<NeteaseLoginResult> LoginWithCookieAsync(string cookie, CancellationToken ct = default)
    {
        string value = cookie.Trim();
        if (value.Length < 5 || !value.Contains('='))
            return new NeteaseLoginResult(false, "请粘贴包含 MUSIC_U 的完整 Cookie", null);

        _api.Cookie = value;
        var account = await _api.AccountAsync(ct).ConfigureAwait(false);
        if (account is null)
        {
            _api.Cookie = null;
            LastError = _api.LastError ?? "Cookie 无效或已过期";
            return new NeteaseLoginResult(false, LastError, null);
        }
        await SaveSessionAsync(value, account, ct).ConfigureAwait(false);
        LastError = null;
        return new NeteaseLoginResult(true, null, account);
    }

    public async Task<NeteaseLoginResult> LoginWithPasswordAsync(
        string account,
        string password,
        string countryCode = "86",
        CancellationToken ct = default)
    {
        string name = account.Trim();
        if (name.Length == 0 || password.Length == 0)
            return new NeteaseLoginResult(false, "请填写账号和密码", null);
        string md5 = NeteaseWeapi.Md5HexLower(password);
        bool phone = name.All(char.IsDigit);
        var body = phone
            ? new Dictionary<string, object?>
            {
                ["type"] = "1",
                ["https"] = "true",
                ["phone"] = name,
                ["countrycode"] = Country(countryCode),
                ["password"] = md5,
                ["remember"] = "true",
                ["secureCaptcha"] = "",
            }
            : new Dictionary<string, object?>
            {
                ["type"] = "0",
                ["https"] = "true",
                ["username"] = name,
                ["password"] = md5,
                ["rememberLogin"] = "true",
            };
        var result = await _weapi.CallAsync(
            phone ? "/api/w/login/cellphone" : "/api/w/login", body, null, ct).ConfigureAwait(false);
        return await FinishLoginAsync(result, "账号密码登录", ct).ConfigureAwait(false);
    }

    public async Task<NeteaseActionResult> SendSmsCodeAsync(
        string phone,
        string countryCode = "86",
        CancellationToken ct = default)
    {
        string number = phone.Trim();
        if (number.Length < 6) return new NeteaseActionResult(false, "请填写正确的手机号");
        var result = await _weapi.CallAsync(
            "/api/sms/captcha/sent",
            new Dictionary<string, object?>
            {
                ["ctcode"] = Country(countryCode),
                ["secrete"] = "music_middleuser_pclogin",
                ["cellphone"] = number,
            },
            null,
            ct).ConfigureAwait(false);
        return result.Code == 200
            ? new NeteaseActionResult(true, "验证码已发送")
            : new NeteaseActionResult(false, ErrorText(result.Code, result.Message, "发送验证码"));
    }

    public async Task<NeteaseLoginResult> LoginWithSmsAsync(
        string phone,
        string captcha,
        string countryCode = "86",
        CancellationToken ct = default)
    {
        string number = phone.Trim();
        string code = captcha.Trim();
        if (number.Length < 6) return new NeteaseLoginResult(false, "请填写正确的手机号", null);
        if (code.Length == 0) return new NeteaseLoginResult(false, "请填写短信验证码", null);

        var verify = await _weapi.CallAsync(
            "/api/sms/captcha/verify",
            new Dictionary<string, object?>
            {
                ["ctcode"] = Country(countryCode),
                ["cellphone"] = number,
                ["captcha"] = code,
            },
            null,
            ct).ConfigureAwait(false);
        if (verify.Code != 200)
            return new NeteaseLoginResult(
                false,
                ErrorText(verify.Code, verify.Message, "验证码校验"),
                null);

        var login = await _weapi.CallAsync(
            "/api/w/login/cellphone",
            new Dictionary<string, object?>
            {
                ["type"] = "1",
                ["https"] = "true",
                ["phone"] = number,
                ["countrycode"] = Country(countryCode),
                ["captcha"] = code,
                ["remember"] = "true",
                ["secureCaptcha"] = "",
            },
            null,
            ct).ConfigureAwait(false);
        return await FinishLoginAsync(login, "手机号验证码登录", ct).ConfigureAwait(false);
    }

    public async Task LogoutAsync(CancellationToken ct = default)
    {
        _api.Cookie = null;
        _streamCache.Clear();
        await _store.ClearAsync(ct).ConfigureAwait(false);
        LastError = null;
    }

    public async Task<NeteaseActionResult> RefreshSessionAsync(CancellationToken ct = default)
    {
        if (!IsLoggedIn) return new NeteaseActionResult(false, "未登录，无法续期");
        await _refreshGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (DateTimeOffset.UtcNow - _lastRefreshAt < TimeSpan.FromMinutes(10))
                return new NeteaseActionResult(true, "续期节流中");
            _lastRefreshAt = DateTimeOffset.UtcNow;

            var response = await _eapi.RequestWithCookiesAsync(
                "/eapi/login/token/refresh",
                new Dictionary<string, object?>(),
                rawCipherResponse: true,
                cookie: _api.Cookie,
                ct).ConfigureAwait(false);
            int code = 0;
            if (response.Body is not null)
            {
                var root = JsonNode.Parse(response.Body) as JsonObject;
                code = root?["code"]?.GetValue<int>() ?? 0;
            }
            if (code != 200) return new NeteaseActionResult(false, $"会话续期失败（code={code}）");

            if (response.SetCookies.Count > 0)
            {
                _api.Cookie = MergeCookies(_api.Cookie, response.SetCookies);
                var session = await _store.LoadAsync(ct).ConfigureAwait(false);
                if (session is not null)
                {
                    await _store.SaveAsync(session with { Cookie = _api.Cookie }, ct).ConfigureAwait(false);
                }
            }
            return new NeteaseActionResult(true, "登录会话已续期");
        }
        catch (Exception ex) when (ct.IsCancellationRequested is false)
        {
            return new NeteaseActionResult(false, ex.Message);
        }
        finally
        {
            _refreshGate.Release();
        }
    }

    public OnlineQuality CycleQuality()
    {
        _quality = _quality.Next();
        _ = PersistQualityAsync();
        return _quality;
    }

    public async Task<NeteaseActionResult> LikeSongAsync(
        string trackId,
        bool like,
        CancellationToken ct = default)
    {
        var result = await _api.LikeSongAsync(trackId, like, ct).ConfigureAwait(false);
        if (!result.Ok) LastError = result.Message;
        return result;
    }

    public Task<NeteaseActionResult> FmLikeAsync(
        string trackId,
        bool like,
        CancellationToken ct = default) => _api.FmLikeAsync(trackId, like, ct);

    public Task<NeteaseActionResult> FmTrashAsync(string trackId, CancellationToken ct = default) =>
        _api.FmTrashAsync(trackId, ct);

    public Task<NeteaseActionResult> ScrobbleAsync(
        string trackId,
        int durationSeconds,
        CancellationToken ct = default) => _api.ScrobbleAsync(trackId, durationSeconds, ct);

    public async Task<IReadOnlyList<OnlineTrack>> GetLikedSongsAsync(CancellationToken ct = default)
    {
        LastError = null;
        var account = await EnsureAccountAsync(ct).ConfigureAwait(false);
        if (account is null)
        {
            LastError ??= "登录后才能查看我喜欢的音乐";
            return Array.Empty<OnlineTrack>();
        }
        var playlists = await _api.UserPlaylistsAsync(account.UserId, ct).ConfigureAwait(false);
        string? liked = playlists.FirstOrDefault()?.Id;
        return string.IsNullOrWhiteSpace(liked)
            ? Array.Empty<OnlineTrack>()
            : await _api.PlaylistTracksAsync(liked, ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<OnlineTrack>?> SearchSongsAsync(
        string keyword,
        int page = 1,
        int pageSize = 20,
        CancellationToken ct = default)
    {
        LastError = null;
        var result = await _api.SearchSongsAsync(keyword, page, pageSize, ct).ConfigureAwait(false);
        if (result is null) LastError = _api.LastError ?? "搜索失败";
        return result;
    }

    public async Task<IReadOnlyList<OnlinePlaylist>> SearchPlaylistsAsync(
        string keyword,
        int limit = 20,
        CancellationToken ct = default)
    {
        LastError = null;
        var result = await _api.SearchPlaylistsAsync(keyword, limit, ct).ConfigureAwait(false);
        if (result.Count == 0 && _api.LastError is not null) LastError = _api.LastError;
        return result;
    }

    public async Task<IReadOnlyList<OnlinePlaylist>> GetRecommendedPlaylistsAsync(CancellationToken ct = default)
    {
        LastError = null;
        var result = await _api.RecommendedPlaylistsAsync(ct).ConfigureAwait(false);
        if (result.Count == 0 && _api.LastError is not null) LastError = _api.LastError;
        return result;
    }

    public async Task<IReadOnlyList<OnlinePlaylist>> GetUserPlaylistsAsync(CancellationToken ct = default)
    {
        LastError = null;
        var account = await EnsureAccountAsync(ct).ConfigureAwait(false);
        if (account is null)
        {
            LastError ??= "登录后才能查看我的歌单";
            return Array.Empty<OnlinePlaylist>();
        }
        var result = await _api.UserPlaylistsAsync(account.UserId, ct).ConfigureAwait(false);
        if (result.Count == 0 && _api.LastError is not null) LastError = _api.LastError;
        return result;
    }

    public async Task<IReadOnlyList<OnlineTrack>> GetPlaylistTracksAsync(
        string playlistId,
        CancellationToken ct = default)
    {
        LastError = null;
        var result = await _api.PlaylistTracksAsync(playlistId, ct).ConfigureAwait(false);
        if (result.Count == 0 && _api.LastError is not null) LastError = _api.LastError;
        return result;
    }

    /// <summary>导入本地库用：歌单元信息 + 曲目（一次 playlist/detail 请求）。</summary>
    public async Task<NeteasePlaylistSnapshot?> GetPlaylistSnapshotAsync(
        string playlistId,
        CancellationToken ct = default)
    {
        LastError = null;
        NeteasePlaylistSnapshot? result = await _api.PlaylistSnapshotAsync(playlistId, ct).ConfigureAwait(false);
        if (result is null) LastError = _api.LastError ?? "取不到歌单（链接失效或需要登录）";
        return result;
    }

    public async Task<IReadOnlyList<OnlineTrack>> GetPrivateFmAsync(int count = 20, CancellationToken ct = default)
    {
        LastError = null;
        var result = await _api.PrivateFmAsync(count, ct).ConfigureAwait(false);
        if (result.Count == 0 && _api.LastError is not null) LastError = _api.LastError;
        return result;
    }

    public async Task<IReadOnlyList<OnlineTrack>> GetPrivateFmAsync(
        string mode, string? subMode, int count = 20, CancellationToken ct = default)
    {
        LastError = null;
        var result = await _api.PrivateFmAsync(count, mode, subMode, ct).ConfigureAwait(false);
        if (result.Count == 0 && _api.LastError is not null) LastError = _api.LastError;
        return result;
    }

    public async Task<string> ResolveStreamAsync(string trackId, CancellationToken ct = default)
    {
        string key = trackId + "|" + _quality;
        if (_streamCache.TryGetValue(key, out var hit) && hit.ExpireAt > DateTimeOffset.UtcNow)
            return hit.Url;

        string? url = await ResolveViaEapiAsync(trackId, ct).ConfigureAwait(false);
        if (url is null && IsLoggedIn)
        {
            var refresh = await RefreshSessionAsync(ct).ConfigureAwait(false);
            if (refresh.Ok)
                url = await ResolveViaEapiAsync(trackId, ct).ConfigureAwait(false);
        }
        url ??= await _api.ResolveStreamAsync(trackId, ct).ConfigureAwait(false);
        if (url is null)
            throw new IOException("没有可播放地址：歌曲可能需要会员、已下架或登录状态已失效");

        _streamCache[key] = (url, DateTimeOffset.UtcNow.AddMinutes(15));
        return url;
    }

    private async Task<string?> ResolveViaEapiAsync(string trackId, CancellationToken ct)
    {
        if (!long.TryParse(trackId, out long id)) return null;
        var preferred = _quality.ForRequest(IsLoggedIn);
        foreach (var quality in preferred.Ladder())
        {
            if ((int)quality >= (int)OnlineQuality.Lossless && !IsLoggedIn) continue;
            string? body = await _eapi.RequestAsync(
                "/eapi/song/enhance/player/url/v1",
                new Dictionary<string, object?>
                {
                    ["ids"] = "[" + id + "]",
                    ["level"] = quality.EapiLevel(),
                    ["encodeType"] = "flac",
                },
                rawCipherResponse: true,
                cookie: _api.Cookie,
                ct).ConfigureAwait(false);
            if (body is null) continue;
            var root = JsonNode.Parse(body) as JsonObject;
            var data = root?["data"] as JsonArray;
            foreach (var item in data?.OfType<JsonObject>() ?? Enumerable.Empty<JsonObject>())
            {
                int code = item["code"]?.GetValue<int>() ?? -1;
                string? play = item["url"]?.GetValue<string>();
                bool trial = item["freeTrialInfo"] is not null &&
                             item["freeTrialInfo"]!.GetValueKind() != System.Text.Json.JsonValueKind.Null;
                if (code == 200 && !trial && play is { Length: > 10 })
                    return play.Replace("http://", "https://", StringComparison.OrdinalIgnoreCase);
            }
        }
        return null;
    }

    public async Task<string?> GetLyricsFileAsync(string trackId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(trackId)) return null;
        string dir = Path.Combine(_paths.DataDirectory, "remote-cache", "lyrics");
        Directory.CreateDirectory(dir);
        string name = Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes("netease|" + trackId))).ToLowerInvariant();
        string finalPath = Path.Combine(dir, name + ".lrc");
        if (File.Exists(finalPath) && new FileInfo(finalPath).Length > 0) return finalPath;

        var lyrics = await _api.LyricsAsync(trackId, ct).ConfigureAwait(false);
        if (lyrics is null || lyrics.Lrc.Length == 0) return null;
        string temp = finalPath + "." + Guid.NewGuid().ToString("N") + ".part";
        try
        {
            await File.WriteAllTextAsync(temp, lyrics.Lrc, ct).ConfigureAwait(false);
            File.Move(temp, finalPath, overwrite: true);
            return finalPath;
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { /* 歌词缓存清理失败不影响播放 */ }
        }
    }

    private async Task<OnlineAccount?> EnsureAccountAsync(CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(_api.Cookie)) return null;
        var account = await _api.AccountAsync(ct).ConfigureAwait(false);
        if (account is null && _api.LastError is not null) LastError = _api.LastError;
        return account;
    }

    private async Task<NeteaseLoginResult> FinishLoginAsync(
        NeteaseWeapi.Result result,
        string action,
        CancellationToken ct)
    {
        if (result.Code != 200 || string.IsNullOrWhiteSpace(result.Cookie))
            return new NeteaseLoginResult(
                false,
                ErrorText(result.Code, result.Message, action),
                null);

        _api.Cookie = result.Cookie;
        var account = await _api.AccountAsync(ct).ConfigureAwait(false);
        if (account is null)
        {
            return new NeteaseLoginResult(
                false,
                _api.LastError ?? "登录成功但读取账号失败，请稍后重试",
                null);
        }
        await SaveSessionAsync(result.Cookie, account, ct).ConfigureAwait(false);
        LastError = null;
        return new NeteaseLoginResult(true, null, account);
    }

    private Task SaveSessionAsync(string cookie, OnlineAccount account, CancellationToken ct) =>
        _store.SaveAsync(
            new NeteaseSession(cookie, account.UserId, account.Nickname, _quality.ToString()),
            ct);

    private async Task PersistQualityAsync()
    {
        var session = await _store.LoadAsync().ConfigureAwait(false);
        if (session is null) return;
        await _store.SaveAsync(session with { Quality = _quality.ToString() }).ConfigureAwait(false);
    }

    private static OnlineQuality ParseQuality(string? value) =>
        Enum.TryParse(value, ignoreCase: true, out OnlineQuality quality)
            ? quality
            : OnlineQuality.Exhigh;

    private static string MergeCookies(string? existing, IReadOnlyList<string> setCookies)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!string.IsNullOrWhiteSpace(existing))
        {
            foreach (var part in existing.Split(';'))
            {
                var kv = part.Trim().Split('=', 2);
                if (kv.Length == 2 && kv[0].Length > 0) map[kv[0]] = kv[1];
            }
        }
        foreach (string line in setCookies)
        {
            var kv = line.Split(';')[0].Trim().Split('=', 2);
            if (kv.Length == 2 && kv[0].Length > 0) map[kv[0]] = kv[1];
        }
        return string.Join("; ", map.Select(kv => kv.Key + "=" + kv.Value));
    }

    private static string Country(string raw) => raw.Trim().Length == 0 ? "86" : raw.Trim();

    private static string ErrorText(int code, string? message, string action) =>
        message ?? code switch
        {
            501 => "账号不存在",
            502 => "账号或密码错误",
            503 => "操作过于频繁，请稍后再试",
            8810 or 8821 => "触发安全验证，请稍后重试或改用验证码登录",
            _ => $"{action}失败（code={code}）",
        };

    public void Dispose()
    {
        _api.Dispose();
        _eapi.Dispose();
        _weapi.Dispose();
    }
}
