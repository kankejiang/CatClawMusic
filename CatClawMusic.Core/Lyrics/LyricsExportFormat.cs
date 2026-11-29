namespace CatClawMusic.Core.Lyrics;

/// <summary>
/// 写回标签时可选的目标歌词格式，逐项对齐 Android <c>lyrico/lyrics/LyricoLyricsFormat</c>。
/// <see cref="LyricsFormatCatalog.Key"/> 保持与 Android 一致的大写拼写，用于批量选项/设置的持久化兼容。
/// </summary>
public enum LyricsExportFormat
{
    /// <summary>每行一个方括号时间戳，翻译/罗马音各占一行（最通用）。</summary>
    Plain = 0,

    /// <summary>行时间戳 + 词用尖括号 <c>&lt;mm:ss.xx&gt;</c>。</summary>
    Enhanced = 1,

    /// <summary>每个词前都挂方括号（兼容性最差，多数播放器只认第一段）。</summary>
    Verbatim = 2,

    /// <summary>W3C TTML，适合苹果/AMLL 生态。</summary>
    Ttml = 3,
}

/// <summary>歌词格式的 key/label 映射与解析。</summary>
public static class LyricsFormatCatalog
{
    public static IReadOnlyList<LyricsExportFormat> All { get; } = new[]
    {
        LyricsExportFormat.Plain,
        LyricsExportFormat.Enhanced,
        LyricsExportFormat.Verbatim,
        LyricsExportFormat.Ttml,
    };

    /// <summary>持久化 key（与 Android 枚举名一致）。</summary>
    public static string Key(LyricsExportFormat format) => format switch
    {
        LyricsExportFormat.Plain => "PLAIN",
        LyricsExportFormat.Enhanced => "ENHANCED",
        LyricsExportFormat.Verbatim => "VERBATIM",
        LyricsExportFormat.Ttml => "TTML",
        _ => "PLAIN",
    };

    public static string Label(LyricsExportFormat format) => format switch
    {
        LyricsExportFormat.Plain => "普通 LRC",
        LyricsExportFormat.Enhanced => "增强 LRC",
        LyricsExportFormat.Verbatim => "逐词 LRC",
        LyricsExportFormat.Ttml => "TTML",
        _ => "普通 LRC",
    };

    /// <summary>大小写不敏感解析；未知值退回 <see cref="LyricsExportFormat.Plain"/>（与 Android 解码行为一致）。</summary>
    public static bool TryParse(string? key, out LyricsExportFormat format)
    {
        format = LyricsExportFormat.Plain;
        if (string.IsNullOrWhiteSpace(key)) return false;
        string trimmed = key.Trim();
        foreach (LyricsExportFormat candidate in All)
        {
            if (Key(candidate).Equals(trimmed, StringComparison.OrdinalIgnoreCase))
            {
                format = candidate;
                return true;
            }
        }
        return false;
    }

    public static LyricsExportFormat ParseOrDefault(string? key)
        => TryParse(key, out LyricsExportFormat format) ? format : LyricsExportFormat.Plain;
}
