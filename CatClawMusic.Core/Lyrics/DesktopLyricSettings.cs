using System.Globalization;

namespace CatClawMusic.Core.Lyrics;

/// <summary>桌面歌词的行数模式。Android 悬浮窗只有单行（忽略 nextText），Windows 支持单/双行。</summary>
public enum DesktopLyricLineMode
{
    /// <summary>只显示当前行。</summary>
    SingleLine = 0,

    /// <summary>当前行 + 下一行（默认，与 MAUI 桌面歌词一致）。</summary>
    DoubleLine = 1,
}

/// <summary>
/// Android SharedPreferences（<c>desktop_lyric</c>）里的键名，逐条对齐
/// <c>DesktopLyricSettings.kt</c>。Windows 侧持久化由 Data/AppSettings 决定，
/// 这里只提供语义一致的常量，避免两端各写一套字面量。
/// </summary>
public static class DesktopLyricPrefsKeys
{
    public const string PrefsName = "desktop_lyric";

    public const string FontSizeSp = "font_size_sp";
    public const string TextColor = "text_color";
    public const string HighlightColor = "highlight_color";
    public const string BackgroundOpacity = "bg_opacity";
    public const string PosYRatio = "pos_y_ratio";
    public const string Locked = "locked";
    public const string Enabled = "enabled";

    /// <summary>Windows 独有（Android 悬浮窗不落这个键）。</summary>
    public const string LineMode = "line_mode";

    /// <summary>Windows 独有：是否置顶。</summary>
    public const string Topmost = "topmost";
}

/// <summary>
/// 桌面歌词设置（纯数据 + 默认值/钳位）。默认值与取值范围逐条对齐 Android
/// <c>DesktopLyricSettings.kt</c> / MAUI <c>LyricsSettingsService</c>：
/// 字号 20（14..32）、正文 <c>#B3FFFFFF</c>、高亮 <c>#FFFFE082</c>、背景不透明度 0.3（0..1）、
/// 纵向位置比例 0.75（0.1..0.95，自屏幕顶部起算）。
///
/// 读取旧值时**必须**过一遍 <see cref="Normalize"/>：越界值就地拉回范围（Android 的「读取时钳位
/// 并写回」自愈逻辑，真机上曾因 <c>pos_y_ratio=0.0</c> 导致悬浮窗永远贴顶）。
/// </summary>
public sealed record DesktopLyricSettings
{
    public const double DefaultFontSize = 20;
    public const double MinFontSize = 14;
    public const double MaxFontSize = 32;

    public const string DefaultTextColor = "#B3FFFFFF";
    public const string DefaultHighlightColor = "#FFFFE082";

    public const double DefaultBackgroundOpacity = 0.3;
    public const double MinBackgroundOpacity = 0;
    public const double MaxBackgroundOpacity = 1;

    /// <summary>自屏幕顶部起算的高度比例（存比例不存像素，换屏幕/转屏后位置仍一致）。</summary>
    public const double DefaultPosYRatio = 0.75;
    public const double MinPosYRatio = 0.1;
    public const double MaxPosYRatio = 0.95;

    /// <summary>设置页给的两排色板（正文/高亮共用）。与 Android <c>COLOR_SWATCHES</c> 相同。</summary>
    public static IReadOnlyList<string> ColorSwatches { get; } = Array.AsReadOnly(new[]
    {
        "#FFFFFFFF", "#FFFFE082", "#FFFF7043", "#FFEC407A",
        "#FFEF5350", "#FF26C6DA", "#FFFFCA28",
    });

    public double FontSize { get; init; } = DefaultFontSize;

    /// <summary><c>#AARRGGBB</c> 或 <c>#RRGGBB</c>（后者自动补不透明）。</summary>
    public string TextColor { get; init; } = DefaultTextColor;

    public string HighlightColor { get; init; } = DefaultHighlightColor;

    public double BackgroundOpacity { get; init; } = DefaultBackgroundOpacity;

    /// <summary>窗口顶部相对屏幕高度的比例。</summary>
    public double PosYRatio { get; init; } = DefaultPosYRatio;

    /// <summary>锁定后窗口不吃鼠标，点击穿透到桌面。</summary>
    public bool Locked { get; init; }

    /// <summary>用户是否开启桌面歌词（与窗口实际是否在场区分开）。</summary>
    public bool Enabled { get; init; }

    public DesktopLyricLineMode LineMode { get; init; } = DesktopLyricLineMode.DoubleLine;

    public bool Topmost { get; init; } = true;

    /// <summary>是否显示下一行（双行模式）。</summary>
    public bool ShowNextLine => LineMode == DesktopLyricLineMode.DoubleLine;

    /// <summary>
    /// 钳位 + 颜色回退后的新设置（不改入参）。非法颜色/0 颜色回落到默认色，
    /// NaN 回落默认值，越界值拉回范围，未知枚举值回落双行。
    /// </summary>
    public DesktopLyricSettings Normalize() => this with
    {
        FontSize = ClampFontSize(FontSize),
        TextColor = NormalizeColor(TextColor, DefaultTextColor),
        HighlightColor = NormalizeColor(HighlightColor, DefaultHighlightColor),
        BackgroundOpacity = ClampBackgroundOpacity(BackgroundOpacity),
        PosYRatio = ClampPosYRatio(PosYRatio),
        LineMode = Enum.IsDefined(LineMode) ? LineMode : DesktopLyricLineMode.DoubleLine,
    };

    public static double ClampFontSize(double value) =>
        double.IsNaN(value) ? DefaultFontSize : Math.Clamp(value, MinFontSize, MaxFontSize);

    public static double ClampBackgroundOpacity(double value) =>
        double.IsNaN(value) ? DefaultBackgroundOpacity : Math.Clamp(value, MinBackgroundOpacity, MaxBackgroundOpacity);

    public static double ClampPosYRatio(double value) =>
        double.IsNaN(value) ? DefaultPosYRatio : Math.Clamp(value, MinPosYRatio, MaxPosYRatio);

    /// <summary>
    /// 颜色规整为 <c>#AARRGGBB</c>（大写）。解析失败、<c>#00000000</c>（0）或空值都回落到
    /// <paramref name="fallback"/>（回退值本身非法则用 <see cref="DefaultTextColor"/>）。
    /// </summary>
    public static string NormalizeColor(string? value, string fallback = DefaultTextColor)
    {
        if (TryParseColor(value, out uint argb) && argb != 0) return FormatColor(argb);

        string fallbackColor = TryParseColor(fallback, out uint fallbackArgb) && fallbackArgb != 0
            ? FormatColor(fallbackArgb)
            : DefaultTextColor;
        return fallbackColor;
    }

    /// <summary>
    /// 解析颜色：接受 <c>#AARRGGBB</c>、<c>#RRGGBB</c>、<c>0xAARRGGBB</c>、<c>0xRRGGBB</c>
    /// （大小写不敏感，长度 6 时自动补 <c>FF</c>）。不认的格式返回 false。
    /// </summary>
    public static bool TryParseColor(string? text, out uint argb)
    {
        argb = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;

        string value = text.Trim();
        if (value.StartsWith('#')) value = value[1..];
        else if (value.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) value = value[2..];

        if (value.Length == 6)
        {
            if (!uint.TryParse(value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint rgb))
            {
                return false;
            }
            argb = 0xFF000000 | rgb;
            return true;
        }

        if (value.Length == 8)
        {
            return uint.TryParse(value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out argb);
        }
        return false;
    }

    public static string FormatColor(uint argb) => "#" + argb.ToString("X8", CultureInfo.InvariantCulture);
}
