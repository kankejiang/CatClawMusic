namespace CatClawMusic.Core.Theme;

/// <summary>规整后的封面源（长边 ≤256，ARGB 不透明）。</summary>
public sealed class CoverSource
{
    public CoverSource(int[] pixels, int width, int height)
    {
        Pixels = pixels;
        Width = width;
        Height = height;
    }

    public int[] Pixels { get; }
    public int Width { get; }
    public int Height { get; }
    public bool IsEmpty => Pixels.Length == 0 || Width <= 0 || Height <= 0;
    public static readonly CoverSource Empty = new(Array.Empty<int>(), 0, 0);
}

public sealed record CoverFrame(int[] Pixels, int Width, int Height);

/// <summary>
/// 封面流背景帧渲染，逐行移植 Android `CoverFlowProcessor.kt`：
/// 过饱和 1.6× → 三份反向慢转平铺 → 两层洗色 → 两趟盒式模糊 → 中心裁剪。
/// 全部为 CPU 像素运算，UI 层把低分辨率帧放大铺满。
/// </summary>
public static class CoverFlowProcessor
{
    public const int SourceMaxDim = 256;
    public const float Saturation = 1.6f;
    private const float Overscan = 1.3f;
    private const float Pi = 3.14159265f;
    private const int Opaque = unchecked((int)0xFF000000);

    public static int[] MiddleColor(int accentArgb, bool isDark)
    {
        int r = (accentArgb >> 16) & 0xFF;
        int g = (accentArgb >> 8) & 0xFF;
        int b = accentArgb & 0xFF;
        if ((accentArgb & 0xFFFFFF) == 0) { r = 11; g = 13; b = 32; }
        return isDark
            ? new[] { (int)(r * 0.34f), (int)(g * 0.34f), (int)(b * 0.34f) }
            : new[]
            {
                (int)(r + (255 - r) * 0.20f),
                (int)(g + (255 - g) * 0.20f),
                (int)(b + (255 - b) * 0.20f),
            };
    }

    public static (int Width, int Height) SuggestBufferSize(int viewW, int viewH, int densityDpi)
    {
        float factor = densityDpi <= 0 ? 18f : densityDpi >= 420 ? 24f : 16f;
        return (Math.Max(1, (int)MathF.Round(viewW / factor)), Math.Max(1, (int)MathF.Round(viewH / factor)));
    }

    public static CoverSource ScaleSource(int[] src, int srcW, int srcH, int maxDim = SourceMaxDim)
    {
        if (src.Length == 0 || srcW <= 0 || srcH <= 0) return CoverSource.Empty;
        int longest = Math.Max(srcW, srcH);
        if (longest <= maxDim) return new CoverSource(src, srcW, srcH);
        float scale = maxDim / (float)longest;
        int tw = Math.Max(1, (int)MathF.Round(srcW * scale));
        int th = Math.Max(1, (int)MathF.Round(srcH * scale));
        var output = new int[tw * th];
        for (int y = 0; y < th; y++)
        {
            float sy = (y + 0.5f) * srcH / th - 0.5f;
            int sy0 = Math.Clamp((int)MathF.Floor(sy), 0, srcH - 1);
            int sy1 = Math.Min(sy0 + 1, srcH - 1);
            float fy = Clamp01(sy - sy0);
            for (int x = 0; x < tw; x++)
            {
                float sx = (x + 0.5f) * srcW / tw - 0.5f;
                int sx0 = Math.Clamp((int)MathF.Floor(sx), 0, srcW - 1);
                int sx1 = Math.Min(sx0 + 1, srcW - 1);
                float fx = Clamp01(sx - sx0);
                output[y * tw + x] = Blend(
                    Blerp(src[sy0 * srcW + sx0], src[sy0 * srcW + sx1], fx),
                    Blerp(src[sy1 * srcW + sx0], src[sy1 * srcW + sx1], fx),
                    fy);
            }
        }
        return new CoverSource(output, tw, th);
    }

    public static CoverFrame Render(
        CoverSource src,
        int outW,
        int outH,
        long timeMs,
        float blur,
        int accentArgb,
        bool isDark)
    {
        if (src.IsEmpty || outW <= 0 || outH <= 0) return new CoverFrame(Array.Empty<int>(), 0, 0);
        int[] sat = SaturateSource(src);
        int workW = Math.Max(1, (int)MathF.Round(outW * Overscan));
        int workH = Math.Max(1, (int)MathF.Round(outH * Overscan));
        var frame = new int[workW * workH];
        int[] middle = MiddleColor(accentArgb, isDark);
        int middleArgb = Opaque | (middle[0] << 16) | (middle[1] << 8) | middle[2];
        Array.Fill(frame, middleArgb);

        float diagonal = Math.Max(workW, workH) * Overscan;
        float coverScale = diagonal / Math.Max(src.Height, 1);
        float tx = -(diagonal - workW) / 2f;
        float ty = -(diagonal - workH) / 2f;
        float pivot = diagonal / 2f;
        float cx = workW / 2f;
        float cy = workH / 2f;
        float rot = (timeMs % 70_000L) / 70_000f * 360f;

        DrawLayer(frame, workW, workH, src, sat, coverScale, pivot, tx, ty, cx, cy,
            (timeMs % 120_000L) / 120_000f * -360f, 0, 0, null);
        DrawLayer(frame, workW, workH, src, sat, coverScale, pivot, tx, ty, cx, cy,
            (timeMs % 90_000L) / 90_000f * 360f, -0.95f, -0.7f, null);
        DrawLayer(frame, workW, workH, src, sat, coverScale, pivot, tx, ty, cx, cy,
            rot, -0.5f, 0.7f, rot);

        float[] primary = Wash(isDark, true, middle[0], middle[1], middle[2]);
        float[] secondary = Wash(isDark, false, middle[0], middle[1], middle[2]);
        for (int i = 0; i < frame.Length; i++)
        {
            frame[i] = BlendOver(frame[i], (int)primary[0], (int)primary[1], (int)primary[2], primary[3]);
            frame[i] = BlendOver(frame[i], (int)secondary[0], (int)secondary[1], (int)secondary[2], secondary[3]);
        }

        float clamped = Math.Clamp(blur, 30f, 100f);
        int radius = Math.Clamp((int)MathF.Round(((clamped - 30f) / 70f) * 17f + 8f), 8, 25);
        BoxBlur(frame, workW, workH, radius);

        int cropW = Math.Clamp((int)MathF.Round(workW / Overscan), 1, workW);
        int cropH = Math.Clamp((int)MathF.Round(workH / Overscan), 1, workH);
        int ox = Math.Max(0, (workW - cropW) / 2);
        int oy = Math.Max(0, (workH - cropH) / 2);
        var result = new int[cropW * cropH];
        for (int y = 0; y < cropH; y++)
            Array.Copy(frame, (oy + y) * workW + ox, result, y * cropW, cropW);
        return new CoverFrame(result, cropW, cropH);
    }

    private static int[] SaturateSource(CoverSource src)
    {
        var result = new int[src.Width * src.Height];
        for (int i = 0; i < result.Length; i++)
            result[i] = ApplySaturation(src.Pixels[i], Saturation);
        return result;
    }

    private static void DrawLayer(
        int[] frame,
        int workW,
        int workH,
        CoverSource src,
        int[] sat,
        float coverScale,
        float pivot,
        float tx,
        float ty,
        float cx,
        float cy,
        float rotation,
        float offsetX,
        float offsetY,
        float? extraRotation)
    {
        M2D f = new(coverScale, 0, 0, 0, coverScale, 0);
        f = Mul(Rot(rotation, pivot, pivot), f);
        f = Mul(new M2D(1, 0, tx, 0, 1, ty), f);
        if (offsetX != 0 || offsetY != 0)
            f = Mul(new M2D(1, 0, workW * offsetX, 0, 1, workH * offsetY), f);
        if (extraRotation is float extra) f = Mul(Rot(extra, cx, cy), f);

        double det = f.A * f.E - f.B * f.D;
        if (Math.Abs(det) < 1e-9) return;
        double sw = src.Width;
        double sh = src.Height;
        int stride = src.Width;
        for (int fy = 0; fy < workH; fy++)
        {
            int row = fy * workW;
            double dyf = fy - f.F;
            for (int fx = 0; fx < workW; fx++)
            {
                double dxc = fx - f.C;
                double sx = (f.E * dxc - f.B * dyf) / det;
                double sy = (-f.D * dxc + f.A * dyf) / det;
                if (sx < 0 || sy < 0 || sx >= sw || sy >= sh) continue;
                int sx0 = Math.Min((int)sx, stride - 1);
                int sy0 = Math.Min((int)sy, src.Height - 1);
                int sx1 = Math.Min(sx0 + 1, stride - 1);
                int sy1 = Math.Min(sy0 + 1, src.Height - 1);
                float fxw = (float)(sx - sx0);
                float fyw = (float)(sy - sy0);
                int c00 = sat[sy0 * stride + sx0];
                int c01 = sat[sy0 * stride + sx1];
                int c10 = sat[sy1 * stride + sx0];
                int c11 = sat[sy1 * stride + sx1];
                frame[row + fx] = Blend(Blerp(c00, c01, fxw), Blerp(c10, c11, fxw), fyw);
            }
        }
    }

    private readonly record struct M2D(double A, double B, double C, double D, double E, double F);

    private static M2D Mul(M2D a, M2D b) => new(
        a.A * b.A + a.B * b.D,
        a.A * b.B + a.B * b.E,
        a.A * b.C + a.B * b.F + a.C,
        a.D * b.A + a.E * b.D,
        a.D * b.B + a.E * b.E,
        a.D * b.C + a.E * b.F + a.F);

    private static M2D Rot(float deg, float px, float py)
    {
        float rad = deg * Pi / 180f;
        double cs = MathF.Cos(rad);
        double sn = MathF.Sin(rad);
        return new M2D(cs, -sn, px - px * cs + py * sn, sn, cs, py - py * cs - px * sn);
    }

    private static int Blend(int ca, int cb, float t) => Blerp(ca, cb, t);

    private static int Blerp(int ca, int cb, float t)
    {
        int ar = (ca >> 16) & 0xFF, ag = (ca >> 8) & 0xFF, ab = ca & 0xFF;
        int br = (cb >> 16) & 0xFF, bg = (cb >> 8) & 0xFF, bb = cb & 0xFF;
        return Opaque |
               (((int)(ar + (br - ar) * t)) << 16) |
               (((int)(ag + (bg - ag) * t)) << 8) |
               (int)(ab + (bb - ab) * t);
    }

    private static int BlendOver(int dst, int sr, int sg, int sb, float a)
    {
        float inv = 1f - a;
        int dr = (dst >> 16) & 0xFF, dg = (dst >> 8) & 0xFF, db = dst & 0xFF;
        return Opaque |
               ((int)(dr * inv + sr * a) << 16) |
               ((int)(dg * inv + sg * a) << 8) |
               (int)(db * inv + sb * a);
    }

    public static int ApplySaturation(int argb, float s)
    {
        int r = (argb >> 16) & 0xFF, g = (argb >> 8) & 0xFF, b = argb & 0xFF;
        (float h, float sat, float v) = RgbToHsv(r, g, b);
        (int rr, int gg, int bb) = HsvToRgb(h, Math.Min(sat * s, 1f), v);
        return Opaque | (rr << 16) | (gg << 8) | bb;
    }

    public static (float H, float S, float V) RgbToHsv(int r, int g, int b)
    {
        float rf = r / 255f, gf = g / 255f, bf = b / 255f;
        float mx = Math.Max(rf, Math.Max(gf, bf));
        float mn = Math.Min(rf, Math.Min(gf, bf));
        float d = mx - mn;
        float s = mx == 0 ? 0 : d / mx;
        if (d < 1e-6f) return (0, s, mx);
        float h = mx == rf
            ? 60f * ((gf - bf) / d + (gf < bf ? 6f : 0f))
            : mx == gf
                ? 60f * ((bf - rf) / d + 2f)
                : 60f * ((rf - gf) / d + 4f);
        return (h, s, mx);
    }

    public static (int R, int G, int B) HsvToRgb(float h, float s, float v)
    {
        if (s <= 0)
        {
            int gray = (int)MathF.Round(v * 255f);
            return (gray, gray, gray);
        }
        float hh = ((h % 360f) + 360f) % 360f;
        float hi = MathF.Floor(hh / 60f);
        float fr = hh / 60f - hi;
        float p = v * (1 - s);
        float q = v * (1 - s * fr);
        float t = v * (1 - s * (1 - fr));
        (float rr, float gg, float bb) = ((int)hi) switch
        {
            0 => (v, t, p),
            1 => (q, v, p),
            2 => (p, v, t),
            3 => (p, q, v),
            4 => (t, p, v),
            _ => (v, p, q),
        };
        return (
            (int)MathF.Round(rr * 255f),
            (int)MathF.Round(gg * 255f),
            (int)MathF.Round(bb * 255f));
    }

    private static float[] Wash(bool isDark, bool primary, int mr, int mg, int mb)
    {
        if (isDark)
        {
            return primary
                ? new[] { mr * 0.72f, mg * 0.72f, mb * 0.72f, 0.34f }
                : new float[] { 0, 0, 0, 0.18f };
        }
        return primary
            ? new[]
            {
                mr * 0.78f + 255 * 0.22f,
                mg * 0.78f + 255 * 0.22f,
                mb * 0.78f + 255 * 0.22f,
                0.26f,
            }
            : new float[] { 255, 255, 255, 0.14f };
    }

    public static void BoxBlur(int[] argb, int width, int height, int radius)
    {
        if (width <= 1 || height <= 1 || argb.Length < width * height) return;
        var temp = new int[argb.Length];
        int rr = Math.Clamp(radius, 1, 25);
        int window = rr * 2 + 1;

        for (int y = 0; y < height; y++)
        {
            int row = y * width;
            long a = 0, red = 0, grn = 0, blu = 0;
            for (int k = -rr; k <= rr; k++)
            {
                int p = argb[row + Math.Clamp(k, 0, width - 1)];
                a += (p >> 24) & 0xFF; red += (p >> 16) & 0xFF; grn += (p >> 8) & 0xFF; blu += p & 0xFF;
            }
            for (int x = 0; x < width; x++)
            {
                temp[row + x] = Pack(a / window, red / window, grn / window, blu / window);
                int xo = Math.Clamp(x - rr, 0, width - 1);
                int xi = Math.Clamp(x + rr + 1, 0, width - 1);
                int pOut = argb[row + xo], pIn = argb[row + xi];
                a += ((pIn >> 24) & 0xFF) - ((pOut >> 24) & 0xFF);
                red += ((pIn >> 16) & 0xFF) - ((pOut >> 16) & 0xFF);
                grn += ((pIn >> 8) & 0xFF) - ((pOut >> 8) & 0xFF);
                blu += (pIn & 0xFF) - (pOut & 0xFF);
            }
        }

        for (int x = 0; x < width; x++)
        {
            long a = 0, red = 0, grn = 0, blu = 0;
            for (int k = -rr; k <= rr; k++)
            {
                int p = temp[Math.Clamp(k, 0, height - 1) * width + x];
                a += (p >> 24) & 0xFF; red += (p >> 16) & 0xFF; grn += (p >> 8) & 0xFF; blu += p & 0xFF;
            }
            for (int y = 0; y < height; y++)
            {
                argb[y * width + x] = Pack(a / window, red / window, grn / window, blu / window);
                int yo = Math.Clamp(y - rr, 0, height - 1);
                int yi = Math.Clamp(y + rr + 1, 0, height - 1);
                int pOut = temp[yo * width + x], pIn = temp[yi * width + x];
                a += ((pIn >> 24) & 0xFF) - ((pOut >> 24) & 0xFF);
                red += ((pIn >> 16) & 0xFF) - ((pOut >> 16) & 0xFF);
                grn += ((pIn >> 8) & 0xFF) - ((pOut >> 8) & 0xFF);
                blu += (pIn & 0xFF) - (pOut & 0xFF);
            }
        }
    }

    private static int Pack(long a, long r, long g, long b) =>
        (int)((a & 0xFF) << 24 | (r & 0xFF) << 16 | (g & 0xFF) << 8 | (b & 0xFF));

    private static float Clamp01(float v) => v < 0 ? 0 : v > 1 ? 1 : v;
}
