using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage.Streams;

namespace CatClawMusic.WinUI.Effects;

/// <summary>
/// 实时毛玻璃背景层（60fps 路线）。
/// 后台线程用 GDI 截取本窗口下面那块屏幕（本窗口已用
/// SetWindowDisplayAffinity(WDA_EXCLUDEFROMCAPTURE) 排除），降采样成小图后
/// 写到 WriteableBitmap；XAML 的 Image 直接由 GPU 拉伸铺满窗口，所以更新很便宜。
/// 磨砂质感来自低分辨率放大 + 上层的白色/暗色霜罩（BackdropWash）。
/// </summary>
public sealed partial class SkiaGlassLayer : Grid
{
    /// <summary>兼容旧调用的面板描述（这层不再画玻璃，玻璃由 XAML 主题画刷负责）。</summary>
    public sealed record PanelSpec(double X, double Y, double Width, double Height, double Radius);

    /// <summary>启动时截的桌面（在窗口出现前），用作首帧占位。</summary>
    public static byte[]? CapturedBackground { get; set; }

    private const int FrameWidth = 640;

    private readonly Image _image;
    private readonly CancellationTokenSource _cts = new();
    private readonly object _sync = new();
    private WriteableBitmap? _bitmap;
    private int _bitmapWidth;
    private int _bitmapHeight;
    private readonly SemaphoreSlim _frameSignal = new(0, 1);
    private bool _started;
    private bool _renderingHooked;
    private int _frames;
    private long _frameMs;
    private static bool _fpsLogging = Environment.GetEnvironmentVariable("CATCLAW_FPS_LOG") == "1";
    private static bool _fpsTest = Environment.GetEnvironmentVariable("CATCLAW_FPS_TEST") == "1";
    private static bool _refreshLogged;
    private static int _fpsLogTick;

    public SkiaGlassLayer()
    {
        IsHitTestVisible = false;
        _image = new Image
        {
            Stretch = Microsoft.UI.Xaml.Media.Stretch.Fill,
            IsHitTestVisible = false,
        };
        Children.Add(_image);
        Loaded += (_, _) => Start();
        Unloaded += (_, _) =>
        {
            if (_renderingHooked)
            {
                CompositionTarget.Rendering -= OnRendering;
                _renderingHooked = false;
            }
            _cts.Cancel();
        };
    }

    /// <summary>兼容旧接口：玻璃外观现在由 XAML 画刷负责，这里不需要做任何事。</summary>
    public void SetTheme(bool dark, double? coverHue)
    {
    }

    /// <summary>兼容旧接口：面板列表不再需要。</summary>
    public void UpdatePanels(IReadOnlyList<PanelSpec> panels)
    {
    }

    private void Start()
    {
        if (_started) return;
        _started = true;
        if (!_renderingHooked)
        {
            CompositionTarget.Rendering += OnRendering;
            _renderingHooked = true;
        }
        _ = Task.Run(CaptureLoopAsync);
    }

    /// <summary>每个合成帧（跟随显示器刷新率）请求一次抓屏。</summary>
    private void OnRendering(object? sender, object e)
    {
        if (_frameSignal.CurrentCount == 0)
        {
            _frameSignal.Release();
        }
    }

    private async Task CaptureLoopAsync()
    {
        byte[] pixels = Array.Empty<byte>();
        int width = 0;
        int height = 0;

        while (!_cts.IsCancellationRequested)
        {
            if (!_fpsTest)
            {
                try
                {
                    await _frameSignal.WaitAsync(_cts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) { break; }
            }

            try
            {
                long startTicks = Environment.TickCount64;
                if (CaptureFrame(ref pixels, out width, out height))
                {
                    _frameMs += Environment.TickCount64 - startTicks;
                    byte[] snapshot = pixels;
                    DispatcherQueue.TryEnqueue(() => UpdateBitmap(width, height, snapshot));
                    _frames++;
                    logFps();
                }
            }
            catch { }
        }
    }

    private void logFps()
    {
        if (!_fpsLogging) return;
        int now = Environment.TickCount;
        if (now - _fpsLogTick < 1000) return;
        try
        {
            string path = System.IO.Path.Combine(AppContext.BaseDirectory, "fps.log");
            string refresh = string.Empty;
            if (!_refreshLogged)
            {
                _refreshLogged = true;
                refresh = $" displayRefresh={GetDisplayRefreshRate()}Hz";
            }
            long avgMs = _frames > 0 ? _frameMs / _frames : 0;
            System.IO.File.AppendAllText(path, $"{DateTime.Now:HH:mm:ss} fps={_frames} captureAvgMs={avgMs}{refresh}{Environment.NewLine}");
        }
        catch { }
        _fpsLogTick = now;
        _frames = 0;
        _frameMs = 0;
    }

    /// <summary>截窗口区域 → 降采样成小图（低分辨率放大后就是磨砂模糊）。</summary>
    private static bool CaptureFrame(ref byte[] pixels, out int width, out int height)
    {
        width = 0;
        height = 0;
        try
        {
            IntPtr hwnd = GetForegroundCaptureWindow();
            if (hwnd == IntPtr.Zero || !GetWindowRect(hwnd, out RECT rect)) return false;
            int windowWidth = rect.Right - rect.Left;
            int windowHeight = rect.Bottom - rect.Top;
            if (windowWidth < 120 || windowHeight < 120) return false;

            width = FrameWidth;
            height = Math.Max(2, FrameWidth * windowHeight / windowWidth);
            using var small = new System.Drawing.Bitmap(
                width, height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (var graphics = System.Drawing.Graphics.FromImage(small))
            {
                IntPtr destinationDc = graphics.GetHdc();
                IntPtr sourceDc = GetDC(IntPtr.Zero);
                try
                {
                    SetStretchBltMode(destinationDc, COLORONCOLOR);
                    SetBrushOrgEx(destinationDc, 0, 0, IntPtr.Zero);
                    StretchBlt(
                        destinationDc, 0, 0, width, height,
                        sourceDc, rect.Left, rect.Top, windowWidth, windowHeight,
                        SRCCOPY);
                }
                finally
                {
                    graphics.ReleaseHdc(destinationDc);
                    ReleaseDC(IntPtr.Zero, sourceDc);
                }
            }

            int needed = width * height * 4;
            if (pixels.Length != needed) pixels = new byte[needed];

            var data = small.LockBits(
                new System.Drawing.Rectangle(0, 0, width, height),
                System.Drawing.Imaging.ImageLockMode.ReadOnly,
                System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            try
            {
                int copyBytes = Math.Min(data.Stride, width * 4);
                for (int y = 0; y < height; y++)
                {
                    Marshal.Copy(
                        IntPtr.Add(data.Scan0, y * data.Stride),
                        pixels,
                        y * width * 4,
                        copyBytes);
                }
            }
            finally
            {
                small.UnlockBits(data);
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    private void UpdateBitmap(int width, int height, byte[] pixels)
    {
        if (width <= 0 || height <= 0) return;

        if (_bitmap is null || _bitmapWidth != width || _bitmapHeight != height)
        {
            _bitmap = new WriteableBitmap(width, height);
            _bitmapWidth = width;
            _bitmapHeight = height;
            lock (_sync)
            {
                _image.Source = _bitmap;
            }
        }

        try
        {
            using var stream = _bitmap.PixelBuffer.AsStream();
            stream.Write(pixels, 0, pixels.Length);
        }
        catch (Exception)
        {
            // 个别系统性 API 不可用时退化为不刷新（背景保持上一帧）
            return;
        }
        _bitmap.Invalidate();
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

    private static IntPtr _captureWindow;

    public static void SetCaptureWindow(IntPtr hwnd) => _captureWindow = hwnd;

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);

    private const int HALFTONE = 4;
    private const int COLORONCOLOR = 3;
    private const uint SRCCOPY = 0x00CC0020;

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern bool StretchBlt(
        IntPtr hdcDest, int xDest, int yDest, int widthDest, int heightDest,
        IntPtr hdcSrc, int xSrc, int ySrc, int widthSrc, int heightSrc, uint rop);

    [DllImport("gdi32.dll")]
    private static extern int SetStretchBltMode(IntPtr hdc, int mode);

    [DllImport("gdi32.dll")]
    private static extern bool SetBrushOrgEx(IntPtr hdc, int x, int y, IntPtr previous);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DEVMODE
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
        public short dmSpecVersion;
        public short dmDriverVersion;
        public short dmSize;
        public short dmDriverExtra;
        public int dmFields;
        public int dmPositionX;
        public int dmPositionY;
        public int dmDisplayOrientation;
        public int dmDisplayFixedOutput;
        public short dmColor;
        public short dmDuplex;
        public short dmYResolution;
        public short dmTTOption;
        public short dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
        public short dmLogPixels;
        public int dmBitsPerPel;
        public int dmPelsWidth;
        public int dmPelsHeight;
        public int dmDisplayFlags;
        public int dmDisplayFrequency;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplaySettings(string? deviceName, int modeNum, ref DEVMODE devMode);

    private static int GetDisplayRefreshRate()
    {
        try
        {
            var mode = new DEVMODE { dmSize = (short)Marshal.SizeOf<DEVMODE>() };
            if (EnumDisplaySettings(null, -1, ref mode))
            {
                return mode.dmDisplayFrequency;
            }
        }
        catch { }
        return 0;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    private static IntPtr GetForegroundCaptureWindow()
    {
        if (_captureWindow != IntPtr.Zero) return _captureWindow;
        return GetForegroundWindow();
    }
}
