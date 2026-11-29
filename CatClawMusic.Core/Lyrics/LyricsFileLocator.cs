namespace CatClawMusic.Core.Lyrics;

/// <summary>
/// 侧车歌词文件定位，对齐 Android <c>LyricsFileLocator.kt</c>：
/// 只查音频同目录，文本侧车优先于二进制侧车；模糊匹配只接受文本类且文件名以歌名开头。
/// </summary>
public static class LyricsFileLocator
{
    /// <summary>文本类侧车：顺序即优先级。</summary>
    public static readonly IReadOnlyList<string> TextExtensions = new[] { "lrc", "ttml", "xml" };

    /// <summary>二进制侧车（酷狗 / QQ）。</summary>
    public static readonly IReadOnlyList<string> BinaryExtensions = new[] { "krc", "qrc" };

    public static string? DirectoryOf(string audioPath)
    {
        if (string.IsNullOrWhiteSpace(audioPath) || audioPath.Contains("://", StringComparison.Ordinal)) return null;
        string normalized = audioPath.Replace('\\', '/');
        int cut = normalized.LastIndexOf('/');
        return cut <= 0 ? null : normalized[..cut];
    }

    public static string BaseName(string audioPath)
    {
        string normalized = audioPath.Replace('\\', '/');
        string name = normalized[(normalized.LastIndexOf('/') + 1)..];
        int dot = name.LastIndexOf('.');
        return dot > 0 ? name[..dot] : name;
    }

    /// <summary>精确同名侧车候选路径，按优先级排列。</summary>
    public static IReadOnlyList<string> Candidates(string audioPath)
    {
        string? directory = DirectoryOf(audioPath);
        if (directory is null) return Array.Empty<string>();
        string baseName = BaseName(audioPath);
        return TextExtensions.Concat(BinaryExtensions)
            .Select(ext => $"{directory}/{baseName}.{ext}")
            .ToList();
    }

    /// <summary>
    /// 模糊匹配：取第一个“文件名以歌名开头”的文件，优先级 .lrc &gt; .ttml &gt; .xml。
    /// 传入的是同一目录下的文件名列表，便于纯单测覆盖。
    /// </summary>
    public static string? FuzzyPick(IEnumerable<string> fileNames, string? songName)
    {
        if (string.IsNullOrWhiteSpace(songName)) return null;
        var files = fileNames.ToList();
        foreach (string extension in TextExtensions)
        {
            foreach (string name in files)
            {
                int dot = name.LastIndexOf('.');
                string stem = dot > 0 ? name[..dot] : name;
                string ext = dot >= 0 && dot + 1 < name.Length ? name[(dot + 1)..] : "";
                if (stem.StartsWith(songName, StringComparison.Ordinal) &&
                    ext.Equals(extension, StringComparison.OrdinalIgnoreCase))
                {
                    return name;
                }
            }
        }
        return null;
    }

    public static bool IsBinaryLyrics(string path)
    {
        string extension = Path.GetExtension(path).TrimStart('.');
        return BinaryExtensions.Any(ext => ext.Equals(extension, StringComparison.OrdinalIgnoreCase));
    }
}
