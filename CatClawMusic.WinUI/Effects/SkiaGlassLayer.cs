using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using CatClawMusic.Core.Theme;
using LiquidGlass.Skia;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using SkiaSharp;
using Windows.Storage.Streams;

namespace CatClawMusic.WinUI.Effects;

/// <summary>
/// 液态玻璃层（Skia 渲染，静态帧 + 后台线程）：
/// 先在后台线程把「流光背景 + 液态玻璃面板（折射 / 色散 / 模糊）」渲染成位图，
/// 再作为普通 Image 铺在 Shell 底层。这样不占用 UI 线程、也不会触发重绘风暴。
/// 面板布局 / 主题变化时重新渲染一帧。
/// </summary>
public sealed partial class SkiaGlassLayer : Grid
{
    /// <summary>一块玻璃面板的布局（DIP）。</summary>
    public sealed record PanelSpec(double X, double Y, double Width, double Height, double Radius);

    private readonly Image _image;
    private readonly object _sync = new();
    private readonly List<PanelSpec> _panels = new();
    private bool _dark;
    private double? _coverHue;
    private float _time;
    private bool _renderRunning;
    private bool _renderQueued;

    public SkiaGlassLayer()
    {
        IsHitTestVisible = false;
        _image = new Image
        {
            Stretch = Microsoft.UI.Xaml.Media.Stretch.Fill,
            IsHitTestVisible = false,
        };
        Children.Add(_image);
        SizeChanged += (_, e) =>
        {
            ScheduleRender();
        };
    }

    /// <summary>更新需要画玻璃的面板（导航栏 / 内容托板 / 迷你播放条）。</summary>
    public void UpdatePanels(IReadOnlyList<PanelSpec> panels)
    {
        lock (_sync)
        {
            _panels.Clear();
            _panels.AddRange(panels);
        }
        ScheduleRender();
    }

    /// <summary>主题：空闲浅色白珍珠 / 播放深色封面着色。</summary>
    public void SetTheme(bool dark, double? coverHue)
    {
        lock (_sync)
        {
            _dark = dark;
            _coverHue = coverHue;
            _time = 0f;
        }
        ScheduleRender();
    }

    /// <summary>空闲/播放切换时的渐变动画可以预渲染多帧；当前先静态一帧。</summary>
    public void Advance(float dt)
    {
        _time += dt;
    }

    private void ScheduleRender()
    {
        lock (_sync)
        {
            if (_renderRunning)
            {
                _renderQueued = true;
                return;
            }
        }
        _ = RenderAsync();
    }

    private async Task RenderAsync()
    {
        // 读取当前状态快照
        List<PanelSpec> panels;
        bool dark;
        double? hue;
        float time;
        int dipWidth;
        int dipHeight;
        lock (_sync)
        {
            _renderRunning = true;
            panels = new List<PanelSpec>(_panels);
            dark = _dark;
            hue = _coverHue;
            time = _time;
            dipWidth = (int)Math.Round(ActualWidth);
            dipHeight = (int)Math.Round(ActualHeight);
        }

        try
        {
            if (dipWidth < 80 || dipHeight < 80) return;

            byte[] png = await Task.Run(() => RenderPng(panels, dark, hue, time, dipWidth, dipHeight));
            if (png.Length == 0) return;

            DispatcherQueue.TryEnqueue(() => _ = ShowPngAsync(png));
        }
        finally
        {
            bool rerun;
            lock (_sync)
            {
                _renderRunning = false;
                rerun = _renderQueued;
                _renderQueued = false;
            }
            if (rerun)
            {
                _ = RenderAsync();
            }
        }
    }


    private async Task ShowPngAsync(byte[] png)
    {
        try
        {
            using var stream = new InMemoryRandomAccessStream();
            using (var writer = new DataWriter(stream.GetOutputStreamAt(0)))
            {
                writer.WriteBytes(png);
                await writer.StoreAsync();
                writer.DetachStream();
            }
            stream.Seek(0);
            var bitmap = new BitmapImage();
            await bitmap.SetSourceAsync(stream);
            _image.Source = bitmap;
        }
        catch (Exception ex)
        {
        }
    }

    private static byte[] RenderPng(
        List<PanelSpec> panels, bool dark, double? coverHue, float time, int dipWidth, int dipHeight)
    {
        try
        {
            // 低分辨率渲染再放大：玻璃是模糊材质，1/2 分辨率已足够，
            // CPU Skia 的着色器成本按面积下降 4 倍。
            float scale = Math.Min(1f, 1000f / dipWidth);
            int width = Math.Max(1, (int)(dipWidth * scale));
            int height = Math.Max(1, (int)(dipHeight * scale));
            float dipToRender = width / (float)dipWidth;

            using var surface = SKSurface.Create(new SKImageInfo(
                width, height, SKColorType.Bgra8888, SKAlphaType.Opaque, SKColorSpace.CreateSrgb()));
            if (surface is null) return Array.Empty<byte>();
            SKCanvas canvas = surface.Canvas;
            canvas.Clear(SKColors.Black);

            // 1) 流光背景
            DrawAurora(canvas, width, height, dipToRender, dark, coverHue, time);
            using var snapshot = surface.Snapshot();

            // 2) 液态玻璃面板
            using var painter = new GlassPainter();
            painter.SetSource(snapshot);
            var options = dark
                ? new GlassSurfaceOptions(Dark: true, TintAmount: 26, Density: Math.Max(1f, dipToRender))
                : new GlassSurfaceOptions(Dark: false, TintAmount: 18, Density: Math.Max(1f, dipToRender));

            foreach (PanelSpec panel in panels)
            {
                var rect = new SKRect(
                    (float)panel.X * dipToRender,
                    (float)panel.Y * dipToRender,
                    (float)(panel.X + panel.Width) * dipToRender,
                    (float)(panel.Y + panel.Height) * dipToRender);
                if (rect.Width <= 1 || rect.Height <= 1) continue;
                painter.DrawSurface(canvas, rect, (float)panel.Radius * dipToRender, options);
            }

            using var output = surface.Snapshot();
            using var data = output.Encode(SKEncodedImageFormat.Png, 90);
            return data.ToArray();
        }
        catch (Exception ex)
        {
            return Array.Empty<byte>();
        }
    }

    /// <summary>空闲：白珍珠 + 柔和彩色光斑；播放：封面主色深色流光。</summary>
    private static void DrawAurora(
        SKCanvas canvas, int width, int height, float scale,
        bool dark, double? coverHue, float time)
    {
        double hue = coverHue ?? 0;

        SKColor baseA, baseB, baseC, blob0, blob1, blob2, blob3;
        if (dark)
        {
            baseA = Hsl(hue, 0.45, 0.10);
            baseB = Hsl(hue + 24, 0.42, 0.16);
            baseC = Hsl(hue - 26, 0.40, 0.10);
            blob0 = Hsl(hue, 0.65, 0.32, 0.60);
            blob1 = Hsl(hue + 52, 0.55, 0.28, 0.45);
            blob2 = Hsl(hue - 48, 0.58, 0.26, 0.40);
            blob3 = Hsl(hue + 112, 0.50, 0.30, 0.32);
        }
        else
        {
            baseA = new SKColor(247, 250, 255);
            baseB = new SKColor(234, 241, 255);
            baseC = new SKColor(253, 242, 250);
            blob0 = new SKColor(255, 255, 255, 190);
            blob1 = new SKColor(74, 123, 232, 190);
            blob2 = new SKColor(232, 107, 184, 175);
            blob3 = new SKColor(56, 201, 180, 160);
        }

        using (var paint = new SKPaint
        {
            Shader = SKShader.CreateLinearGradient(
                new SKPoint(0, 0), new SKPoint(width, height),
                new[] { baseA, baseB, baseC }, null, SKShaderTileMode.Clamp),
            IsAntialias = true,
        })
        {
            canvas.DrawRect(new SKRect(0, 0, width, height), paint);
        }

        DrawBlob(canvas, width, height, 0.28 + 0.06 * Math.Sin(time * 0.21), 0.30 + 0.05 * Math.Cos(time * 0.17), 0.62, blob0);
        DrawBlob(canvas, width, height, 0.62 + 0.07 * Math.Cos(time * 0.19), 0.58 + 0.06 * Math.Sin(time * 0.23), 0.58, blob1);
        DrawBlob(canvas, width, height, 0.76 + 0.05 * Math.Sin(time * 0.16 + 1.7), 0.30 + 0.07 * Math.Cos(time * 0.20 + 0.6), 0.52, blob2);
        DrawBlob(canvas, width, height, 0.40 + 0.06 * Math.Cos(time * 0.18 + 2.4), 0.72 + 0.05 * Math.Sin(time * 0.15 + 1.1), 0.48, blob3);

        // 声波弧线：给玻璃边缘一点可折射的图形细节（音乐 App 的装饰）
        using (var arc = new SKPaint
        {
            Color = dark ? new SKColor(255, 255, 255, 70) : new SKColor(51, 65, 85, 120),
            StrokeWidth = Math.Max(1f, scale * 1.6f),
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
        })
        {
            float cx = width * 0.10f;
            float cy = height * 0.62f;
            float baseRadius = Math.Max(width, height) * 0.22f;
            for (int i = 0; i < 5; i++)
            {
                canvas.DrawCircle(cx, cy, baseRadius * (1f + i * 0.22f), arc);
            }
        }
        // 细斜纹：给玻璃一点可折射的高频细节（在玻璃后面会被模糊掉，边缘会弯折）
        using (var stripe = new SKPaint
        {
            Color = new SKColor(255, 255, 255, dark ? (byte)10 : (byte)22),
            StrokeWidth = Math.Max(1f, scale * 1.5f),
            IsAntialias = true,
        })
        {
            for (float x = -height; x < width + height; x += Math.Max(10f, width * 0.022f))
            {
                canvas.DrawLine(x, 0, x + height, height, stripe);
            }
        }
        using var sheen = new SKPaint
        {
            Shader = SKShader.CreateLinearGradient(
                new SKPoint(0, 0), new SKPoint(width, height),
                new[]
                {
                    new SKColor(255, 255, 255, 0),
                    new SKColor(255, 255, 255, dark ? (byte)18 : (byte)40),
                    new SKColor(255, 255, 255, 0),
                },
                new[] { 0f, 0.5f, 1f },
                SKShaderTileMode.Clamp),
            IsAntialias = true,
        };
        canvas.DrawRect(new SKRect(0, 0, width, height), sheen);
    }

    private static void DrawBlob(
        SKCanvas canvas, int width, int height,
        double cx, double cy, double radius, SKColor color)
    {
        float x = (float)(cx * width);
        float y = (float)(cy * height);
        float r = (float)(radius * Math.Max(width, height) * 0.62);
        using var paint = new SKPaint
        {
            Shader = SKShader.CreateRadialGradient(
                new SKPoint(x, y), r,
                new[]
                {
                    color,
                    color,
                    color.WithAlpha((byte)(color.Alpha * 0.75f)),
                    color.WithAlpha(0),
                },
                new[] { 0f, 0.72f, 0.9f, 1f },
                SKShaderTileMode.Clamp),
            IsAntialias = true,
        };
        canvas.DrawCircle(x, y, r, paint);
    }

    private static SKColor Hsl(double hue, double sat, double light, double alpha = 1.0)
    {
        (byte r, byte g, byte b) = MonetPalette.HslRgb(hue, light, sat);
        return new SKColor(r, g, b, (byte)Math.Round(Math.Clamp(alpha, 0, 1) * 255));
    }
}
