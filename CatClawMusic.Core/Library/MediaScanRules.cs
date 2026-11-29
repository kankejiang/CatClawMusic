namespace CatClawMusic.Core.Library;

/// <summary>
/// 扫描入库的纯规则（对齐 Android <c>core/library/MediaScanRules.kt</c>，去掉了 MediaStore/SAF 专属部分）：
/// 艺术家名归一、时长/比特率换算、去重键、音频扩展名、「歌手 - 歌名」拆分、过期曲判定。
/// 放 Core 是为了让「哪个文件算失效」这种静默出错的规则能被单测钉住。
/// </summary>
public static class MediaScanRules
{
    public const string UnknownArtist = "未知艺术家";
    public const string UnknownAlbum = "未知专辑";

    /// <summary>音频扩展名白名单（与 Android 同一份 26 项；扫描器可另取窗口子集）。</summary>
    public static IReadOnlySet<string> AudioExtensions { get; } = new HashSet<string>(
        new[]
        {
            "mp3", "flac", "ogg", "oga", "opus", "m4a", "mp4", "aac", "wma",
            "wav", "aiff", "aifc", "ape", "wv", "tta", "mka", "dsf", "dff",
            "mid", "midi", "rmi", "spx", "amr", "3gp", "mkv", "webm",
        },
        StringComparer.OrdinalIgnoreCase);

    /// <summary>标签里的 ARTIST 可能是 null、空串或 <c>&lt;unknown&gt;</c>，统一显示「未知艺术家」。</summary>
    public static string NormalizeArtist(string? raw)
    {
        string trimmed = (raw ?? "").Trim();
        if (trimmed.Length == 0 || trimmed.Equals("<unknown>", StringComparison.OrdinalIgnoreCase))
            return UnknownArtist;
        return trimmed;
    }

    /// <summary>作用域存储下 DATA 列可能为空，因此统一以 content URI 入库（Android 专用，保留规则便于对拍）。</summary>
    public static string ContentUri(long mediaStoreId) => $"content://media/external/audio/media/{mediaStoreId}";

    /// <summary>Duration 契约是「秒」；MediaStore 给的是毫秒。</summary>
    public static int DurationSeconds(long durationMs)
        => (int)Math.Clamp(durationMs / 1000L, 0, int.MaxValue);

    /// <summary>去重键：FilePath 唯一（线上库就是 UQ(FilePath)）。</summary>
    public static string DedupKey(string filePath) => (filePath ?? "").Trim();

    /// <summary>文件名或路径是否音频（大小写不敏感，兼容正斜杠与反斜杠）。</summary>
    public static bool IsAudioFile(string? nameOrPath)
    {
        if (string.IsNullOrWhiteSpace(nameOrPath)) return false;
        string normalized = nameOrPath.Replace('\\', '/');
        int slash = normalized.LastIndexOf('/');
        string name = slash >= 0 ? normalized[(slash + 1)..] : normalized;
        int dot = name.LastIndexOf('.');
        if (dot <= 0 || dot == name.Length - 1) return false;
        return AudioExtensions.Contains(name[(dot + 1)..]);
    }

    /// <summary>
    /// 哪些已入库的歌算「文件没了」——Android 的全局保守版：
    /// <paramref name="scannedAny"/> 为 false 时<b>必须返回空</b>；否则「扫出 0 条」会把整库判成过期全删。
    /// </summary>
    public static IReadOnlyList<string> StalePaths(
        IEnumerable<string> existingPaths, IReadOnlySet<string> seenPaths, bool scannedAny)
    {
        if (!scannedAny) return Array.Empty<string>();
        return existingPaths.Where(path => !seenPaths.Contains(path)).ToList();
    }

    /// <summary>
    /// Windows 的多根目录版本：只有「本轮真的完整枚举过」的根目录下的缺失文件才算失效。
    /// 外接盘未插、网络盘离线、某个根目录中途抛权限异常时，该根下的记录必须保留——
    /// 这是 <see cref="StalePaths"/> 那份 Android 保守规则的桌面等价物（Android 只有一个扫描根）。
    /// </summary>
    public static IReadOnlyList<string> StalePathsUnderRoots(
        IEnumerable<string> existingPaths, IReadOnlySet<string> seenPaths, IReadOnlyList<string> scannedRoots)
    {
        if (scannedRoots.Count == 0) return Array.Empty<string>();
        var stale = new List<string>();
        foreach (string path in existingPaths)
        {
            if (seenPaths.Contains(path)) continue;
            if (IsUnderAnyRoot(path, scannedRoots)) stale.Add(path);
        }
        return stale;
    }

    public static bool IsUnderAnyRoot(string path, IReadOnlyList<string> roots)
    {
        string normalized = path.Replace('/', '\\');
        foreach (string root in roots)
        {
            string prefix = root.Replace('/', '\\');
            if (!prefix.EndsWith('\\')) prefix += "\\";
            if (normalized.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    /// <summary>文件名（去扩展名）→ 标题；无扩展名时原样返回。</summary>
    public static string TitleFromFileName(string? nameOrPath)
    {
        string normalized = (nameOrPath ?? "").Replace('\\', '/');
        int slash = normalized.LastIndexOf('/');
        string name = slash >= 0 ? normalized[(slash + 1)..] : normalized;
        int dot = name.LastIndexOf('.');
        return dot > 0 ? name[..dot] : name;
    }

    /// <summary>
    /// 「歌手 - 歌名」文件名拆分（只用于标签缺失时）：分隔符两侧都非空、左侧不超过 40 字才认，
    /// 避免把正常标题拆坏。
    /// </summary>
    public static (string Artist, string Title)? SplitArtistAndTitle(string? title)
    {
        string text = (title ?? "").Trim();
        if (text.Length == 0) return null;
        string[] separators = { " - ", " – ", " — ", "－", "—" };
        foreach (string separator in separators)
        {
            int index = text.IndexOf(separator, StringComparison.Ordinal);
            if (index <= 0) continue;
            string artist = text[..index].Trim();
            string name = text[(index + separator.Length)..].Trim();
            if (artist.Length == 0 || name.Length == 0) continue;
            if (artist.Length > 40) continue;
            return (artist, name);
        }
        return null;
    }

    /// <summary>MediaStore 给 bps，入库契约是 kbps。</summary>
    public static int BitrateKbps(long bps) => bps <= 0 ? 0 : (int)(bps / 1000);
}
