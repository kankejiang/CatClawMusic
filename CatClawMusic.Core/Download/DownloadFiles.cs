using System.Text;

namespace CatClawMusic.Core.Download;

/// <summary>
/// 下载目录的文件名与断点文件命名规则 —— 对齐 Android <c>core/download/FileNames.kt</c>，
/// 并补上 Windows 才有的坑：保留设备名（CON/PRN/…）、结尾点与空格、<c>&lt;&gt;:"|?*</c>。
///
/// 这是下载目录唯一的路径守卫：音乐源与 AI 工具回传的文件名完全不可信，
/// 规则要一次到位，否则 <c>..</c>、<c>a/b</c> 这类名字会写到目录外。
/// </summary>
public static class DownloadFiles
{
    /// <summary>清洗后为空时的兜底名（与 Android <c>FileNames.FALLBACK</c> 同值）。</summary>
    public const string Fallback = "download.bin";

    /// <summary>单段名字上限，给 <c>.part</c>/<c>.part.json</c> 后缀留余量。</summary>
    public const int MaxLength = 120;

    /// <summary>未完成文件的临时后缀。</summary>
    public const string PartSuffix = ".part";

    /// <summary>断点元数据后缀（与 <c>.part</c> 同名前缀，成对清理）。</summary>
    public const string MetaSuffix = ".part.json";

    /// <summary>URL 里拿不到扩展名时的默认值（Windows 侧历史行为）。</summary>
    public const string DefaultExtension = ".mp3";

    private static readonly char[] InvalidChars = { '\\', '/', ':', '*', '?', '"', '<', '>', '|' };

    private static readonly HashSet<string> ReservedNames = BuildReservedNames();

    /// <summary>把远端给的任意名字洗成一个安全的单段文件名。</summary>
    public static string Sanitize(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return Fallback;

        var builder = new StringBuilder(raw.Length);
        foreach (char c in raw)
        {
            if (c < ' ' || c == '\u007f' || Array.IndexOf(InvalidChars, c) >= 0) builder.Append('_');
            else builder.Append(c);
        }

        // 开头所有的点都去掉：只去一个是 Android 修过的 bug（".." 会留下 "."，就是下载目录本身）。
        string name = builder.ToString().TrimStart('.').Trim();
        name = name.TrimEnd('.', ' ');
        if (name.Length == 0 || name == "." || name == "..") return Fallback;
        if (name.Length > MaxLength) name = name[..MaxLength].TrimEnd('.', ' ');
        if (name.Length == 0) return Fallback;
        if (IsReservedDeviceName(name)) name = "_" + name;
        return name;
    }

    /// <summary>
    /// 目标文件名：清洗后若没有可用扩展名，再从 URL 补一个（Windows 历史行为）。
    /// 已有扩展名时**不覆盖**（<c>song.flac</c> 不会被 URL 的 <c>.mp3</c> 改成双后缀）。
    /// </summary>
    public static string TargetName(string? suggestedName, string urlOrPath)
    {
        string name = Sanitize(suggestedName);
        if (HasUsableExtension(name)) return name;
        string extension = ExtensionOf(urlOrPath);
        return extension.Length > 0 ? name + extension : name + DefaultExtension;
    }

    public static string PartName(string targetName) => targetName + PartSuffix;

    public static string MetaName(string targetName) => targetName + MetaSuffix;

    /// <summary>是不是下载器自己的中间产物（<c>.part</c> / <c>.part.json</c>），目录清单要滤掉。</summary>
    public static bool IsInternalArtifact(string fileName) =>
        fileName.EndsWith(PartSuffix, StringComparison.OrdinalIgnoreCase) ||
        fileName.EndsWith(MetaSuffix, StringComparison.OrdinalIgnoreCase);

    /// <summary>从 URL / 路径里取小写扩展名（含点）；不可用返回空串。</summary>
    public static string ExtensionOf(string urlOrPath)
    {
        if (string.IsNullOrWhiteSpace(urlOrPath)) return "";
        string path = urlOrPath;
        int query = path.IndexOfAny(new[] { '?', '#' });
        if (query >= 0) path = path[..query];
        int slash = path.LastIndexOfAny(new[] { '/', '\\' });
        if (slash >= 0) path = path[(slash + 1)..];
        int dot = path.LastIndexOf('.');
        if (dot <= 0 || dot == path.Length - 1) return "";
        string extension = path[dot..].ToLowerInvariant();
        if (extension.Length is < 2 or > 6) return "";
        for (int i = 1; i < extension.Length; i++)
        {
            if (!char.IsLetterOrDigit(extension[i])) return "";
        }
        return extension;
    }

    private static bool HasUsableExtension(string name)
    {
        string extension = ExtensionOf(name);
        return extension.Length > 0;
    }

    private static bool IsReservedDeviceName(string name)
    {
        int dot = name.IndexOf('.');
        string stem = (dot < 0 ? name : name[..dot]).TrimEnd(' ');
        return ReservedNames.Contains(stem);
    }

    private static HashSet<string> BuildReservedNames()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "CON", "PRN", "AUX", "NUL" };
        for (int i = 1; i <= 9; i++)
        {
            names.Add("COM" + i);
            names.Add("LPT" + i);
        }
        return names;
    }
}
