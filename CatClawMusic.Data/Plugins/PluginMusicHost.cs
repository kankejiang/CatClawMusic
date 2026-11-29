using System.Text.Json;
using System.Text.Json.Nodes;
using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Plugins;

namespace CatClawMusic.Data.Plugins;

/// <summary>
/// 一个可用插件 = 一个音乐来源：初始化协商 → 搜索 → 取流 → 歌词（→ 歌单）。
/// 对应 Android <c>PluginMusicSource</c>，把 <see cref="IPluginChannel"/>（报文）接到应用音乐来源上。
///
/// 三条规矩：
/// <list type="number">
/// <item>失败收敛成空值/null，不抛异常（一个源坏了不该让整次搜索失败；只有调用方取消才抛）；</item>
/// <item>能力以清单为准，但清单不写就不限制（老插件不必为兼容补 capabilities）；</item>
/// <item>初始化必须协商协议版本 —— 版本不匹配就当这个插件不可用，
///   而不是带着未知语义硬调。</item>
/// </list>
/// </summary>
public sealed class PluginMusicHost : IPluginHost
{
    private const string CapabilitySearch = "search";
    private const string CapabilityPlay = "play";
    private const string CapabilityLyrics = "lyrics";
    private const string CapabilityPlaylist = "playlist";

    private readonly IPluginChannel _channel;
    private readonly string _hostPlatform;
    private readonly string _hostVersion;
    private readonly Action<string>? _log;
    private readonly HashSet<string> _declaredCapabilities;

    public PluginMusicHost(
        PluginManifest manifest,
        IPluginChannel channel,
        string? hostPlatform = null,
        string? hostVersion = null,
        Action<string>? log = null)
    {
        Manifest = manifest ?? throw new ArgumentNullException(nameof(manifest));
        _channel = channel ?? throw new ArgumentNullException(nameof(channel));
        _hostPlatform = string.IsNullOrWhiteSpace(hostPlatform) ? PluginHostInfo.Platform : hostPlatform;
        _hostVersion = string.IsNullOrWhiteSpace(hostVersion) ? PluginHostInfo.Version : hostVersion;
        _log = log;
        _declaredCapabilities = new HashSet<string>(
            manifest.Capabilities ?? Array.Empty<string>(),
            StringComparer.OrdinalIgnoreCase);
    }

    public PluginManifest Manifest { get; }

    public bool IsInitialized { get; private set; }

    public string? LastError { get; private set; }

    /// <summary>清单没写能力 = 不限制；写了就按写的来。</summary>
    public bool Supports(string capability) =>
        _declaredCapabilities.Count == 0 || _declaredCapabilities.Contains(capability);

    public async Task<bool> InitializeAsync(CancellationToken ct = default)
    {
        var parameters = new JsonObject
        {
            ["protocol"] = PluginProtocol.Version,
            ["platform"] = _hostPlatform,
            ["host_version"] = _hostVersion,
        };
        PluginRpcResponse response = await _channel
            .RequestAsync(PluginProtocol.MethodInitialize, parameters, ct)
            .ConfigureAwait(false);
        if (response.IsError)
        {
            IsInitialized = false;
            LastError = $"初始化失败：{response.ErrorMessage}";
            _log?.Invoke($"[plugin:{Manifest.Id}] {LastError}");
            return false;
        }

        int? reported = ProtocolFrom(response.Result);
        if (reported is null)
        {
            IsInitialized = false;
            LastError = "插件初始化响应缺少 protocol 字段";
            _log?.Invoke($"[plugin:{Manifest.Id}] {LastError}");
            return false;
        }
        if (!PluginProtocol.Negotiate(reported.Value))
        {
            IsInitialized = false;
            LastError = $"协议版本 {reported.Value} 不支持，本宿主只认 {PluginProtocol.Version}";
            _log?.Invoke($"[plugin:{Manifest.Id}] {LastError}");
            return false;
        }

        IsInitialized = true;
        LastError = null;
        return true;
    }

    /// <summary>健康检查 = 重新协商一次协议（幂等）。失败会把 <see cref="IsInitialized"/> 置回 false。</summary>
    public Task<bool> HealthAsync(CancellationToken ct = default) => InitializeAsync(ct);

    public async Task<IReadOnlyList<PluginRpcSong>> SearchAsync(
        string keyword,
        int page = PluginPayloads.FirstPage,
        int pageSize = PluginPayloads.DefaultSearchPageSize,
        CancellationToken ct = default)
    {
        if (!Supports(CapabilitySearch)) return Array.Empty<PluginRpcSong>();
        PluginRpcResponse response = await _channel
            .RequestAsync(PluginProtocol.MethodSearch, PluginPayloads.SearchParams(keyword, page, pageSize), ct)
            .ConfigureAwait(false);
        if (response.IsError)
        {
            LastError = response.ErrorMessage;
            return Array.Empty<PluginRpcSong>();
        }
        // 有的插件把数组包成 {"songs": [...]}：两种都认（对齐 Android 的宽松态度）。
        JsonNode? result = response.Result;
        if (result is JsonObject wrapped) result = wrapped["songs"] ?? wrapped["data"];
        return PluginRpcSong.ListFrom(result);
    }

    public async Task<string?> GetPlayUrlAsync(PluginRpcSong song, int quality = 0, CancellationToken ct = default)
    {
        if (!Supports(CapabilityPlay)) return null;
        PluginRpcResponse response = await _channel
            .RequestAsync(PluginProtocol.MethodGetPlayUrl, PluginPayloads.PlayUrlParams(song, quality), ct)
            .ConfigureAwait(false);
        if (response.IsError)
        {
            LastError = response.ErrorMessage;
            return null;
        }
        return PluginPayloads.PlayUrlFrom(response.Result);
    }

    public async Task<PluginPayloads.LyricsStreams?> GetLyricsAsync(
        PluginRpcSong song,
        CancellationToken ct = default)
    {
        if (!Supports(CapabilityLyrics)) return null;
        PluginRpcResponse response = await _channel
            .RequestAsync(PluginProtocol.MethodGetLyrics, PluginPayloads.LyricsParams(song), ct)
            .ConfigureAwait(false);
        if (response.IsError)
        {
            LastError = response.ErrorMessage;
            return null;
        }
        return PluginPayloads.LyricsFrom(response.Result);
    }

    public async Task<IReadOnlyList<PluginPayloads.PluginRpcPlaylist>> GetPlaylistsAsync(
        string? category = null,
        CancellationToken ct = default)
    {
        if (!Supports(CapabilityPlaylist)) return Array.Empty<PluginPayloads.PluginRpcPlaylist>();
        PluginRpcResponse response = await _channel
            .RequestAsync(PluginProtocol.MethodGetPlaylists, PluginPayloads.PlaylistsParams(category), ct)
            .ConfigureAwait(false);
        if (response.IsError)
        {
            LastError = response.ErrorMessage;
            return Array.Empty<PluginPayloads.PluginRpcPlaylist>();
        }
        JsonNode? result = response.Result;
        if (result is JsonObject wrapped) result = wrapped["playlists"] ?? wrapped["data"];
        return PluginPayloads.PluginRpcPlaylist.ListFrom(result);
    }

    public async Task<IReadOnlyList<PluginRpcSong>> GetPlaylistSongsAsync(
        string playlistId,
        int page = PluginPayloads.FirstPage,
        int pageSize = PluginPayloads.DefaultPlaylistPageSize,
        CancellationToken ct = default)
    {
        if (!Supports(CapabilityPlaylist)) return Array.Empty<PluginRpcSong>();
        PluginRpcResponse response = await _channel
            .RequestAsync(
                PluginProtocol.MethodGetPlaylistSongs,
                PluginPayloads.PlaylistSongsParams(playlistId, page, pageSize),
                ct)
            .ConfigureAwait(false);
        if (response.IsError)
        {
            LastError = response.ErrorMessage;
            return Array.Empty<PluginRpcSong>();
        }
        JsonNode? result = response.Result;
        if (result is JsonObject wrapped) result = wrapped["songs"] ?? wrapped["data"];
        return PluginRpcSong.ListFrom(result);
    }

    public async ValueTask DisposeAsync() => await _channel.DisposeAsync().ConfigureAwait(false);

    /// <summary>初始化响应既可能回 <c>{"protocol": 2}</c> 也可能直接回 <c>2</c>（同取流/歌词结果的宽松态度）。</summary>
    private static int? ProtocolFrom(JsonNode? result) => result switch
    {
        JsonValue value when value.TryGetValue(out int number) => number,
        JsonValue value when value.GetValueKind() == JsonValueKind.String &&
                              int.TryParse(value.GetValue<string>(), out int text) => text,
        JsonObject obj => PluginPayloads.IntOrNull(obj["protocol"]),
        _ => null,
    };
}
