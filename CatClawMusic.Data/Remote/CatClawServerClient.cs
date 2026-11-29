using System.Globalization;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using CatClawMusic.Core.Abstractions;

namespace CatClawMusic.Data.Remote;

/// <summary>
/// CatClaw Server（NAS 端）HTTP 客户端，逐条对齐 Android <c>data/remote/CatClawServerClient.kt</c>：
///   - <c>GET /api/status</c> 状态；<c>GET /api/songs?page=&amp;pageSize=</c> 分页歌曲；
///   - <c>GET /api/search?q=</c> 搜索（空格转义为 %20，与 Uri.EscapeDataString 一致）；
///   - <c>GET /api/stream/{id}</c> 流地址；封面/歌词相对路径按服务器根解析；
///   - 可选 API Key 头 <c>X-Api-Key</c>（服务端无鉴权时会忽略）；
///   - JSON 解析大小写不敏感，并兼容服务端 C# 的 <c>file_path</c> 小写下划线写法；
///   - 失败返回 null/空 + <see cref="LastError"/>，不向 UI 抛（只有调用方取消才抛）。
/// </summary>
public sealed class CatClawServerClient : ICatClawServerClient
{
    /// <summary>单次请求预算：与 Lrclib 等在线源一致，超时按“连接失败”收敛。</summary>
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(20);

    /// <summary>响应体上限：防止异常服务端把整库 JSON 一次吐爆内存。</summary>
    public const int MaxResponseBytes = 16 * 1024 * 1024;

    private static readonly HttpClient SharedClient = new()
    {
        // 每请求单独 CTS 控预算：HttpClient.Timeout 无法区分“调用方取消”和“服务端慢”。
        Timeout = Timeout.InfiniteTimeSpan,
    };

    private static readonly string[] SongArrayKeys = { "songs", "items", "data", "results" };

    private readonly HttpClient _http;
    private readonly string? _apiKey;
    private readonly TimeSpan _timeout;
    private readonly bool _configured;

    public CatClawServerClient(CatClawServerConfig config, HttpClient? httpClient = null)
        : this(config?.BaseUrl ?? "", config?.ApiKey, httpClient)
    {
    }

    public CatClawServerClient(
        string baseUrl,
        string? apiKey = null,
        HttpClient? httpClient = null,
        TimeSpan? timeout = null)
    {
        BaseUrl = (baseUrl ?? "").Trim().TrimEnd('/');
        _apiKey = string.IsNullOrWhiteSpace(apiKey) ? null : apiKey.Trim();
        _http = httpClient ?? SharedClient;
        _timeout = timeout ?? DefaultTimeout;
        _configured = Uri.TryCreate(BaseUrl, UriKind.Absolute, out Uri? uri) &&
                      (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
        LastError = _configured ? null : "服务器地址无效（需要 http/https 绝对地址）";
    }

    public string? LastError { get; private set; }

    public bool IsConfigured => _configured;

    public string BaseUrl { get; }

    // ─────────────────────────────── 端点 ───────────────────────────────

    public async Task<bool> TestConnectionAsync(CancellationToken ct = default)
    {
        using JsonDocument? document = await GetJsonAsync(Url("/api/status"), ct).ConfigureAwait(false);
        return document is not null;
    }

    public async Task<CatClawServerStatus?> GetStatusAsync(CancellationToken ct = default)
    {
        using JsonDocument? document = await GetJsonAsync(Url("/api/status"), ct).ConfigureAwait(false);
        if (document is null) return null;
        if (document.RootElement.ValueKind != JsonValueKind.Object)
        {
            LastError = "服务器返回格式不正确（status 不是对象）";
            return null;
        }
        JsonBag bag = JsonBag.From(document.RootElement);
        return new CatClawServerStatus(
            Songs: bag.Int("songs"),
            Artists: bag.Int("artists"),
            Albums: bag.Int("albums"),
            DhtPeers: bag.Int("dhtPeers", "dht_peers"),
            RateLimit: bag.Int("rateLimit", "rate_limit"),
            Device: bag.Str("device"));
    }

    public async Task<IReadOnlyList<CatClawServerSong>> GetSongsAsync(
        int page = 1,
        int pageSize = CatClawServerRules.DefaultPageSize,
        CancellationToken ct = default)
    {
        int safePage = Math.Max(1, page);
        int safeSize = Math.Clamp(pageSize, 1, 1000);
        string url = Url($"/api/songs?page={safePage.ToString(CultureInfo.InvariantCulture)}" +
                         $"&pageSize={safeSize.ToString(CultureInfo.InvariantCulture)}");
        using JsonDocument? document = await GetJsonAsync(url, ct).ConfigureAwait(false);
        return document is null ? Array.Empty<CatClawServerSong>() : ParseSongs(document.RootElement);
    }

    public async Task<IReadOnlyList<CatClawServerSong>> SearchAsync(
        string keyword,
        CancellationToken ct = default)
    {
        string trimmed = (keyword ?? "").Trim();
        if (trimmed.Length == 0) return Array.Empty<CatClawServerSong>();
        string url = Url("/api/search?q=" + Uri.EscapeDataString(trimmed));
        using JsonDocument? document = await GetJsonAsync(url, ct).ConfigureAwait(false);
        return document is null ? Array.Empty<CatClawServerSong>() : ParseSongs(document.RootElement);
    }

    public Task<string?> ResolveStreamUrlAsync(int songId, CancellationToken ct = default)
        => Task.FromResult<string?>(_configured && songId > 0 ? ResolveStreamUrl(songId) : "");

    public string ResolveStreamUrl(int songId)
        => _configured && songId > 0 ? BaseUrl + CatClawServerRules.StreamPath(songId) : "";

    public string? CoverUrl(string? coverArtPath) => AssetUrl(coverArtPath);

    public string? AssetUrl(string? path) => CatClawServerRules.ResolveAssetUrl(BaseUrl, path);

    // ─────────────────────────── HTTP / JSON ───────────────────────────

    private string Url(string path) => BaseUrl + path;

    private async Task<JsonDocument?> GetJsonAsync(string url, CancellationToken ct)
    {
        LastError = null;
        if (!_configured)
        {
            LastError = "服务器地址无效（需要 http/https 绝对地址）";
            return null;
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(_timeout);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.TryAddWithoutValidation("Accept", "application/json");
            if (_apiKey is not null)
                request.Headers.TryAddWithoutValidation(CatClawServerRules.ApiKeyHeader, _apiKey);

            using HttpResponseMessage response = await _http
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                LastError = $"HTTP {(int)response.StatusCode}";
                return null;
            }

            string? body = await ReadBodyAsync(response, timeout.Token).ConfigureAwait(false);
            if (body is null)
            {
                LastError = "服务器响应过大";
                return null;
            }
            try
            {
                return JsonDocument.Parse(body);
            }
            catch (JsonException)
            {
                LastError = "服务器返回的不是有效 JSON";
                return null;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            LastError = "请求超时";
            return null;
        }
        catch (HttpRequestException error)
        {
            LastError = "连接失败：" + error.Message;
            return null;
        }
        catch (Exception error)
        {
            LastError = $"{error.GetType().Name}: {error.Message}";
            return null;
        }
    }

    private static async Task<string?> ReadBodyAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.Content.Headers.ContentLength is > MaxResponseBytes) return null;
        await using Stream stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        byte[] chunk = new byte[16 * 1024];
        int total = 0;
        while (true)
        {
            int read = await stream.ReadAsync(chunk, ct).ConfigureAwait(false);
            if (read <= 0) break;
            total += read;
            if (total > MaxResponseBytes) return null;
            buffer.Write(chunk, 0, read);
        }
        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    // ───────────────────────────── 歌曲解析 ─────────────────────────────

    /// <summary>
    /// 服务端可能直接回数组，也可能回 <c>{ songs: [...], total }</c> 包装；
    /// 单元素时还可能直接回对象（与 Subsonic 处理的容错一致）。
    /// </summary>
    private IReadOnlyList<CatClawServerSong> ParseSongs(JsonElement root)
    {
        if (root.ValueKind == JsonValueKind.Array) return MapSongs(root);
        if (root.ValueKind != JsonValueKind.Object)
        {
            LastError = "服务器返回格式不正确（songs 既不是数组也不是对象）";
            return Array.Empty<CatClawServerSong>();
        }

        foreach (string key in SongArrayKeys)
        {
            JsonElement? array = FindProperty(root, key);
            if (array is { ValueKind: JsonValueKind.Array } value) return MapSongs(value);
        }
        // 包装对象里没有数组 → 当作单首歌对象
        CatClawServerSong? single = MapSong(root);
        return single is null ? Array.Empty<CatClawServerSong>() : new[] { single };
    }

    private static List<CatClawServerSong> MapSongs(JsonElement array)
    {
        var result = new List<CatClawServerSong>(array.GetArrayLength());
        foreach (JsonElement element in array.EnumerateArray())
        {
            CatClawServerSong? song = MapSong(element);
            if (song is not null) result.Add(song);
        }
        return result;
    }

    private static CatClawServerSong? MapSong(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object) return null;
        JsonBag bag = JsonBag.From(element);
        return new CatClawServerSong(
            Id: bag.Int("id"),
            Title: bag.Str("title"),
            Artist: bag.Str("artist"),
            Album: bag.Str("album"),
            DurationSeconds: bag.Int("duration", "durationSeconds", "duration_seconds"),
            FilePath: bag.Str("filePath", "file_path", "path"),
            FileSize: bag.Long("fileSize", "file_size"),
            Bitrate: bag.Int("bitrate"),
            TrackNumber: bag.Int("trackNumber", "track_number"),
            Year: bag.Int("year"),
            Genre: bag.StrOrNull("genre"),
            ArtistId: bag.Long("artistId", "artist_id"),
            AlbumId: bag.Long("albumId", "album_id"),
            CoverArtPath: bag.StrOrNull("coverArtPath", "cover_art_path"),
            DateModified: bag.Long("dateModified", "date_modified"),
            LyricsPath: bag.StrOrNull("lyricsPath", "lyrics_path"));
    }

    private static JsonElement? FindProperty(JsonElement element, string name)
    {
        foreach (JsonProperty property in element.EnumerateObject())
        {
            if (NormalizeKey(property.Name) == NormalizeKey(name)) return property.Value;
        }
        return null;
    }

    private static string NormalizeKey(string key) => key.Replace("_", "").Replace("-", "").ToLowerInvariant();

    /// <summary>大小写/下划线不敏感的对象读取器（对齐 Android 的 intCI/longCI/strCI）。</summary>
    private sealed class JsonBag
    {
        private readonly Dictionary<string, JsonElement> _values;

        private JsonBag(Dictionary<string, JsonElement> values) => _values = values;

        public static JsonBag From(JsonElement element)
        {
            var values = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            foreach (JsonProperty property in element.EnumerateObject())
                values[NormalizeKey(property.Name)] = property.Value;
            return new JsonBag(values);
        }

        private JsonElement? Find(params string[] names)
        {
            foreach (string name in names)
            {
                if (_values.TryGetValue(NormalizeKey(name), out JsonElement value)) return value;
            }
            return null;
        }

        public int Int(params string[] names) => (int)Long(names);

        public long Long(params string[] names)
        {
            JsonElement? value = Find(names);
            if (value is not { } element) return 0;
            if (element.ValueKind == JsonValueKind.Number)
            {
                if (element.TryGetInt64(out long number)) return number;
                if (element.TryGetDouble(out double real)) return (long)real;
            }
            if (element.ValueKind == JsonValueKind.String &&
                long.TryParse(element.GetString(), out long parsed)) return parsed;
            return 0;
        }

        public string Str(params string[] names)
        {
            JsonElement? value = Find(names);
            if (value is not { } element) return "";
            return element.ValueKind switch
            {
                JsonValueKind.String => element.GetString() ?? "",
                JsonValueKind.Number => element.GetRawText(),
                JsonValueKind.True => "true",
                JsonValueKind.False => "false",
                _ => "",
            };
        }

        public string? StrOrNull(params string[] names)
        {
            string value = Str(names);
            return string.IsNullOrWhiteSpace(value) ? null : value;
        }
    }
}
