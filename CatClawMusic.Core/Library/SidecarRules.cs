namespace CatClawMusic.Core.Library;

/// <summary>
/// 远程曲库的**侧车配对**规则（歌词 / 封面），逐条对齐 Android <c>core/library/SidecarRules.kt</c>。
///
/// 注意这里刻意只收 Android **远程**那套窄扩展名（歌词只认 <c>.lrc</c>/<c>.ttml</c>）：
/// 本地播放时现找侧车走 <see cref="LyricsFileLocator"/> 的宽集合（含 .xml/.krc/.qrc，因为有对应解析器），
/// 两条路混成一份就会出现「同一首歌本地有词、WebDAV 没词」。Android 文件头注释专门警告过这点。
///
/// Windows 现状（只报告、不改）：<c>Core/Remote/RemoteSourceRules.cs</c> 已有一份同类规则，
/// 但歌词集合是宽集合（<c>.lrc/.ttml/.xml/.krc/.qrc</c>）、<c>SidecarKey</c> 收整条路径、
/// <c>ExtensionOf</c> 带点。两者差异与收敛建议见任务报告，本文件不引用也不修改 Data。
/// </summary>
public static class SidecarRules
{
    /// <summary>远程入库时视为歌词的扩展名（对齐 C# <c>ext is ".LRC" or ".TTML"</c>，故意不扩）。</summary>
    public static IReadOnlySet<string> LyricsExtensions { get; } = new HashSet<string>(
        new[] { "lrc", "ttml" },
        StringComparer.OrdinalIgnoreCase);

    /// <summary>目录内可当封面用的图片扩展名。</summary>
    public static IReadOnlySet<string> ImageExtensions { get; } = new HashSet<string>(
        new[] { "jpg", "jpeg", "png", "webp", "bmp" },
        StringComparer.OrdinalIgnoreCase);

    public static bool IsLyricsSidecar(string? nameOrPath) =>
        LyricsExtensions.Contains(ExtensionOf(nameOrPath));

    public static bool IsImageSidecar(string? nameOrPath) =>
        ImageExtensions.Contains(ExtensionOf(nameOrPath));

    /// <summary>
    /// 扩展名（小写、**不带点**）；无扩展名/以点结尾/空返回空串。
    /// 会去掉 URL 的 query/fragment 再看最后一段（Windows 加固；Android 只处理文件名）。
    /// </summary>
    public static string ExtensionOf(string? nameOrPath)
    {
        if (string.IsNullOrWhiteSpace(nameOrPath)) return "";

        string name = LastSegment(nameOrPath);
        int dot = name.LastIndexOf('.');
        if (dot < 0 || dot == name.Length - 1) return "";
        return name[(dot + 1)..].ToLowerInvariant();
    }

    /// <summary>
    /// 配对键：<c>父目录/去掉扩展名的文件名</c>。
    ///
    /// 必须带父目录：<c>song.lrc</c> 这种名字在整棵远程树里到处都是（一张专辑一个），
    /// 只用文件名做键会让 A 专辑的歌配上 B 专辑的歌词。
    /// 父目录为空时只用文件名（Windows 便利化；Android 会拼出前导 <c>/</c>）。
    /// </summary>
    public static string SidecarKey(string? parentDir, string? fileName)
    {
        string title = MediaScanRules.TitleFromFileName(fileName);
        if (title.Length == 0) return "";

        string directory = NormalizeDirectory(parentDir);
        if (directory.Length == 0) return title;
        if (directory == "/") return "/" + title; // 根目录：不要拼出 "//"
        return directory + "/" + title;
    }

    /// <summary>整条路径版本的配对键（等价于 <c>SidecarKey(父目录, 文件名)</c>，供 Data 收敛时直接替换）。</summary>
    public static string SidecarKey(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";

        string normalized = path.Replace('\\', '/');
        int query = normalized.IndexOfAny(new[] { '?', '#' });
        if (query >= 0) normalized = normalized[..query];
        normalized = normalized.TrimEnd('/');

        int slash = normalized.LastIndexOf('/');
        string fileName = slash >= 0 ? normalized[(slash + 1)..] : normalized;
        string parentDir = slash > 0 ? normalized[..slash] : slash == 0 ? "/" : "";
        return SidecarKey(parentDir, fileName);
    }

    /// <summary>文件名（最后一段，去 query/fragment）。</summary>
    public static string LastSegment(string? nameOrPath)
    {
        if (string.IsNullOrWhiteSpace(nameOrPath)) return "";

        string normalized = nameOrPath.Replace('\\', '/');
        int query = normalized.IndexOfAny(new[] { '?', '#' });
        if (query >= 0) normalized = normalized[..query];
        normalized = normalized.TrimEnd('/');

        int slash = normalized.LastIndexOf('/');
        return slash >= 0 ? normalized[(slash + 1)..] : normalized;
    }

    private static string NormalizeDirectory(string? parentDir)
    {
        if (string.IsNullOrWhiteSpace(parentDir)) return "";

        string normalized = parentDir.Replace('\\', '/').TrimEnd('/');
        // "/" 去掉尾斜杠会变空串，但根目录仍要保留前导斜杠（与 Android 拼接结果一致）
        return normalized.Length == 0 ? "/" : normalized;
    }
}
