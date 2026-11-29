namespace CatClawMusic.Core.Models;

/// <summary>
/// 歌曲详情格式化规则；0 / 空值一律输出空串，避免把“缺数据”显示成 0。
/// 与 Android `SongDetailFormat.kt` 对齐。
/// </summary>
public static class SongDetailFormat
{
    public static string Duration(int seconds)
    {
        if (seconds <= 0) return "";
        int h = seconds / 3600;
        int m = (seconds % 3600) / 60;
        int s = seconds % 60;
        return h > 0 ? $"{h}:{m:00}:{s:00}" : $"{m}:{s:00}";
    }

    public static string Bytes(long value)
    {
        if (value <= 0) return "";
        string[] units = { "B", "KB", "MB", "GB" };
        double v = value;
        int i = 0;
        while (v >= 1024.0 && i < units.Length - 1)
        {
            v /= 1024.0;
            i++;
        }
        return i == 0 ? $"{value} B" : $"{v:0.0} {units[i]}";
    }

    public static string Bitrate(int kbps) => kbps > 0 ? $"{kbps} kbps" : "";

    public static string FileFormat(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        string name = path.Split('?')[0].Split('/', '\\').LastOrDefault() ?? "";
        int dot = name.LastIndexOf('.');
        if (dot < 0 || dot == name.Length - 1) return "";
        string ext = name[(dot + 1)..];
        if (ext.Length > 5 || !ext.All(char.IsLetterOrDigit)) return "";
        return ext.ToUpperInvariant();
    }

    public static string Track(int number) => number > 0 ? number.ToString() : "";

    public static string Year(int value) => value > 0 ? value.ToString() : "";

    public static string Date(long seconds, TimeZoneInfo? zone = null)
    {
        if (seconds <= 0) return "";
        zone ??= TimeZoneInfo.Local;
        DateTimeOffset instant = seconds > 100_000_000_000L
            ? DateTimeOffset.FromUnixTimeMilliseconds(seconds)
            : DateTimeOffset.FromUnixTimeSeconds(seconds);
        return TimeZoneInfo.ConvertTime(instant, zone).ToString("yyyy-MM-dd");
    }

    public static string LyricsSource(string? lyricsPath, bool hasEmbedded = false) =>
        !string.IsNullOrWhiteSpace(lyricsPath) ? "file" : hasEmbedded ? "embedded" : "";
}
