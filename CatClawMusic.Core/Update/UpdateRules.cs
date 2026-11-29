using System.Globalization;
using System.Text.Json;

namespace CatClawMusic.Core.Update;

/// <summary>GitHub release 的一条资产（纯 JSON 投影，不含业务语义）。</summary>
public sealed record ReleaseAssetInfo(string Name, string Url, long SizeBytes);

/// <summary>GitHub <c>releases/latest</c> 的纯 JSON 投影。</summary>
public sealed record ReleaseInfo(
    string TagName,
    string Version,
    string Name,
    string Body,
    string HtmlUrl,
    DateTimeOffset? PublishedAt,
    IReadOnlyList<ReleaseAssetInfo> Assets);

/// <summary>
/// 版本比较与 GitHub Release 解析，逐条对齐 Android <c>core/update/UpdateRules.kt</c>
/// （其语义来自 C# <c>UpdateService</c>）：
/// 只比**前三段**（<c>1.8.13.4</c> 与 <c>1.8.13</c> 视为相等），缺段/非数字段按 0，
/// tag 前缀 <c>v</c> 先剥掉。这三条任何一条改动都会让「有没有新版本」的判断翻转。
///
/// 平台资产匹配（<see cref="MatchWindowsAsset"/>）与 release 元信息（notes/URL/资产）是 Windows 新增：
/// Android 只取 tag 并跳浏览器，桌面端要能在「关于」页一次给全。
/// </summary>
public static class UpdateRules
{
    /// <summary>参与比较的版本段数（对齐 Android 的 <c>IntArray(3)</c>）。</summary>
    public const int VersionSegments = 3;

    /// <summary>release notes 截断上限（Windows 新增；markdown 全文可能上万字）。</summary>
    public const int MaxReleaseNotesChars = 4_000;

    /// <summary>截断标记。</summary>
    public const string TruncatedMarker = "\n…（发布说明已截断）";

    /// <summary>
    /// 解析三段版本号：按 <c>.</c> 切、逐段 trim 后转 int，缺段/非数字按 0。
    /// 只取前 <see cref="VersionSegments"/> 段，第四段起忽略。
    /// </summary>
    public static int[] ParseVersion(string? text)
    {
        string[] parts = (text ?? "0.0.0").Split('.');
        var result = new int[VersionSegments];
        for (int i = 0; i < VersionSegments; i++)
        {
            if (i >= parts.Length) continue;
            result[i] = int.TryParse(
                parts[i].Trim(),
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out int value)
                ? value
                : 0;
        }
        return result;
    }

    /// <summary>&gt;0 表示 <paramref name="a"/> 比 <paramref name="b"/> 新；只比前三段。</summary>
    public static int CompareVersion(string? a, string? b)
    {
        int[] left = ParseVersion(a);
        int[] right = ParseVersion(b);
        for (int i = 0; i < VersionSegments; i++)
        {
            if (left[i] > right[i]) return 1;
            if (left[i] < right[i]) return -1;
        }
        return 0;
    }

    /// <summary>
    /// 剥掉 tag 前缀的 <c>v</c>（大小写敏感，与 Android <c>removePrefix("v")</c> 一致），并 trim。
    /// </summary>
    public static string StripTagPrefix(string? tag)
    {
        string value = (tag ?? "").Trim();
        return value.StartsWith('v') ? value[1..] : value;
    }

    /// <summary>
    /// 从 <c>releases/latest</c> 响应取最新版本号（已剥 <c>v</c>）。
    /// 没有 <c>tag_name</c>、空串、非 JSON 对象都回 null —— 调用方把 null 当「没问到」，
    /// 不能回空串，否则界面会显示「发现新版本 」这种半截话。
    /// </summary>
    public static string? LatestVersionFrom(string? jsonText)
    {
        ReleaseInfo? release = ParseRelease(jsonText);
        return release is { Version.Length: > 0 } ? release.Version : null;
    }

    /// <summary>
    /// 解析 GitHub release JSON：<c>tag_name/name/body/html_url/published_at/assets[]</c>。
    /// 非法 JSON / 非对象返回 null；缺字段按空处理（不因为少一个 <c>name</c> 就整份作废）。
    /// </summary>
    public static ReleaseInfo? ParseRelease(string? jsonText)
    {
        if (string.IsNullOrWhiteSpace(jsonText)) return null;

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(jsonText, new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip,
            });
        }
        catch (JsonException)
        {
            return null;
        }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object) return null;
            JsonElement root = document.RootElement;

            string tagName = StringValue(root, "tag_name");
            var assets = new List<ReleaseAssetInfo>();
            if (root.TryGetProperty("assets", out JsonElement assetArray) &&
                assetArray.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement item in assetArray.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object) continue;
                    string name = StringValue(item, "name");
                    string url = StringValue(item, "browser_download_url");
                    if (name.Length == 0 || url.Length == 0) continue;
                    long size = 0;
                    if (item.TryGetProperty("size", out JsonElement sizeElement) &&
                        sizeElement.ValueKind == JsonValueKind.Number &&
                        sizeElement.TryGetInt64(out long parsedSize) &&
                        parsedSize > 0)
                    {
                        size = parsedSize;
                    }
                    assets.Add(new ReleaseAssetInfo(name, url, size));
                }
            }

            return new ReleaseInfo(
                TagName: tagName,
                Version: StripTagPrefix(tagName),
                Name: StringValue(root, "name"),
                Body: StringValue(root, "body"),
                HtmlUrl: StringValue(root, "html_url"),
                PublishedAt: ParseTimestamp(root),
                Assets: assets);
        }
    }

    /// <summary>
    /// release notes 截断（Windows 新增）：超长时截到 <paramref name="maxChars"/> 并追加标记。
    /// 不改变短文本；<c>null</c> 视为空串。
    /// </summary>
    public static string TruncateReleaseNotes(string? notes, int maxChars = MaxReleaseNotesChars)
    {
        string value = (notes ?? "").Trim();
        if (maxChars <= 0 || value.Length <= maxChars) return value;
        return value[..maxChars] + TruncatedMarker;
    }

    /// <summary>
    /// 匹配本平台（win-x64）的下载资产。匹配优先级固定，便于测试与用户预期：
    /// ① 名字含 <c>win-x64</c>/<c>win_x64</c> 且是 <c>.zip</c>；
    /// ② 名字含 <c>win-x64</c>/<c>win_x64</c> 的任意资产（安装包）。
    /// 明显属于其它平台的资产（arm64/linux/macos/darwin/android/apk）先排除，再退一步：
    /// ③ 名字含 windows/win 的 zip；④ 名字含 setup/installer 的可执行安装包。
    /// 都没有返回 null（界面只显示 release 页面链接）。
    /// </summary>
    public static ReleaseAssetInfo? MatchWindowsAsset(IReadOnlyList<ReleaseAssetInfo>? assets)
    {
        if (assets is null || assets.Count == 0) return null;

        // 其它平台先排除，避免只有 arm64/linux 包时误判成「有 Windows 包」
        var candidates = assets
            .Where(asset => !LooksOtherPlatform(asset.Name))
            .ToList();
        if (candidates.Count == 0) return null;

        ReleaseAssetInfo? match = candidates.FirstOrDefault(asset =>
            HasX64Marker(asset.Name) && asset.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase));
        match ??= candidates.FirstOrDefault(asset => HasX64Marker(asset.Name));
        match ??= candidates.FirstOrDefault(asset =>
            (asset.Name.Contains("windows", StringComparison.OrdinalIgnoreCase) ||
             asset.Name.Contains("win", StringComparison.OrdinalIgnoreCase)) &&
            asset.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase));
        match ??= candidates.FirstOrDefault(asset =>
            (asset.Name.Contains("setup", StringComparison.OrdinalIgnoreCase) ||
             asset.Name.Contains("installer", StringComparison.OrdinalIgnoreCase)) &&
            (asset.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
             asset.Name.EndsWith(".msi", StringComparison.OrdinalIgnoreCase)));
        return match;
    }

    private static bool HasX64Marker(string name) =>
        name.Contains("win-x64", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("win_x64", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("windows-x64", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("windows_x64", StringComparison.OrdinalIgnoreCase);

    private static bool LooksOtherPlatform(string name) =>
        name.Contains("arm64", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("aarch64", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("linux", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("macos", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("darwin", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("android", StringComparison.OrdinalIgnoreCase) ||
        name.EndsWith(".apk", StringComparison.OrdinalIgnoreCase);

    private static string StringValue(JsonElement element, string property) =>
        element.TryGetProperty(property, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? ""
            : "";

    private static DateTimeOffset? ParseTimestamp(JsonElement root)
    {
        if (!root.TryGetProperty("published_at", out JsonElement value) ||
            value.ValueKind != JsonValueKind.String)
        {
            return null;
        }
        string? raw = value.GetString();
        return DateTimeOffset.TryParse(
            raw,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal,
            out DateTimeOffset parsed)
            ? parsed
            : null;
    }
}
