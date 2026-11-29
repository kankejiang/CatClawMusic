using System.Diagnostics;
using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Diagnostics;
using CatClawMusic.Core.Lyrics;

namespace CatClawMusic.Data.Lyrics;

/// <summary>
/// LRCLIB 客户端（https://lrclib.net/api），移植自 Android <c>lyrico/search/LrclibClient.kt</c>。
///
/// LRCLIB 是免费开放歌词库：<c>/api/search</c> 按 歌名+艺人(+专辑) 模糊搜，
/// <c>/api/get</c> 按 歌名+艺人+时长(+专辑) 精确取。这里两路都实现：
///  - 歌词匹配页用 search 拿候选列表；
///  - 批量「匹配歌词」用 get 精确命中（命中时最省事、最准），未命中退回搜索第一条（<see cref="ILyricsSearchService.AutoMatchAsync"/>）。
///
/// <c>syncedLyrics</c> 是带行时间戳的 LRC，<c>plainLyrics</c> 是无时间戳纯文本 —— 前者优先。
/// 失败一律收敛为「空结果 + <see cref="LastError"/>」，不把网络异常抛给 UI。
/// </summary>
public sealed class LrclibClient : ILyricsSearchService, IDisposable
{
    /// <summary>来源标识，写进 <see cref="LyricsSearchCandidate.SourceId"/>。</summary>
    public const string SourceId = "lrclib";

    /// <summary>来源显示名，界面徽标用。</summary>
    public const string SourceName = "LRCLIB";

    /// <summary>与 Android 完全一致的 API 基地址。</summary>
    public const string DefaultBaseUrl = "https://lrclib.net/api";

    /// <summary>与 Android 完全一致的 User-Agent（LRCLIB 要求可识别的 UA）。</summary>
    public const string UserAgent = "CatClawMusic/1.0 (https://github.com/kankejiang/CatClawMusic)";

    /// <summary>单次请求超时；对齐 Android <c>LyricsSearchService.perSourceTimeoutMs</c> 的 15s。</summary>
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(15);

    /// <summary>Android 端日志 TAG，便于两端日志对齐排查。</summary>
    public const string LogTag = "LyricoSearch";

    /// <summary>搜索结果上限（服务端一次给多少由 LRCLIB 决定，这里只截断展示条数）。</summary>
    public const int MaxLimit = 100;

    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly string _baseUrl;
    private readonly IDiagnosticService? _diagnostics;
    private readonly TimeSpan _timeout;

    /// <param name="http">可注入的 HttpClient（测试用 stub）；为空时自建并随 <see cref="Dispose"/> 释放。</param>
    /// <param name="baseUrl">API 基地址，默认 <see cref="DefaultBaseUrl"/>。</param>
    /// <param name="diagnostics">可选诊断日志；为空则只写 <see cref="LastError"/>。</param>
    /// <param name="timeout">单次请求超时，默认 15s。</param>
    public LrclibClient(
        HttpClient? http = null,
        string baseUrl = DefaultBaseUrl,
        IDiagnosticService? diagnostics = null,
        TimeSpan? timeout = null)
    {
        _ownsHttp = http is null;
        _http = http ?? new HttpClient();
        _baseUrl = string.IsNullOrWhiteSpace(baseUrl) ? DefaultBaseUrl : baseUrl.TrimEnd('/');
        _diagnostics = diagnostics;
        _timeout = timeout is { TotalMilliseconds: > 0 } ? timeout.Value : DefaultTimeout;
    }

    /// <inheritdoc />
    public string? LastError { get; private set; }

    /// <inheritdoc />
    public async Task<IReadOnlyList<LyricsSearchCandidate>> SearchAsync(
        LyricsSearchTarget target,
        int limit = 20,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        LastError = null;

        string queryTitle = LyricsSearchRules.CleanQueryTitle(target.Title);
        if (queryTitle.Length == 0) queryTitle = target.Title.Trim();

        string url = BuildUrl(
            "search",
            ("track_name", queryTitle),
            ("artist_name", target.Artist.Trim()),
            ("album_name", target.Album.Trim()));

        string? body = await GetAsync(url, ct).ConfigureAwait(false);
        if (body is null) return Array.Empty<LyricsSearchCandidate>();

        List<LyricsSearchCandidate>? parsed = ParseSearchResponse(body);
        if (parsed is null) return Array.Empty<LyricsSearchCandidate>();

        IReadOnlyList<LyricsSearchCandidate> ranked = LyricsRanking.Rank(
            target,
            LyricsRanking.Dedupe(parsed));
        int take = Math.Clamp(limit, 1, MaxLimit);
        return ranked.Count <= take ? ranked : ranked.Take(take).ToList();
    }

    /// <inheritdoc />
    public async Task<LyricsSearchCandidate?> GetExactAsync(
        LyricsSearchTarget target,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        // 与 Android 一致：精确接口必须有歌名和时长，否则直接放弃（不发请求）。
        if (string.IsNullOrWhiteSpace(target.Title) || target.DurationMs <= 0) return null;

        LastError = null;
        string durationSeconds = (target.DurationMs / 1000L).ToString(CultureInfo.InvariantCulture);
        string url = BuildUrl(
            "get",
            ("track_name", target.Title.Trim()),
            ("artist_name", target.Artist.Trim()),
            ("duration", durationSeconds),
            ("album_name", target.Album.Trim()));

        string? body = await GetAsync(url, ct).ConfigureAwait(false);
        if (body is null) return null;

        LyricsSearchCandidate? candidate = ParseSingleResponse(body);
        return candidate is { HasContent: true } ? candidate : null;
    }

    public void Dispose()
    {
        if (_ownsHttp) _http.Dispose();
    }

    /// <summary>
    /// 拼请求地址。空参数（如专辑未知）整条省略，与 Android 的 <c>if (album.isNotBlank())</c> 一致；
    /// 转义用 <see cref="Uri.EscapeDataString"/>（空格为 %20，与 OkHttp 一致）。
    /// </summary>
    private string BuildUrl(string endpoint, params (string Key, string Value)[] parameters)
    {
        var builder = new System.Text.StringBuilder(_baseUrl.Length + 96);
        builder.Append(_baseUrl).Append('/').Append(endpoint);
        char separator = '?';
        foreach ((string key, string value) in parameters)
        {
            if (string.IsNullOrWhiteSpace(value)) continue;
            builder.Append(separator).Append(key).Append('=')
                   .Append(Uri.EscapeDataString(value.Trim()));
            separator = '&';
        }
        return builder.ToString();
    }

    private async Task<string?> GetAsync(string url, CancellationToken ct)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(_timeout);
        long started = Stopwatch.GetTimestamp();

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);

            using HttpResponseMessage response = await _http
                .SendAsync(request, HttpCompletionOption.ResponseContentRead, timeoutCts.Token)
                .ConfigureAwait(false);

            double elapsedMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            if (!response.IsSuccessStatusCode)
            {
                int code = (int)response.StatusCode;
                LastError = $"LRCLIB HTTP {code}（{elapsedMs:0}ms）";
                _diagnostics?.Log(DiagnosticLevel.Warn, LogTag, $"{LastError} {url}");
                return null;
            }

            string body = await response.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
            _diagnostics?.Log(DiagnosticLevel.Debug, LogTag, $"LRCLIB 请求成功（{elapsedMs:0}ms）");
            return body;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // 只有本客户端的超时预算用完才会走到这里；调用方取消按 .NET 约定继续向上抛。
            LastError = $"LRCLIB 请求超时（{_timeout.TotalSeconds:0}s）";
            _diagnostics?.Log(DiagnosticLevel.Warn, LogTag, $"{LastError} {url}");
            return null;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (HttpRequestException ex)
        {
            LastError = $"LRCLIB 请求失败：{ex.GetType().Name}: {ex.Message}";
            _diagnostics?.Log(DiagnosticLevel.Warn, LogTag, $"{LastError} {url}");
            return null;
        }
        catch (IOException ex)
        {
            LastError = $"LRCLIB 请求失败：{ex.GetType().Name}: {ex.Message}";
            _diagnostics?.Log(DiagnosticLevel.Warn, LogTag, $"{LastError} {url}");
            return null;
        }
    }

    /// <summary>解析 <c>/api/search</c> 的 JSON 数组；JSON 非法时返回 null 并写 <see cref="LastError"/>。</summary>
    private List<LyricsSearchCandidate>? ParseSearchResponse(string body)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(body);
            if (document.RootElement.ValueKind != JsonValueKind.Array) return new List<LyricsSearchCandidate>();

            var candidates = new List<LyricsSearchCandidate>();
            foreach (JsonElement element in document.RootElement.EnumerateArray())
            {
                if (element.ValueKind != JsonValueKind.Object) continue;
                LyricsSearchCandidate candidate = ToCandidate(element);
                // Android 在客户端就丢掉没有正文的条目（LRCLIB 会把纯音乐也返回）。
                if (candidate.HasContent) candidates.Add(candidate);
            }
            return candidates;
        }
        catch (JsonException ex)
        {
            LastError = $"LRCLIB 响应解析失败：{ex.Message}";
            _diagnostics?.Log(DiagnosticLevel.Warn, LogTag, LastError);
            return null;
        }
    }

    /// <summary>解析 <c>/api/get</c> 的单个 JSON 对象；非法 JSON 返回 null。</summary>
    private LyricsSearchCandidate? ParseSingleResponse(string body)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(body);
            return document.RootElement.ValueKind == JsonValueKind.Object
                ? ToCandidate(document.RootElement)
                : null;
        }
        catch (JsonException ex)
        {
            LastError = $"LRCLIB 响应解析失败：{ex.Message}";
            _diagnostics?.Log(DiagnosticLevel.Warn, LogTag, LastError);
            return null;
        }
    }

    /// <summary>把 LRCLIB 的一条 JSON 记录映射成候选（字段名与 Android 一致）。</summary>
    private static LyricsSearchCandidate ToCandidate(JsonElement element)
    {
        string synced = StringValue(element, "syncedLyrics");
        string plain = StringValue(element, "plainLyrics");
        bool instrumental = BoolValue(element, "instrumental");

        string text = instrumental
            ? ""
            : !string.IsNullOrWhiteSpace(synced) ? synced : plain;

        return new LyricsSearchCandidate
        {
            SourceId = SourceId,
            SourceName = SourceName,
            TrackTitle = StringValue(element, "trackName"),
            Artist = StringValue(element, "artistName"),
            Album = StringValue(element, "albumName"),
            DurationMs = DurationMsOf(element),
            LyricsText = text,
            IsInstrumental = instrumental,
            HasSyncedLyrics = !instrumental && LyricsSearchRules.LooksSyncedLyrics(text),
        };
    }

    /// <summary>LRCLIB 的 <c>duration</c> 是「秒」（可能带小数），统一到毫秒；截断对齐 Kotlin <c>toLong()</c>。</summary>
    private static long DurationMsOf(JsonElement element)
    {
        if (!element.TryGetProperty("duration", out JsonElement value)) return 0L;
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetDouble(out double seconds)) return 0L;
        if (seconds <= 0) return 0L;
        return (long)(seconds * 1000d);
    }

    private static string StringValue(JsonElement element, string property) =>
        element.TryGetProperty(property, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? ""
            : "";

    /// <summary>
    /// 布尔读法兼容两种写法：JSON <c>true</c> 与字符串 <c>"true"</c>
    /// （Android 用的是 <c>JsonPrimitive.content == "true"</c>，两者都能命中）。
    /// </summary>
    private static bool BoolValue(JsonElement element, string property)
    {
        if (!element.TryGetProperty(property, out JsonElement value)) return false;
        return value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.String => string.Equals(value.GetString(), "true", StringComparison.OrdinalIgnoreCase),
            _ => false,
        };
    }
}
