using System.Diagnostics;
using System.Numerics;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Brushes;
using Microsoft.Graphics.Canvas.Effects;
using Windows.Foundation;
using Windows.UI;
using Color = Windows.UI.Color;

namespace CatClawMusic.WinUI.Effects;

/// <summary>
/// 「背景流光层 + 玻璃采样层」的共享状态。对应 Android 端 backdrop 的「录层 → 采样」模式：
/// 背景画进一张 RenderTarget，玻璃层用 HLSL 采样同一张纹理。全部是 Win2D 公开 API。
/// </summary>
public sealed class LiquidGlassScene : IDisposable
{
    private CanvasRenderTarget? _backdrop;
    private PixelShaderEffect? _glass;
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    public CanvasRenderTarget? Backdrop => _backdrop;
    public PixelShaderEffect? GlassEffect => _glass;

    public void Dispose()
    {
        _glass?.Dispose();
        _backdrop?.Dispose();
        _glass = null;
        _backdrop = null;
    }

    /// <summary>
    /// 按内容区的 DIP 尺寸与 DPI 重建背景纹理，像素尺寸由 Win2D 按 DPI 换算。
    /// <paramref name="device"/> 必须是绘制这张纹理的 Win2D 控件所用的设备——
    /// 否则 D2D 会在 EndDraw 时报 D2DERR_WRONG_FACTORY（0x88990012），而且是在事件处理器返回之后才报。
    /// </summary>
    public void EnsureBackdrop(ICanvasResourceCreator device, float widthDip, float heightDip, float dpi)
    {
        if (_backdrop is { } rt
            && Math.Abs(rt.Size.Width - widthDip) < 0.5f
            && Math.Abs(rt.Size.Height - heightDip) < 0.5f
            && Math.Abs(rt.Dpi - dpi) < 0.5f)
        {
            return;
        }

        _backdrop?.Dispose();
        _backdrop = null;
        if (widthDip <= 0 || heightDip <= 0) return;

        _backdrop = new CanvasRenderTarget(device, widthDip, heightDip, dpi);
    }

    /// <summary>编译 HLSL 并建好效果。只需要做一次。</summary>
    public void EnsureGlass()
    {
        if (_glass is not null) return;

        string source = ShaderCompiler.ReadSource(Path.Combine("Effects", "LiquidGlass.hlsl"));
        App.Trace($"EnsureGlass: source {source.Length} chars");
        byte[] bytecode = ShaderCompiler.Compile(source, "main", "LiquidGlass.hlsl");
        App.Trace($"EnsureGlass: bytecode {bytecode.Length} bytes");
        _glass = new PixelShaderEffect(bytecode);
        App.Trace("EnsureGlass: PixelShaderEffect created");
    }

    /// <summary>画背景流光。坐标单位 = DIP。</summary>
    public void DrawBackdrop(CanvasDrawingSession ds, float width, float height)
    {
        ds.Clear(Color.FromArgb(255, 7, 9, 16));

        double t = _clock.Elapsed.TotalSeconds;
        float w = Math.Max(width, 1f);
        float h = Math.Max(height, 1f);
        float r = Math.Min(w, h);

        // 三团光斑，取自播放页主题色（紫 / 粉 / 青），慢速漂移模拟「封面取色」
        Blob(ds,
            w * (0.46f + (float)(0.16 * Math.Cos(t * 0.31))),
            h * (0.44f + (float)(0.18 * Math.Sin(t * 0.23))),
            r * 0.70f, Color.FromArgb(255, 96, 58, 168));
        Blob(ds,
            w * (0.72f + (float)(0.14 * Math.Sin(t * 0.19 + 1.7))),
            h * (0.62f + (float)(0.16 * Math.Cos(t * 0.27 + 0.6))),
            r * 0.62f, Color.FromArgb(255, 186, 72, 104));
        Blob(ds,
            w * (0.24f + (float)(0.12 * Math.Cos(t * 0.17 + 3.1))),
            h * (0.74f + (float)(0.14 * Math.Sin(t * 0.21 + 2.2))),
            r * 0.52f, Color.FromArgb(255, 28, 116, 150));

        // 细网格：用来肉眼判断玻璃里的模糊与折射
        DrawGrid(ds, w, h);
    }

    private static void Blob(CanvasDrawingSession ds, float x, float y, float radius, Color c)
    {
        var stops = new[]
        {
            new CanvasGradientStop { Position = 0f, Color = Color.FromArgb(235, c.R, c.G, c.B) },
            new CanvasGradientStop { Position = 0.45f, Color = Color.FromArgb(110, c.R, c.G, c.B) },
            new CanvasGradientStop { Position = 1f, Color = Color.FromArgb(0, c.R, c.G, c.B) },
        };
        using var brush = new CanvasRadialGradientBrush(
            ds, stops, CanvasEdgeBehavior.Clamp, CanvasAlphaMode.Premultiplied,
            CanvasColorSpace.Srgb, CanvasColorSpace.Srgb, CanvasBufferPrecision.Precision8UIntNormalized)
        {
            Center = new Vector2(x, y),
            RadiusX = radius,
            RadiusY = radius,
        };
        ds.FillCircle(x, y, radius, brush);
    }

    private static void DrawGrid(CanvasDrawingSession ds, float w, float h)
    {
        using var line = new CanvasSolidColorBrush(ds, Color.FromArgb(22, 255, 255, 255));
        const float step = 48f;
        for (float x = step; x < w; x += step)
            ds.DrawLine(x, 0, x, h, line, 1f);
        for (float y = step; y < h; y += step)
            ds.DrawLine(0, y, w, y, line, 1f);
    }

    /// <summary>
    /// 把玻璃画到目标 drawing session 上。背景纹理整张作为输入、整张作为输出：
    /// 这样 TEXCOORD0 就是 0..1 的无歧义 UV，着色器按 uv × TexSize 还原绝对像素坐标，
    /// 卡片外的区域在着色器里直接 alpha=0 丢弃。卡片位置用 <paramref name="cardRectInBackdrop"/>（DIP）传入。
    ///
    /// 不走「只画卡片子矩形 + MaxSamplerOffset」那条路：那个机制要求 Offset 坐标映射，
    /// 着色器会失去绝对坐标，圆角 / 法线 / 边缘光全都算不了。
    /// </summary>
    public void DrawGlass(
        CanvasDrawingSession ds,
        Rect cardRectInBackdrop,
        float dpiScale,
        float cornerRadiusPx,
        float blurRadiusPx)
    {
        if (_backdrop is null || _glass is null) return;

        var px = _backdrop.SizeInPixels;
        var e = _glass;
        e.Source1 = _backdrop;
        e.Properties["TexSize"] = new Vector2(px.Width, px.Height);
        e.Properties["CardOrigin"] = new Vector2(
            (float)cardRectInBackdrop.X * dpiScale,
            (float)cardRectInBackdrop.Y * dpiScale);
        e.Properties["CardSize"] = new Vector2(
            (float)cardRectInBackdrop.Width * dpiScale,
            (float)cardRectInBackdrop.Height * dpiScale);
        e.Properties["Radius"] = cornerRadiusPx;
        e.Properties["BlurRadius"] = blurRadiusPx;

        ds.DrawImage(e);
    }
}
