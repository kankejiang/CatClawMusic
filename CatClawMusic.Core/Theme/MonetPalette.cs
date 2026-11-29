namespace CatClawMusic.Core.Theme;

public readonly record struct ThemeArgb(byte A, byte R, byte G, byte B)
{
    public uint Value => ((uint)A << 24) | ((uint)R << 16) | ((uint)G << 8) | B;
    public override string ToString() => $"#{A:X2}{R:X2}{G:X2}{B:X2}";
}

public sealed record ThemeStop(ThemeArgb Color, double Position);

public sealed record ThemeGlow(double X, double Y, double Radius, ThemeArgb Color);

public sealed record ThemePalette(
    ThemeArgb Primary,
    ThemeArgb PrimaryLight,
    ThemeArgb PrimaryDark,
    ThemeArgb Accent,
    ThemeArgb TextPrimary,
    ThemeArgb TextSecondary,
    IReadOnlyList<ThemeStop> BackgroundStops,
    IReadOnlyList<ThemeGlow> Glows);

/// <summary>
/// 莫奈取色配色数学，逐条对齐 Android `MonetPalette.kt`。
/// 只取壁纸/封面主色的 H，饱和度夹在 0.15–0.60、亮度用固定档位重铺。
/// </summary>
public static class MonetPalette
{
    public const double SatMin = 0.15;
    public const double SatMax = 0.60;

    private const double DarkL0 = 0.075;
    private const double DarkL1 = 0.105;
    private const double DarkL2 = 0.145;
    private const double LightL0 = 0.97;
    private const double LightL1 = 0.945;
    private const double LightL2 = 0.91;
    private const double DarkGlowL = 0.62;
    private const double LightGlowL = 0.70;

    public static readonly ThemeArgb PinkPrimary = Argb(0xFF, 0xF2, 0x7D, 0xA8);
    public static readonly ThemeArgb PinkLight = Argb(0xFF, 0xFF, 0xB3, 0xC8);
    public static readonly ThemeArgb PinkDark = Argb(0xFF, 0x9E, 0x46, 0x6E);
    public static readonly ThemeArgb AccentMint = Argb(0xFF, 0x7A, 0xE0, 0xC8);

    public static double RotateHue(double hueDeg, double deltaDeg = 60.0)
    {
        double shifted = (hueDeg + deltaDeg) % 360.0;
        return shifted < 0 ? shifted + 360 : shifted;
    }

    public static double ClampSaturation(double sat) => Math.Clamp(sat, SatMin, SatMax);

    public static ThemePalette DarkPalette(double primaryHue, double secondaryHue, double sat)
    {
        double s = ClampSaturation(sat);
        return new ThemePalette(
            PinkPrimary,
            PinkLight,
            PinkDark,
            AccentMint,
            Argb(0xFF, 0xFF, 0xFF, 0xFF),
            Argb(0xCC, 0xFF, 0xFF, 0xFF),
            new[]
            {
                new ThemeStop(HslArgb(primaryHue, s * 0.55, DarkL0), 0),
                new ThemeStop(HslArgb(primaryHue, s * 0.70, DarkL1), 0.55),
                new ThemeStop(HslArgb(secondaryHue, s * 0.80, DarkL2), 1),
            },
            new[]
            {
                new ThemeGlow(0.80, 0.18, 0.52, WithAlpha(0x2A, HslRgb(primaryHue, DarkGlowL, s))),
                new ThemeGlow(0.24, 0.86, 0.70, WithAlpha(0x14, HslRgb(secondaryHue, DarkGlowL, s))),
            });
    }

    public static ThemePalette LightPalette(double primaryHue, double secondaryHue, double sat)
    {
        double s = ClampSaturation(sat);
        return new ThemePalette(
            PinkPrimary,
            PinkLight,
            PinkDark,
            AccentMint,
            Argb(0xFF, 0x1A, 0x1D, 0x24),
            Argb(0x99, 0x00, 0x00, 0x00),
            new[]
            {
                new ThemeStop(HslArgb(primaryHue, s * 0.30, LightL0), 0),
                new ThemeStop(HslArgb(primaryHue, s * 0.40, LightL1), 0.55),
                new ThemeStop(HslArgb(secondaryHue, s * 0.50, LightL2), 1),
            },
            new[]
            {
                new ThemeGlow(0.80, 0.18, 0.52, Argb(0xF2, 0xFF, 0xFF, 0xFF)),
                new ThemeGlow(0.24, 0.86, 0.70, WithAlpha(0x38, HslRgb(secondaryHue, LightGlowL, s))),
            });
    }

    public static ThemeArgb HslArgb(double hueDeg, double sat, double light) =>
        WithAlpha(0xFF, HslRgb(hueDeg, light, sat));

    public static (byte R, byte G, byte B) HslRgb(double hueDeg, double light, double sat)
    {
        double h = ((hueDeg % 360.0) + 360.0) % 360.0;
        double s = Math.Clamp(sat, 0, 1);
        double l = Math.Clamp(light, 0, 1);
        double c = (1.0 - Math.Abs(2.0 * l - 1.0)) * s;
        double x = c * (1.0 - Math.Abs(((h / 60.0) % 2.0) - 1.0));
        double m = l - c / 2.0;
        (double r1, double g1, double b1) =
            h < 60 ? (c, x, 0.0) :
            h < 120 ? (x, c, 0.0) :
            h < 180 ? (0.0, c, x) :
            h < 240 ? (0.0, x, c) :
            h < 300 ? (x, 0.0, c) :
            (c, 0.0, x);
        return (
            (byte)Math.Clamp((int)Math.Round((r1 + m) * 255), 0, 255),
            (byte)Math.Clamp((int)Math.Round((g1 + m) * 255), 0, 255),
            (byte)Math.Clamp((int)Math.Round((b1 + m) * 255), 0, 255));
    }

    /// <summary>
    /// 从封面/壁纸像素中提取主色相。忽略低饱和与过暗/过亮像素；
    /// 36 个 10° 色相桶按饱和度加权，返回桶中心。没有可用像素时回退 330°（粉）。
    /// </summary>
    public static double DominantHue(ReadOnlySpan<uint> pixels)
    {
        Span<double> bins = stackalloc double[36];
        int usable = 0;
        foreach (uint argb in pixels)
        {
            if ((argb >> 24) == 0) continue;
            byte r = (byte)(argb >> 16);
            byte g = (byte)(argb >> 8);
            byte b = (byte)argb;
            double max = Math.Max(r, Math.Max(g, b)) / 255.0;
            double min = Math.Min(r, Math.Min(g, b)) / 255.0;
            double v = max;
            double sat = max <= 0 ? 0 : (max - min) / max;
            if (sat < 0.08 || v < 0.15 || v > 0.95) continue;
            double hue = Hue(r, g, b, max, min);
            int index = Math.Clamp((int)(hue / 10.0), 0, 35);
            bins[index] += sat * (1.0 - Math.Abs(v - 0.55));
            usable++;
        }
        if (usable == 0) return 330.0;
        int best = 0;
        for (int i = 1; i < bins.Length; i++)
            if (bins[i] > bins[best]) best = i;
        return best * 10.0 + 5.0;
    }

    private static double Hue(byte r, byte g, byte b, double max, double min)
    {
        double d = max - min;
        if (d < 1e-6) return 0;
        double rf = r / 255.0, gf = g / 255.0, bf = b / 255.0;
        double h = max == rf
            ? 60 * (((gf - bf) / d) + (gf < bf ? 6 : 0))
            : max == gf
                ? 60 * (((bf - rf) / d) + 2)
                : 60 * (((rf - gf) / d) + 4);
        return ((h % 360) + 360) % 360;
    }

    private static ThemeArgb WithAlpha(int alpha, (byte R, byte G, byte B) rgb) =>
        Argb((byte)alpha, rgb.R, rgb.G, rgb.B);

    private static ThemeArgb Argb(byte a, byte r, byte g, byte b) => new(a, r, g, b);
}
