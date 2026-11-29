using System.Text.Json.Nodes;

namespace CatClawMusic.Core.Plugins;

/// <summary>
/// 插件市场清单（<c>index.json</c>）的契约层，逐条对齐 Android <c>PluginMarketRules.kt</c>
/// （其自身对应旧 C# <c>PluginMarketViewModel.ParseIndex</c>）。
///
/// 形状：根对象里 <c>$meta</c> 是市场自身信息，**其余每个根键就是一个插件的 plugin_id**
/// （形如 <c>author/name</c>）；字段用 snake_case（<c>display_name</c>/<c>download_url</c>/<c>sha256</c>）。
/// 清单由市场仓库 CI 维护，宿主只读。
/// </summary>
public sealed record MarketPlugin(
    string PluginId,
    string Name,
    string Author,
    string DisplayName,
    string Description,
    string ShortDescription,
    string Repo,
    string DownloadUrl,
    string Sha256,
    string Version,
    int Stars = -1,
    string UpdatedAt = "",
    IReadOnlyList<string>? Platforms = null,
    IReadOnlyList<string>? Tags = null)
{
    public IReadOnlyList<string> PlatformsOrEmpty => Platforms ?? Array.Empty<string>();
    public IReadOnlyList<string> TagsOrEmpty => Tags ?? Array.Empty<string>();
}

public sealed record MarketIndex(string Name, IReadOnlyList<MarketPlugin> Plugins);

public static class PluginMarketRules
{
    public const string MarketRepo = "kankejiang/CatClawMusic.PluginMarket";
    public const string DefaultMarketName = "插件市场";

    /// <summary>清单候选源，顺序即重试顺序：SHA 钉定直链 → <c>@main</c> CDN → raw 兜底。</summary>
    public static IReadOnlyList<string> IndexUrls(string? headSha = null)
    {
        var urls = new List<string>();
        if (!string.IsNullOrWhiteSpace(headSha))
            urls.Add($"https://cdn.jsdelivr.net/gh/{MarketRepo}@{headSha}/index.json");
        urls.Add($"https://cdn.jsdelivr.net/gh/{MarketRepo}@main/index.json");
        urls.Add($"https://raw.githubusercontent.com/{MarketRepo}/main/index.json");
        return urls;
    }

    /// <summary>取 main 的 HEAD SHA（拿不到就空着走 @main，属正常降级，不是错误）。</summary>
    public const string HeadShaUrl = "https://api.github.com/repos/kankejiang/CatClawMusic.PluginMarket/commits/main";

    /// <summary>从 GitHub commits API 响应里取 <c>sha</c>；解析不出来返回空串。</summary>
    public static string HeadShaFrom(string? text)
    {
        JsonNode? root = TryParse(text);
        return root is JsonObject obj && obj["sha"] is JsonValue value &&
               value.GetValueKind() == System.Text.Json.JsonValueKind.String
            ? value.GetValue<string>()
            : "";
    }

    /// <summary>解析清单；不是合法 JSON 或不是对象时返回 null（调用方据此提示「市场加载失败」）。</summary>
    public static MarketIndex? ParseIndex(string? text)
    {
        if (TryParse(text) is not JsonObject root) return null;

        string name = DefaultMarketName;
        var plugins = new List<MarketPlugin>();
        foreach ((string key, JsonNode? node) in root)
        {
            if (key == MetaKey)
            {
                string? metaName = Str(node as JsonObject, "name");
                if (!string.IsNullOrWhiteSpace(metaName)) name = metaName;
                continue;
            }
            if (node is not JsonObject entry) continue;

            // display_name 优先、回退 name：清单里两个都有，界面要的是能看的中文名。
            string display = Str(entry, "display_name") is { Length: > 0 } friendly
                ? friendly
                : Str(entry, "name") ?? "";
            plugins.Add(new MarketPlugin(
                key,
                Str(entry, "name") ?? "",
                Str(entry, "author") ?? "",
                display,
                Str(entry, "desc") ?? "",
                Str(entry, "short_desc") ?? "",
                Str(entry, "repo") ?? "",
                Str(entry, "download_url") ?? "",
                Str(entry, "sha256") ?? "",
                Str(entry, "version") ?? "",
                PluginPayloads.IntOrNull(entry["stars"]) ?? -1,
                Str(entry, "updated_at") ?? "",
                Strings(entry, "platforms"),
                Strings(entry, "tags")));
        }
        return new MarketIndex(name, plugins);
    }

    /// <summary>
    /// 已安装的是不是同一个插件：作者与插件名都忽略大小写地相等。
    /// 用 pluginId 整串比是不行的 —— 市场那边是 <c>author/name</c>、插件自己报的是 <c>name</c>。
    /// </summary>
    public static bool IsInstalled(MarketPlugin item, string installedAuthor, string installedId)
    {
        ArgumentNullException.ThrowIfNull(item);
        return string.Equals(item.Author, installedAuthor, StringComparison.OrdinalIgnoreCase) &&
               string.Equals(item.Name, installedId, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 简版版本比较：<paramref name="a"/> 是否比 <paramref name="b"/> 新（逐段数字比，缺段按 0）。
    /// 刻意不引入 semver：<c>1.0</c>、<c>v1.0.3</c>、<c>1.0.3-beta</c> 都出现过，非数字段按 0，
    /// 宁可漏报「可更新」也不给错误结论。开头 <c>v</c> 会被剥掉（与插件清单的严格比较不同）。
    /// </summary>
    public static bool IsNewerVersion(string? a, string? b)
    {
        var pa = NumericParts(a ?? "");
        var pb = NumericParts(b ?? "");
        for (int index = 0; index < Math.Max(pa.Count, pb.Count); index++)
        {
            int da = index < pa.Count ? pa[index] : 0;
            int db = index < pb.Count ? pb[index] : 0;
            if (da != db) return da > db;
        }
        return false;
    }

    private static List<int> NumericParts(string version) =>
        version.Trim()
            .TrimStart('v', 'V')
            .Split('.')
            .Select(part => int.TryParse(part.Trim(), out int value) ? value : 0)
            .ToList();

    private const string MetaKey = "$meta";

    private static JsonNode? TryParse(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        try
        {
            return JsonNode.Parse(raw);
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }

    private static string? Str(JsonObject? obj, string key) =>
        obj?[key] is JsonValue value && value.GetValueKind() == System.Text.Json.JsonValueKind.String
            ? value.GetValue<string>()
            : null;

    private static IReadOnlyList<string>? Strings(JsonObject obj, string key) =>
        obj[key] is JsonArray array
            ? array.OfType<JsonValue>()
                .Where(value => value.GetValueKind() == System.Text.Json.JsonValueKind.String)
                .Select(value => value.GetValue<string>())
                .ToList()
            : null;
}
