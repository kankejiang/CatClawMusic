namespace CatClawMusic.Core.Theme;

/// <summary>Halcyon 流光喷发预设；点/颜色阶段与 Android `FrostedFlowPreset` 完全一致。</summary>
public sealed class FrostedFlowPreset
{
    public FrostedFlowPreset(
        float[] points,
        float[][] colorStages,
        float colorInterpPeriod,
        float lightOffset,
        float saturateOffset,
        float pointOffset)
    {
        Points = points;
        ColorStages = colorStages;
        ColorInterpPeriod = colorInterpPeriod;
        LightOffset = lightOffset;
        SaturateOffset = saturateOffset;
        PointOffset = pointOffset;
    }

    public float[] Points { get; }
    public float[][] ColorStages { get; }
    public float ColorInterpPeriod { get; }
    public float LightOffset { get; }
    public float SaturateOffset { get; }
    public float PointOffset { get; }

    public static readonly FrostedFlowPreset Light = new(
        new[]
        {
            0.8f, 0.2f, 1f,
            0.8f, 0.9f, 1f,
            0.2f, 0.9f, 1f,
            0.2f, 0.2f, 1f,
        },
        new[]
        {
            new[] { 1f, 0.9f, 0.94f, 1f, 1f, 0.84f, 0.89f, 1f, 0.97f, 0.73f, 0.82f, 1f, 0.64f, 0.65f, 0.98f, 1f },
            new[] { 0.58f, 0.74f, 1f, 1f, 1f, 0.9f, 0.93f, 1f, 0.74f, 0.76f, 1f, 1f, 0.97f, 0.77f, 0.84f, 1f },
            new[] { 0.58f, 0.74f, 1f, 1f, 1f, 0.9f, 0.93f, 1f, 0.74f, 0.76f, 1f, 1f, 0.97f, 0.77f, 0.84f, 1f },
            new[] { 0.98f, 0.86f, 0.9f, 1f, 0.6f, 0.73f, 0.98f, 1f, 0.92f, 0.93f, 1f, 1f, 0.56f, 0.69f, 1f, 1f },
        },
        5f,
        0.1f,
        0.2f,
        0.2f);

    public static readonly FrostedFlowPreset Dark = new(
        new[]
        {
            0.8f, 0.2f, 1f,
            0.8f, 0.9f, 1f,
            0.2f, 0.9f, 1f,
            0.2f, 0.2f, 1f,
        },
        new[]
        {
            new[] { 0.2f, 0.06f, 0.88f, 0.4f, 0.3f, 0.14f, 0.55f, 0.5f, 0f, 0.64f, 0.96f, 0.5f, 0.11f, 0.16f, 0.83f, 0.4f },
            new[] { 0.07f, 0.15f, 0.79f, 0.5f, 0.62f, 0.21f, 0.67f, 0.5f, 0.06f, 0.25f, 0.84f, 0.5f, 0f, 0.2f, 0.78f, 0.5f },
            new[] { 0.07f, 0.15f, 0.79f, 0.5f, 0.62f, 0.21f, 0.67f, 0.5f, 0.06f, 0.25f, 0.84f, 0.5f, 0f, 0.2f, 0.78f, 0.5f },
            new[] { 0.58f, 0.3f, 0.74f, 0.4f, 0.27f, 0.18f, 0.6f, 0.5f, 0.66f, 0.26f, 0.62f, 0.5f, 0.12f, 0.16f, 0.7f, 0.6f },
        },
        8f,
        0f,
        0.17f,
        0.4f);

    public static FrostedFlowPreset Choose(bool isDark) => isDark ? Dark : Light;
}

/// <summary>
/// 流光喷发背景的共享算法内核；逐行移植 Android `FrostedFlowProcessor`。
/// 输出 ARGB（非预乘），UI 层只需把低分辨率像素缓冲放大铺满。
/// </summary>
public static class FrostedFlowProcessor
{
    public const float TranslateY = 0f;
    public const float AlphaMulti = 1f;
    public const float NoiseScale = 1.5f;
    public const float PointRadiusMulti = 1f;
    public const float GrainAmplitude = 1f;
    public const int BaseArgb = unchecked((int)0xFF0C0E1E);

    public static float[] InterpolateColors(FrostedFlowPreset preset, float stage, float[]? output = null)
    {
        output ??= new float[16];
        int s = ((int)stage % 4 + 4) % 4;
        float frac = stage - MathF.Floor(stage);
        int startIdx = ColorStageIndex(s);
        int endIdx = ColorStageIndex(s + 1);
        float[] start = preset.ColorStages[startIdx];
        float[] end = preset.ColorStages[endIdx];
        for (int i = 0; i < 16; i++)
            output[i] = start[i] + (end[i] - start[i]) * frac;
        return output;
    }

    private static int ColorStageIndex(int i) => ((i % 4 + 4) % 4) switch
    {
        0 => 1,
        1 => 0,
        2 => 1,
        _ => 2,
    };

    public static (int Width, int Height) SuggestBufferSize(int viewW, int viewH, int densityDpi)
    {
        float factor = densityDpi <= 0 ? 18f : densityDpi >= 420 ? 24f : 16f;
        return (Math.Max(1, (int)MathF.Round(viewW / factor)), Math.Max(1, (int)MathF.Round(viewH / factor)));
    }

    public static void Render(
        int[] argb,
        int w,
        int h,
        FrostedFlowPreset preset,
        float[] colors,
        float animTime,
        float boundX,
        float boundY,
        float boundW,
        float boundH,
        int baseArgb = BaseArgb)
    {
        if (argb.Length < w * h || w <= 0 || h <= 0) return;
        float invW = 1f / w;
        float invH = 1f / h;
        float[] points = preset.Points;
        var px4 = new float[4];
        var py4 = new float[4];
        var pr4 = new float[4];
        for (int i = 0; i < 4; i++)
        {
            float ox = points[i * 3];
            float oy = points[i * 3 + 1];
            px4[i] = ox + MathF.Sin(animTime + oy) * preset.PointOffset;
            py4[i] = oy + MathF.Cos(animTime + ox) * preset.PointOffset;
            pr4[i] = points[i * 3 + 2] * PointRadiusMulti;
        }

        float nShift = -animTime;
        for (int y = 0; y < h; y++)
        {
            float vuvY = 1f - y * invH;
            int rowBase = y * w;
            for (int x = 0; x < w; x++)
            {
                float vuvX = x * invW;
                float uvx = (vuvX - boundX) / boundW;
                float uvy = (vuvY - TranslateY - boundY) / boundH;
                if (uvx < 0 || uvx > 1 || uvy < 0 || uvy > 1)
                {
                    argb[rowBase + x] = baseArgb;
                    continue;
                }

                float noiseValue = Perlin(vuvX * NoiseScale + nShift, vuvY * NoiseScale + nShift);
                float oppositeNoise = SmoothStep(0f, 1f, noiseValue);
                float colR = 0, colG = 0, colB = 0, colA = 0;
                for (int i = 0; i < 4; i++)
                {
                    int ci = i * 4;
                    float pA = colors[ci + 3];
                    float r = colors[ci] * pA;
                    float g = colors[ci + 1] * pA;
                    float b = colors[ci + 2] * pA;
                    float ddx = uvx - px4[i];
                    float ddy = uvy - py4[i];
                    float d = MathF.Sqrt(ddx * ddx + ddy * ddy);
                    float pct = SmoothStep(pr4[i], 0f, d);
                    colR += (r - colR) * pct;
                    colG += (g - colG) * pct;
                    colB += (b - colB) * pct;
                    colA += (pA - colA) * pct;
                }

                if (colA > 1e-4f)
                {
                    float invA = 1f / colA;
                    colR *= invA;
                    colG *= invA;
                    colB *= invA;
                    float lum = colR * 0.299f + colG * 0.587f + colB * 0.114f;
                    float desat = oppositeNoise * preset.SaturateOffset;
                    float k = 1f - desat;
                    colR = lum + (colR - lum) * k;
                    colG = lum + (colG - lum) * k;
                    colB = lum + (colB - lum) * k;
                    float light = oppositeNoise * preset.LightOffset;
                    colR += light;
                    colG += light;
                    colB += light;
                    colA = Math.Clamp(colA, 0, 1) * AlphaMulti;
                    float grain = Hash(vuvX * 1e5f, vuvY * 1e5f) * GrainAmplitude / 255f - 0.5f / 255f;
                    colR += grain;
                    colG += grain;
                    colB += grain;
                    argb[rowBase + x] = Pack(
                        ClampByte(colR * colA),
                        ClampByte(colG * colA),
                        ClampByte(colB * colA),
                        ClampByte(colA));
                }
                else
                {
                    argb[rowBase + x] = baseArgb;
                }
            }
        }
    }

    public static int Pack(int r, int g, int b, int a) =>
        (a << 24) | (r << 16) | (g << 8) | b;

    private static int ClampByte(float v) => v <= 0 ? 0 : v >= 1 ? 255 : (int)(v * 255);

    private static float SmoothStep(float e0, float e1, float x)
    {
        float t = (x - e0) / (e1 - e0);
        t = t < 0 ? 0 : t > 1 ? 1 : t;
        return t * t * (3f - 2f * t);
    }

    private static float Hash(float x, float y)
    {
        float hx = Frac(x * 0.1031f);
        float hy = Frac(y * 0.1031f);
        float p = Frac(hx * hy + 0.1031f);
        float a = hx + hy + p;
        float c = (hx * a + hy * a) * 7.17f;
        return Frac(c + a);
    }

    private static float Perlin(float x, float y)
    {
        int ix = (int)MathF.Floor(x);
        int iy = (int)MathF.Floor(y);
        float fx = x - ix;
        float fy = y - iy;
        float a = Hash(ix, iy);
        float b = Hash(ix + 1, iy);
        float c = Hash(ix, iy + 1);
        float d = Hash(ix + 1, iy + 1);
        float u = fx * fx * (3f - 2f * fx);
        float v = fy * fy * (3f - 2f * fy);
        float bottom = a + (b - a) * u;
        float top = c + (d - c) * u;
        return bottom + (top - bottom) * v;
    }

    private static float Frac(float v) => v - MathF.Floor(v);
}

/// <summary>流光动画计时器：时间减速 0.45，颜色阶段带一阶滞后。</summary>
public sealed class FrostedFlowAnimator
{
    public const float TimeScale = 0.45f;
    private readonly float _period;
    private readonly float _lag;

    public FrostedFlowAnimator(float colorInterpPeriod, float lag = 3f)
    {
        _period = colorInterpPeriod > 0 ? colorInterpPeriod : 5f;
        _lag = lag;
        AnimTime = 0;
        ColorStage = 0;
    }

    public float AnimTime { get; private set; }
    public float ColorStage { get; private set; }

    public void Advance(float dt, bool playing)
    {
        if (dt <= 0) return;
        if (playing) AnimTime += dt * TimeScale;
        float target = AnimTime / _period + 1f;
        float coeff = 1f - MathF.Exp(-_lag * dt);
        ColorStage += (target - ColorStage) * coeff;
    }

    public void Reset()
    {
        AnimTime = 0;
        ColorStage = 0;
    }
}
