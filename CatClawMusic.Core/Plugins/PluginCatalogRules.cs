using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace CatClawMusic.Core.Plugins;

/// <summary>
/// 在线插件目录（catalog / release-manifest）的解析与版本比对规则。
/// 对齐 Android <c>lyrico/plugin/PluginCatalog.kt</c>，纯 JSON 运算，可在无网络环境单测。
///
/// 上游格式有过变更（实测），两种都支持：
/// <list type="bullet">
/// <item>旧 <c>catalog.json</c>：每条带 <c>downloadUrl</c>/<c>sha256</c>/<c>minHostApiVersion</c>；</item>
/// <item>当前 <c>release-manifest.json</c>：只有 <c>asset</c> 文件名，下载地址要按「清单目录 + 文件名」拼，
///   且不提供摘要 —— 此时下载后按「未校验」如实告知用户，**不能**当成校验通过。</item>
/// </list>
/// </summary>
public sealed record CatalogPlugin(
    string Id,
    string Name,
    int VersionCode,
    string VersionName,
    int ApiVersion,
    int MinHostApiVersion,
    string DownloadUrl,
    string Sha256,
    long Size,
    string Changelog)
{
    /// <summary>上游是否给了可校验摘要。</summary>
    public bool HasChecksum => !string.IsNullOrWhiteSpace(Sha256);
}

/// <summary>catalog 拉取/解析结果；<see cref="Error"/> 为 null 表示成功。</summary>
public sealed record CatalogResult(
    IReadOnlyList<CatalogPlugin> Plugins,
    int Incompatible,
    string? Error)
{
    public bool IsSuccess => Error is null;

    public static CatalogResult Ok(IReadOnlyList<CatalogPlugin> plugins, int incompatible) =>
        new(plugins, incompatible, null);

    public static CatalogResult Failed(string message) =>
        new(Array.Empty<CatalogPlugin>(), 0, message);
}

public static class PluginCatalogParser
{
    public const int SupportedSchemaVersion = 1;

    /// <summary>
    /// 解析 catalog。
    /// </summary>
    /// <param name="raw">清单原文。</param>
    /// <param name="hostApiVersion">当前宿主 API 版本；低于条目 <c>minHostApiVersion</c> 的条目计入 <c>Incompatible</c>，不入列表。</param>
    /// <param name="baseUrl">新格式里 <c>asset</c> 是相对文件名时，用来拼下载地址的前缀（清单 URL 去掉文件名）。</param>
    public static CatalogResult Parse(
        string? raw,
        int hostApiVersion,
        string? baseUrl = null)
    {
        JsonNode? root = TryParse(raw);
        if (root is not JsonObject obj) return CatalogResult.Failed("catalog 不是合法 JSON 对象");

        // schemaVersion 只出现在旧格式里；新格式没有这个字段，不能因此拒绝。
        int? schema = PluginPayloads.IntOrNull(obj["schemaVersion"]);
        if (schema is not null && schema.Value > SupportedSchemaVersion)
            return CatalogResult.Failed($"catalog 版本 {schema.Value} 高于支持版本 {SupportedSchemaVersion}");

        if (obj["plugins"] is not JsonArray array)
            return CatalogResult.Failed("catalog 缺少 plugins 数组");

        var plugins = new List<CatalogPlugin>();
        int incompatible = 0;
        foreach (JsonNode? element in array)
        {
            if (element is not JsonObject entry) continue;
            string? id = Str(entry, "id");
            if (string.IsNullOrWhiteSpace(id)) continue;

            string? asset = Str(entry, "asset");
            string? downloadUrl = Str(entry, "downloadUrl");
            string? url = !string.IsNullOrWhiteSpace(downloadUrl)
                ? downloadUrl
                : ResolveAssetUrl(asset, baseUrl);
            if (url is null) continue;

            int minHost = PluginPayloads.IntOrNull(entry["minHostApiVersion"]) ?? 1;
            if (minHost > hostApiVersion)
            {
                incompatible++;
                continue;
            }

            plugins.Add(new CatalogPlugin(
                id,
                Str(entry, "name") ?? id,
                PluginPayloads.IntOrNull(entry["versionCode"]) ?? 0,
                Str(entry, "versionName") ?? "",
                PluginPayloads.IntOrNull(entry["apiVersion"]) ?? 0,
                minHost,
                url,
                (Str(entry, "sha256") ?? "").Trim().ToLowerInvariant(),
                Long(entry, "size") ?? 0L,
                Str(entry, "changelog") ?? ""));
        }

        if (plugins.Count == 0 && array.Count > 0)
            return CatalogResult.Failed("清单里没有可用的插件条目（可能是上游格式又变了）");
        return CatalogResult.Ok(plugins, incompatible);
    }

    private static string? ResolveAssetUrl(string? asset, string? baseUrl)
    {
        if (string.IsNullOrWhiteSpace(asset)) return null;
        if (asset.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return asset;
        if (string.IsNullOrWhiteSpace(baseUrl)) return null;
        return baseUrl.TrimEnd('/') + "/" + asset.Trim();
    }

    private static string? Str(JsonObject obj, string key) =>
        obj[key] is JsonValue value && value.GetValueKind() == System.Text.Json.JsonValueKind.String
            ? value.GetValue<string>()
            : null;

    private static long? Long(JsonObject obj, string key) => obj[key] switch
    {
        JsonValue value when value.TryGetValue(out long parsed) => parsed,
        JsonValue value when value.GetValueKind() == System.Text.Json.JsonValueKind.String &&
                              long.TryParse(value.GetValue<string>(), NumberStyles.Integer, CultureInfo.InvariantCulture,
                                  out long textParsed) => textParsed,
        _ => null,
    };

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
}

/// <summary>已装版本与新版本的关系。</summary>
public enum PluginUpdateStatus
{
    /// <summary>未安装。</summary>
    NotInstalled,

    /// <summary>已是最新（versionCode 相同或更高）。</summary>
    UpToDate,

    /// <summary>有更新。</summary>
    UpdateAvailable,
}

public static class PluginUpdateChecker
{
    /// <summary>catalog 版本号高于本地版本号才算「有更新」。</summary>
    public static PluginUpdateStatus StatusOf(CatalogPlugin catalog, int? installedVersionCode)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        if (installedVersionCode is null) return PluginUpdateStatus.NotInstalled;
        return catalog.VersionCode > installedVersionCode.Value
            ? PluginUpdateStatus.UpdateAvailable
            : PluginUpdateStatus.UpToDate;
    }

    /// <summary>
    /// 下载后校验 SHA-256。上游没给摘要时返回 true 并把「未校验」交给调用方展示
    /// （调用方用 <see cref="CatalogPlugin.HasChecksum"/> 区分）。
    /// </summary>
    public static bool VerifySha256(ReadOnlySpan<byte> bytes, string? expectedSha256)
    {
        if (string.IsNullOrWhiteSpace(expectedSha256)) return true;
        string actual = Convert.ToHexString(SHA256.HashData(bytes));
        return string.Equals(actual, expectedSha256.Trim(), StringComparison.OrdinalIgnoreCase);
    }
}
