using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using CatClawMusic.Core.Theme;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SkiaSharp;
using SkiaSharp.Views.Windows;

namespace CatClawMusic.WinUI.Effects;

/// <summary>
/// 实时毛玻璃 + 液态玻璃 UI 层。
/// 后台线程用 GDI 持续截取「本窗口下面」的屏幕画面（窗口本身已用
/// SetWindowDisplayAffinity(WDA_EXCLUDEFROMCAPTURE) 排除在截屏之外，
/// 所以抓到的是下层窗口/桌面的实时画面），降采样 + 高斯模糊后铺满窗口；
/// 上层再用轻量玻璃面板画高光/描边/半透明填充，就是实时亚克力 + 液态玻璃质感。
/// </summary>
public sealed partial class SkiaGlassLayer : Grid
{
    /// <summary>一块玻璃面板的布局（DIP）。</summary>
    public sealed record PanelSpec(double X, double Y, double Width, double Height, double Radius);

    /// <summary>启动时截的桌面（在窗口出现前），作为首帧占位素材。</summary>
    public static byte[]? CapturedBackground { get; set; }

    private const int CaptureIntervalMs = 180;
    private const int FrameWidth = 420;

    private readonly SKXamlCanvas _canvas;
    private readonly object _sync = new();
    private readonly CancellationTokenSource _cts = new();
    private List<PanelSpec> _panels = new();
    private SKImage? _frame;
    private SKImage? _sharpFrame;
    private SKImage? _placeholder;
    private bool _dark;
    private double? _coverHue;
    private bool _captureStarted;

    public SkiaGlassLayer()
    {
        IsHitTestVisible = false;
        _canvas = new SKXamlCanvas { IsHitTestVisible = false };
        _canvas.PaintSurface += OnPaintSurface;
        Children.Add(_canvas);
        SizeChanged += (_, _) => _canvas.Invalidate();
        Loaded += (_, _) => StartCapture();
        Unloaded += (_, _) =>
        {
            _cts.Cancel();
        };
    }

    /// <summary>更新需要画玻璃的面板（标题栏 / 导航栏 / 内容托板 / 迷你播放条）。</summary>
    public void UpdatePanels(IReadOnlyList<PanelSpec> panels)
    {
        lock (_sync)
        {
            _panels = new List<PanelSpec>(panels);
        }
        _canvas.Invalidate();
    }

    /// <summary>主题：空闲浅色白玻璃 / 播放深色封面着色。</summary>
    public void SetTheme(bool dark, double? coverHue)
    {
        lock (_sync)
        {
            _dark = dark;
            _coverHue = coverHue;
        }
        _canvas.Invalidate();
    }

    private void StartCapture()
    {
        if (_captureStarted) return;
        _captureStarted = true;

        // 首帧占位：启动时截的桌面，避免出现一瞬间空白
        try
        {
            if (CapturedBackground is { Length: > 0 } png)
            {
                using var data = SKData.CreateCopy(png);
                _placeholder = SKImage.FromEncodedData(data);
            }
        }
        catch { }

        _ = Task.Run(CaptureLoopAsync);
    }

    private async Task CaptureLoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            try
            {
                (SKImage? frame, SKImage? sharpFrame) = CaptureFrame();
                if (frame is not null)
                {
                    Interlocked.Exchange(ref _frame, frame);
                    if (sharpFrame is not null) Interlocked.Exchange(ref _sharpFrame, sharpFrame);
                    DispatcherQueue.TryEnqueue(() => _canvas.Invalidate());
                }
            }
            catch { }

            try { await Task.Delay(CaptureIntervalMs, _cts.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
        }
    }

    /// <summary>截取本窗口下面的实时画面：屏幕 → 裁到窗口区域 → 降采样；
    /// 返回「模糊+霜罩」的整窗背景，以及「只做轻微模糊」的清晰版本给玻璃折射用。</summary>
    private static (SKImage? Blurred, SKImage? Sharp) CaptureFrame()
    {
        try
        {
            IntPtr hwnd = GetForegroundCaptureWindow();
            if (hwnd == IntPtr.Zero) return (null, null);
            if (!GetWindowRect(hwnd, out RECT windowRect)) return (null, null);

            int windowWidth = windowRect.Right - windowRect.Left;
            int windowHeight = windowRect.Bottom - windowRect.Top;
            if (windowWidth < 120 || windowHeight < 120) return (null, null);

            // 只截窗口所在的那块屏幕，不复制整屏
            using var screen = new System.Drawing.Bitmap(windowWidth, windowHeight);
            using (var graphics = System.Drawing.Graphics.FromImage(screen))
            {
                graphics.CopyFromScreen(
                    windowRect.Left, windowRect.Top, 0, 0,
                    new System.Drawing.Size(windowWidth, windowHeight));
            }

            int frameWidth = FrameWidth;
            int frameHeight = Math.Max(2, windowWidth == 0 ? 2 : frameWidth * windowHeight / windowWidth);
            using var small = new System.Drawing.Bitmap(frameWidth, frameHeight);
            using (var graphics = System.Drawing.Graphics.FromImage(small))
            {
                graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBilinear;
                graphics.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
                graphics.DrawImage(
                    screen,
                    new System.Drawing.Rectangle(0, 0, frameWidth, frameHeight),
                    new System.Drawing.Rectangle(0, 0, windowWidth, windowHeight),
                    System.Drawing.GraphicsUnit.Pixel);
            }


            // 小图 → SKBitmap：模糊 + 霜罩（不走 PNG 编解码，省 CPU）
            using SKBitmap? source = BitmapToSkBitmap(small);
            if (source is null) return (null, null);
            var targetInfo = new SKImageInfo(
                frameWidth, frameHeight, SKColorType.Bgra8888, SKAlphaType.Opaque, SKColorSpace.CreateSrgb());
            var target = new SKBitmap(targetInfo);
            var sharpTarget = new SKBitmap(targetInfo);
            using (var canvas = new SKCanvas(target))
            {
                canvas.Clear(SKColors.Black);
                float sigma = Math.Max(3f, frameWidth / 60f);
                using var sourceImage = SKImage.FromBitmap(source);
                using var blurPaint = new SKPaint { ImageFilter = SKImageFilter.CreateBlur(sigma, sigma) };
                canvas.DrawImage(
                    sourceImage,
                    new SKRect(0, 0, frameWidth, frameHeight),
                    new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear),
                    blurPaint);

                // 霜罩：让下层窗口的细节柔化，同时保证本应用内容可读
                using (var wash = new SKPaint { Color = new SKColor(248, 250, 255, 74) })
                {
                    canvas.DrawRect(new SKRect(0, 0, frameWidth, frameHeight), wash);
                }
                using (var glow = new SKPaint
                {
                    Shader = SKShader.CreateLinearGradient(
                        new SKPoint(0, 0), new SKPoint(0, frameHeight * 0.55f),
                        new[] { new SKColor(255, 255, 255, 90), new SKColor(255, 255, 255, 0) },
                        null,
                        SKShaderTileMode.Clamp),
                })
                {
                    canvas.DrawRect(new SKRect(0, 0, frameWidth, frameHeight * 0.55f), glow);
                }
            }

            // 玻璃折射用的清晰版：只做一点点预模糊，保留可折射的细节
            using (var sharpCanvas = new SKCanvas(sharpTarget))
            {
                sharpCanvas.Clear(SKColors.Black);
                using var sourceImage = SKImage.FromBitmap(source);
                using var softPaint = new SKPaint { ImageFilter = SKImageFilter.CreateBlur(1.2f, 1.2f) };
                sharpCanvas.DrawImage(
                    sourceImage,
                    new SKRect(0, 0, frameWidth, frameHeight),
                    new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear),
                    softPaint);
            }

            if (Environment.GetEnvironmentVariable("CATCLAW_SAVE_FRAME") == "1")
            {
                try
                {
                    string path = Path.Combine(AppContext.BaseDirectory, "capture-frame.png");
                    if (!File.Exists(path))
                    {
                        using var saved = target.Encode(SKEncodedImageFormat.Png, 90);
                        if (saved is not null) File.WriteAllBytes(path, saved.ToArray());
                    }
                }
                catch { }
            }

            return (SKImage.FromBitmap(target), SKImage.FromBitmap(sharpTarget));
        }
        catch
        {
            return (null, null);
        }
    }

    /// <summary>System.Drawing.Bitmap → SKBitmap（像素拷进去，SKBitmap 自己持有内存）。</summary>
    private static SKBitmap? BitmapToSkBitmap(System.Drawing.Bitmap bitmap)
    {
        var info = new SKImageInfo(bitmap.Width, bitmap.Height, SKColorType.Bgra8888, SKAlphaType.Opaque);
        var target = new SKBitmap(info);
        var data = bitmap.LockBits(
            new System.Drawing.Rectangle(0, 0, bitmap.Width, bitmap.Height),
            System.Drawing.Imaging.ImageLockMode.ReadOnly,
            System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        try
        {
            IntPtr targetPixels = target.GetPixels();
            int sourceStride = data.Stride;
            int targetStride = target.RowBytes;
            var row = new byte[Math.Min(sourceStride, targetStride)];
            int copyBytes = Math.Min(sourceStride, targetStride);
            for (int y = 0; y < bitmap.Height; y++)
            {
                Marshal.Copy(IntPtr.Add(data.Scan0, y * sourceStride), row, 0, copyBytes);
                Marshal.Copy(row, 0, IntPtr.Add(targetPixels, y * targetStride), copyBytes);
            }
        }
        finally
        {
            bitmap.UnlockBits(data);
        }
        return target;
    }
    private void OnPaintSurface(object? sender, SKPaintSurfaceEventArgs e)
    {
        SKCanvas canvas = e.Surface.Canvas;
        int pixelWidth = e.Info.Width;
        int pixelHeight = e.Info.Height;
        canvas.Clear(SKColors.Black);

        float dipToPixel = (float)(pixelWidth / Math.Max(1.0, ActualWidth));
        bool dark;
        double? coverHue;
        lock (_sync)
        {
            dark = _dark;
            coverHue = _coverHue;
        }

        SKImage? frame = Volatile.Read(ref _frame);
        SKImage? sharpFrame = Volatile.Read(ref _sharpFrame);
        SKImage? backdrop = frame ?? _placeholder;
        if (backdrop is not null)
        {
            DrawCover(canvas, backdrop, pixelWidth, pixelHeight);
        }
        else
        {
            DrawAurora(canvas, pixelWidth, pixelHeight, dipToPixel, dark, coverHue, 0f);
        }

        DrawGlassPanels(canvas, backdrop, sharpFrame, pixelWidth, pixelHeight, dipToPixel, dark, coverHue);
        MaybeSaveComposite(e.Surface);
    }

    private static bool _compositeSaved;

    /// <summary>调试：把应用实际渲染出来的一帧（含玻璃）存成 PNG，便于不截图也能核对效果。</summary>
    private static void MaybeSaveComposite(SKSurface surface)
    {
        if (_compositeSaved || Environment.GetEnvironmentVariable("CATCLAW_SAVE_COMPOSITE") != "1") return;
        _compositeSaved = true;
        try
        {
            using var snapshot = surface.Snapshot();
            using var data = snapshot.Encode(SKEncodedImageFormat.Png, 95);
            if (data is not null)
            {
                File.WriteAllBytes(
                    Path.Combine(AppContext.BaseDirectory, "composite-frame.png"),
                    data.ToArray());
            }
        }
        catch { }
    }

    private static void DrawCover(SKCanvas canvas, SKImage image, int pixelWidth, int pixelHeight, SKPaint? paint = null)
    {
        float cover = Math.Max((float)pixelWidth / image.Width, (float)pixelHeight / image.Height);
        float width = image.Width * cover;
        float height = image.Height * cover;
        float left = (pixelWidth - width) * 0.5f;
        float top = (pixelHeight - height) * 0.5f;
        canvas.DrawImage(
            image,
            new SKRect(left, top, left + width, top + height),
            new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear),
            paint);
    }

    /// <summary>
    /// 玻璃面板：真折射 + 色散（对实时背景做放大/分通道位移，边缘可见弯折和彩边），
    /// 再叠半透明填充、外描边、顶部高光。全部是便宜的光栅操作，能跟上实时背景。
    /// </summary>
    private void DrawGlassPanels(
        SKCanvas canvas, SKImage? backdrop, SKImage? lensSource, int pixelWidth, int pixelHeight,
        float dipToPixel, bool dark, double? coverHue)
    {
        List<PanelSpec> panels;
        lock (_sync)
        {
            panels = new List<PanelSpec>(_panels);
        }

        double hue = coverHue ?? 0;
        SKColor topFill = dark
            ? Hsl(hue, 0.42, 0.30, 0.30)
            : new SKColor(255, 255, 255, 66);
        SKColor bottomFill = dark
            ? Hsl(hue, 0.42, 0.16, 0.20)
            : new SKColor(255, 255, 255, 30);
        SKColor border = dark
            ? new SKColor(255, 255, 255, 58)
            : new SKColor(255, 255, 255, 195);

        foreach (PanelSpec panel in panels)
        {
            var rect = new SKRect(
                (float)panel.X * dipToPixel,
                (float)panel.Y * dipToPixel,
                (float)(panel.X + panel.Width) * dipToPixel,
                (float)(panel.Y + panel.Height) * dipToPixel);
            if (rect.Width <= 2 || rect.Height <= 2) continue;
            float radius = (float)panel.Radius * dipToPixel;

            // 投影
            using (var shadow = new SKPaint
            {
                IsAntialias = true,
                Color = new SKColor(10, 18, 36, dark ? (byte)70 : (byte)38),
                ImageFilter = SKImageFilter.CreateBlur(9f * dipToPixel, 9f * dipToPixel),
            })
            {
                var shadowRect = new SKRect(
                    rect.Left + 2 * dipToPixel,
                    rect.Top + 5 * dipToPixel,
                    rect.Right + 2 * dipToPixel,
                    rect.Bottom + 7 * dipToPixel);
                canvas.DrawRoundRect(shadowRect, radius, radius, shadow);
            }

            // 折射 + 色散：把实时背景按面板放大，R/G/B 通道用不同放大倍率错开，
            // 面板边缘就能看到内容弯折和彩色镶边（真·液态玻璃观感）
            SKImage? lens = lensSource ?? backdrop;
            if (lens is not null)
            {
                DrawLens(canvas, lens, rect, radius, pixelWidth, pixelHeight);
            }

            // 玻璃填充
            using (var fill = new SKPaint
            {
                IsAntialias = true,
                Shader = SKShader.CreateLinearGradient(
                    new SKPoint(rect.Left, rect.Top),
                    new SKPoint(rect.Left, rect.Bottom),
                    new[] { topFill, bottomFill },
                    null,
                    SKShaderTileMode.Clamp),
            })
            {
                canvas.DrawRoundRect(rect, radius, radius, fill);
            }

            // 外描边（玻璃边缘）
            using (var stroke = new SKPaint
            {
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = Math.Max(1f, 1.1f * dipToPixel),
                Color = border,
            })
            {
                canvas.DrawRoundRect(rect, radius, radius, stroke);
            }

            // 顶部内高光，强化液态玻璃的"边缘亮线"
            using (var highlight = new SKPaint
            {
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = Math.Max(1f, 1.2f * dipToPixel),
                Color = new SKColor(255, 255, 255, dark ? (byte)70 : (byte)210),
            })
            {
                float inset = 1.5f * dipToPixel;
                canvas.DrawLine(
                    rect.Left + radius * 0.6f + inset,
                    rect.Top + inset,
                    rect.Right - radius * 0.6f - inset,
                    rect.Top + inset,
                    highlight);
            }
        }
    }

    /// <summary>折射透镜：面板区域裁切 + 放大背景 + RGB 通道错位（色散）。</summary>
    private static void DrawLens(
        SKCanvas canvas, SKImage image, SKRect rect, float radius, int pixelWidth, int pixelHeight)
    {
        canvas.Save();
        using (var clip = new SKPath())
        {
            clip.AddRoundRect(rect, radius, radius);
            canvas.ClipPath(clip, SKClipOperation.Intersect, true);
        }

        // 打底：避免通道叠加把下面的背景也加亮
        using (var basePaint = new SKPaint { Color = SKColors.Black })
        {
            canvas.DrawRoundRect(rect, radius, radius, basePaint);
        }

        // 背景 cover 映射，用于把面板区域换算成图片上的小矩形（只画需要的那块，省 CPU）
        float cover = Math.Max((float)pixelWidth / image.Width, (float)pixelHeight / image.Height);
        float drawWidth = image.Width * cover;
        float drawHeight = image.Height * cover;
        float originX = (pixelWidth - drawWidth) * 0.5f;
        float originY = (pixelHeight - drawHeight) * 0.5f;

        float cx = rect.MidX;
        float cy = rect.MidY;
        bool bigPanel = rect.Width * rect.Height > 220000f;
        // 大面板只做一次放大（折射明显但省 CPU）；小面板保留三通道色散
        float[] scales = bigPanel ? new[] { 1.06f } : new[] { 1.016f, 1.034f, 1.052f };
        SKColorFilter[]? filters = bigPanel ? null : ChannelFilters();
        for (int i = 0; i < scales.Length; i++)
        {
            float halfWidth = rect.Width * scales[i] * 0.5f;
            float halfHeight = rect.Height * scales[i] * 0.5f;
            var dest = new SKRect(cx - halfWidth, cy - halfHeight, cx + halfWidth, cy + halfHeight);
            var src = new SKRect(
                (dest.Left - originX) / drawWidth * image.Width,
                (dest.Top - originY) / drawHeight * image.Height,
                (dest.Right - originX) / drawWidth * image.Width,
                (dest.Bottom - originY) / drawHeight * image.Height);
            using var paint = new SKPaint
            {
                IsAntialias = true,
                BlendMode = bigPanel ? SKBlendMode.SrcOver : SKBlendMode.Plus,
                ColorFilter = filters?[i],
            };
            canvas.DrawImage(
                image,
                src,
                dest,
                new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear),
                paint);
        }

        canvas.Restore();
    }

    private static SKColorFilter[]? _channelFilters;

    private static SKColorFilter[] ChannelFilters()
    {
        if (_channelFilters is not null) return _channelFilters;
        // 只保留单个颜色通道（alpha 不动），三通道 Plus 叠加还原彩色画面
        _channelFilters = new[]
        {
            SKColorFilter.CreateColorMatrix(new float[]
            {
                1, 0, 0, 0, 0,
                0, 0, 0, 0, 0,
                0, 0, 0, 0, 0,
                0, 0, 0, 1, 0,
            }),
            SKColorFilter.CreateColorMatrix(new float[]
            {
                0, 0, 0, 0, 0,
                0, 1, 0, 0, 0,
                0, 0, 0, 0, 0,
                0, 0, 0, 1, 0,
            }),
            SKColorFilter.CreateColorMatrix(new float[]
            {
                0, 0, 0, 0, 0,
                0, 0, 0, 0, 0,
                0, 0, 1, 0, 0,
                0, 0, 0, 1, 0,
            }),
        };
        return _channelFilters;
    }

    /// <summary>抓不到屏幕时的兜底背景：白珍珠 / 封面主色流光。</summary>
    private static void DrawAurora(
        SKCanvas canvas, int width, int height, float scale,
        bool dark, double? coverHue, float time)
    {
        double hue = coverHue ?? 0;
        SKColor baseA = dark ? Hsl(hue, 0.45, 0.10) : new SKColor(247, 250, 255);
        SKColor baseB = dark ? Hsl(hue + 24, 0.42, 0.16) : new SKColor(234, 241, 255);
        SKColor baseC = dark ? Hsl(hue - 26, 0.40, 0.10) : new SKColor(253, 242, 250);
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

        DrawBlob(canvas, width, height, 0.28 + 0.06 * Math.Sin(time * 0.21), 0.30 + 0.05 * Math.Cos(time * 0.17), 0.62,
            dark ? Hsl(hue, 0.65, 0.32, 0.60) : new SKColor(255, 255, 255, 190));
        DrawBlob(canvas, width, height, 0.62 + 0.07 * Math.Cos(time * 0.19), 0.58 + 0.06 * Math.Sin(time * 0.23), 0.58,
            dark ? Hsl(hue + 52, 0.55, 0.28, 0.45) : new SKColor(74, 123, 232, 190));
        DrawBlob(canvas, width, height, 0.76 + 0.05 * Math.Sin(time * 0.16 + 1.7), 0.30 + 0.07 * Math.Cos(time * 0.20 + 0.6), 0.52,
            dark ? Hsl(hue - 48, 0.58, 0.26, 0.40) : new SKColor(232, 107, 184, 175));
        DrawBlob(canvas, width, height, 0.40 + 0.06 * Math.Cos(time * 0.18 + 2.4), 0.72 + 0.05 * Math.Sin(time * 0.15 + 1.1), 0.48,
            dark ? Hsl(hue + 112, 0.50, 0.30, 0.32) : new SKColor(56, 201, 180, 160));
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

    // ---- Win32 ----

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    /// <summary>本应用窗口句柄：优先取当前前台窗口，交给 ShellWindow 注入。</summary>
    private static IntPtr _captureWindow;

    public static void SetCaptureWindow(IntPtr hwnd) => _captureWindow = hwnd;

    private static IntPtr GetForegroundCaptureWindow()
    {
        if (_captureWindow != IntPtr.Zero) return _captureWindow;
        return GetForegroundWindow();
    }
}
