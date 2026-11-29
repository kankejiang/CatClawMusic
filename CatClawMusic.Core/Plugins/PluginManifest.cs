using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace CatClawMusic.Core.Plugins;

/// <summary>插件协议 v2 清单；键名与 Android `PluginManifest` 保持一致。</summary>
public sealed record PluginManifest(
    int ProtocolVersion,
    string Id,
    string Name,
    string Version,
    string Author = "",
    string Description = "",
    IReadOnlyList<string> Platforms = null!,
    IReadOnlyList<string> Capabilities = null!,
    string Entrypoint = "",
    string MinHostVersion = "",
    int TimeoutMs = 8_000,
    string Sha256 = "",
    string UpdateUrl = "")
{
    public const int SupportedProtocol = 2;
    public const int DefaultTimeoutMs = 8_000;

    public static readonly IReadOnlySet<string> KnownCapabilities = new HashSet<string>(
        new[] { "search", "play", "lyrics", "playlist", "fm", "daily", "cover" },
        StringComparer.OrdinalIgnoreCase);

    public IReadOnlySet<string> EffectiveCapabilities => Capabilities
        .Where(c => KnownCapabilities.Contains(c))
        .ToHashSet(StringComparer.OrdinalIgnoreCase);

    public static PluginManifest? FromJson(string text)
    {
        try
        {
            var obj = JsonNode.Parse(text) as JsonObject;
            if (obj is null) return null;
            return new PluginManifest(
                Int(obj, "protocolVersion"),
                Str(obj, "id"),
                Str(obj, "name"),
                Str(obj, "version"),
                Str(obj, "author"),
                Str(obj, "description"),
                Strings(obj, "platforms"),
                Strings(obj, "capabilities"),
                Str(obj, "entrypoint"),
                Str(obj, "minHostVersion"),
                Math.Clamp(Int(obj, "timeoutMs") is > 0 ? Int(obj, "timeoutMs") : DefaultTimeoutMs, 1_000, 120_000),
                Str(obj, "sha256"),
                Str(obj, "updateUrl"));
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string Str(JsonObject obj, string key) =>
        obj[key] is JsonValue value && value.GetValueKind() == JsonValueKind.String
            ? value.GetValue<string>()
            : "";

    private static int Int(JsonObject obj, string key) =>
        obj[key] is JsonValue value && value.TryGetValue(out int parsed) ? parsed : 0;

    private static IReadOnlyList<string> Strings(JsonObject obj, string key) =>
        obj[key] is JsonArray array
            ? array.OfType<JsonValue>()
                .Where(v => v.GetValueKind() == JsonValueKind.String)
                .Select(v => v.GetValue<string>())
                .ToList()
            : Array.Empty<string>();
}

public sealed record ManifestProblem(string Code, string Message);

public static class PluginManifestRules
{
    private static readonly Regex IdPattern = new("^[a-z0-9][a-z0-9-]*$", RegexOptions.Compiled);

    public static ManifestProblem? Validate(this PluginManifest manifest, string hostPlatform)
    {
        if (string.IsNullOrWhiteSpace(manifest.Id)) return new ManifestProblem("missing-id", "缺少 id");
        if (!IdPattern.IsMatch(manifest.Id)) return new ManifestProblem("bad-id", "id 只能用小写字母、数字和连字符");
        if (manifest.ProtocolVersion != PluginManifest.SupportedProtocol)
            return new ManifestProblem(
                "protocol",
                $"协议版本 {manifest.ProtocolVersion} 不支持，本宿主只认 {PluginManifest.SupportedProtocol}");
        if (manifest.Platforms.Count > 0 &&
            !manifest.Platforms.Any(p => p.Equals(hostPlatform, StringComparison.OrdinalIgnoreCase)))
            return new ManifestProblem("platform", $"该插件不提供 {hostPlatform} 版本");
        return null;
    }

    public static bool HostSatisfies(string hostVersion, PluginManifest manifest) =>
        string.IsNullOrWhiteSpace(manifest.MinHostVersion) ||
        CompareVersions(hostVersion, manifest.MinHostVersion) >= 0;

    /// <summary>
    /// 扫描/安装时的完整校验：清单自身（id/协议/平台）+ 宿主版本是否满足 <c>minHostVersion</c>。
    /// 平台不匹配算「这台机器跳过」，宿主太旧算「需要升级宿主」，两者都保留为具名问题而不是静默丢弃。
    /// </summary>
    public static ManifestProblem? ValidateForHost(
        this PluginManifest manifest,
        string hostPlatform,
        string hostVersion)
    {
        ManifestProblem? problem = manifest.Validate(hostPlatform);
        if (problem is not null) return problem;
        return HostSatisfies(hostVersion, manifest)
            ? null
            : new ManifestProblem("host", $"需要宿主 {manifest.MinHostVersion} 及以上");
    }

    public static int CompareVersions(string a, string b)
    {
        var pa = NumericSegments(a);
        var pb = NumericSegments(b);
        int count = Math.Max(pa.Count, pb.Count);
        for (int i = 0; i < count; i++)
        {
            int x = i < pa.Count ? pa[i] : 0;
            int y = i < pb.Count ? pb[i] : 0;
            if (x != y) return x > y ? 1 : -1;
        }
        return 0;
    }

    private static List<int> NumericSegments(string version) =>
        version.Split('-')[0]
            .Split('.')
            .Select(s => int.TryParse(new string(s.TakeWhile(char.IsDigit).ToArray()), out int n) ? n : 0)
            .ToList();
}

/// <summary>插件目录扫描结果；Problem 为 null 表示可用。</summary>
public sealed record PluginDescriptor(
    string Directory,
    PluginManifest? Manifest,
    ManifestProblem? Problem);

public interface IPluginRegistry
{
    IReadOnlyList<PluginDescriptor> Plugins { get; }
    Task<IReadOnlyList<PluginDescriptor>> ScanAsync(CancellationToken ct = default);
}
