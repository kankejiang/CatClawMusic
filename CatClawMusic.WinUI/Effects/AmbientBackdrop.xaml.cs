using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading.Tasks;
using CatClawMusic.Core.Theme;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Streams;
using Windows.UI;

namespace CatClawMusic.WinUI.Effects;

/// <summary>
/// 全局「液态玻璃」背景层。
/// <list type="bullet">
/// <item>空闲（没有正在播放的歌）：白珍珠液态玻璃——白色/淡蓝/淡粉柔光在浅色底上缓慢流动。</item>
/// <item>播放中：用封面主色重铺底色与光斑，切换时与空闲层做 0.75s 交叉淡入。</item>
/// <item>动画走 Composition（Visual.Translation / Opacity）而不是 Storyboard：
///       WinUI 3 里 Storyboard 的 <c>(UIElement.RenderTransform).(TranslateTransform.X)</c>
///       属性路径会直接 fail-fast 崩进程，实测不可用。</item>
/// </list>
/// 由 ShellWindow 通过 <see cref="SetPlayback"/> 驱动；不做命中测试，不抢交互。
/// </summary>
public sealed partial class AmbientBackdrop : UserControl
{
    private static readonly Dictionary<string, double> HueCache = new(StringComparer.OrdinalIgnoreCase);

    private string? _coverPath;
    private bool _hasSong;
    private bool _animationsStarted;

    /// <summary>当前封面色相；空闲时为 null。ShellWindow 用它给玻璃托板/面板着色。</summary>
    public double? CoverHue { get; private set; }

    /// <summary>封面色相或空闲状态变化时触发，参数为色相（null 表示空闲）。</summary>
    public event Action<double?>? CoverHueChanged;

    public AmbientBackdrop()
    {
        InitializeComponent();
        SizeChanged += OnSizeChanged;
        Loaded += OnLoaded;
    }

    /// <summary>光斑故意画得比窗口大，这里裁到控件范围，避免溢出到 XAML 之外。</summary>
    private void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        Scene.Clip = new RectangleGeometry
        {
            Rect = new Windows.Foundation.Rect(0, 0, e.NewSize.Width, e.NewSize.Height),
        };
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_animationsStarted) return;
        _animationsStarted = true;
        try
        {
            StartAmbientAnimations();
            App.Trace("glass: composition animations started");
        }
        catch (Exception ex)
        {
            // 动画起不来就保持静态玻璃，不影响启动。
            App.Trace($"glass animation failed: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>播放状态变化时调用：无歌 → 白色液态玻璃；有歌 → 按封面主色着色。</summary>
    public void SetPlayback(bool hasSong, string? coverPath)
    {
        bool sameState = hasSong == _hasSong
            && string.Equals(coverPath, _coverPath, StringComparison.OrdinalIgnoreCase);
        _hasSong = hasSong;
        _coverPath = coverPath;
        if (sameState) return;

        if (hasSong && !string.IsNullOrWhiteSpace(coverPath)) _ = ApplyCoverAsync(coverPath);
        else
        {
            CoverHue = null;
            CoverHueChanged?.Invoke(null);
            Crossfade(toCover: false);
        }
    }

    // ---------------------------------------------------------------- 动画

    private void StartAmbientAnimations()
    {
        AnimateFloat(IdleBlob0, -110f, 130f, 70f, -90f, 36);
        AnimateFloat(IdleBlob1, 90f, -140f, -80f, 110f, 41);
        AnimateFloat(IdleBlob2, -120f, 120f, 90f, -120f, 47);
        AnimateFloat(IdleBlob3, 130f, -100f, -110f, 100f, 45);

        AnimateFloat(CoverBlob0, -130f, 120f, 100f, -120f, 32);
        AnimateFloat(CoverBlob1, 110f, -130f, -100f, 130f, 38);
        AnimateFloat(CoverBlob2, -90f, 140f, 110f, -150f, 43);
        AnimateFloat(CoverBlob3, 120f, -120f, -130f, 100f, 49);

        AnimateHorizontal(SheenHolder, -280f, 360f, 64);
    }

    /// <summary>光斑在 X/Y 上各自往返漂移；用 Translation 而不是 Offset，避免覆盖布局位置。</summary>
    private static void AnimateFloat(UIElement element, float x0, float x1, float y0, float y1, float seconds)
    {
        Visual visual = ElementCompositionPreview.GetElementVisual(element);
        Compositor compositor = visual.Compositor;

        Vector3KeyFrameAnimation move = compositor.CreateVector3KeyFrameAnimation();
        move.InsertKeyFrame(0f, new Vector3(x0, y0, 0f));
        move.InsertKeyFrame(1f, new Vector3(x1, y1, 0f), compositor.CreateCubicBezierEasingFunction(new Vector2(0.45f, 0f), new Vector2(0.55f, 1f)));
        move.Duration = TimeSpan.FromSeconds(seconds);
        move.IterationBehavior = AnimationIterationBehavior.Forever;
        move.Direction = AnimationDirection.Alternate;
        visual.StartAnimation("Translation", move);
    }

    private static void AnimateHorizontal(UIElement element, float from, float to, float seconds)
    {
        Visual visual = ElementCompositionPreview.GetElementVisual(element);
        Compositor compositor = visual.Compositor;

        Vector3KeyFrameAnimation move = compositor.CreateVector3KeyFrameAnimation();
        move.InsertKeyFrame(0f, new Vector3(from, 0f, 0f));
        move.InsertKeyFrame(1f, new Vector3(to, 0f, 0f), compositor.CreateCubicBezierEasingFunction(new Vector2(0.45f, 0f), new Vector2(0.55f, 1f)));
        move.Duration = TimeSpan.FromSeconds(seconds);
        move.IterationBehavior = AnimationIterationBehavior.Forever;
        move.Direction = AnimationDirection.Alternate;
        visual.StartAnimation("Translation", move);
    }

    private void Crossfade(bool toCover)
    {
        AnimateOpacity(IdleLayer, toCover ? 0f : 1f);
        AnimateOpacity(CoverLayer, toCover ? 1f : 0f);
    }

    private static void AnimateOpacity(UIElement element, float to)
    {
        Visual visual = ElementCompositionPreview.GetElementVisual(element);
        Compositor compositor = visual.Compositor;

        ScalarKeyFrameAnimation fade = compositor.CreateScalarKeyFrameAnimation();
        // 不写 0 关键帧：从当前值开始插值，连续切换也不会跳。
        fade.InsertKeyFrame(1f, to, compositor.CreateCubicBezierEasingFunction(
            new Vector2(0.4f, 0f), new Vector2(0.2f, 1f)));
        fade.Duration = TimeSpan.FromMilliseconds(750);
        visual.StartAnimation("Opacity", fade);
    }

    // ---------------------------------------------------------------- 封面取色

    private async Task ApplyCoverAsync(string coverPath)
    {
        double hue;
        try
        {
            hue = await LoadCoverHueAsync(coverPath);
        }
        catch
        {
            // 封面读不出来时退到品牌粉，而不是闪回白色（观感更稳定）。
            hue = 330.0;
        }

        if (!string.Equals(coverPath, _coverPath, StringComparison.OrdinalIgnoreCase)) return;

        ApplyCoverPalette(hue);
        CoverHue = hue;
        CoverHueChanged?.Invoke(hue);
        Crossfade(toCover: true);
        App.Trace($"glass: cover tint hue={hue:0}");
    }

    private void ApplyCoverPalette(double hue)
    {
        SetLayerGradient(CoverLayer,
            Hsl(hue, 0.42, 0.085),
            Hsl(hue + 22, 0.40, 0.140),
            Hsl(hue - 28, 0.38, 0.100));

        SetBlob(CoverBlob0, Hsl(hue, 0.62, 0.30, 0.85), Hsl(hue, 0.62, 0.30, 0.30));
        SetBlob(CoverBlob1, Hsl(hue + 52, 0.52, 0.26, 0.62), Hsl(hue + 52, 0.52, 0.26, 0.20));
        SetBlob(CoverBlob2, Hsl(hue - 48, 0.56, 0.24, 0.55), Hsl(hue - 48, 0.56, 0.24, 0.18));
        SetBlob(CoverBlob3, Hsl(hue + 112, 0.48, 0.28, 0.45), Hsl(hue + 112, 0.48, 0.28, 0.14));
    }

    private static void SetLayerGradient(Grid layer, Color start, Color middle, Color end)
    {
        if (layer.Background is not LinearGradientBrush brush || brush.GradientStops.Count < 3) return;
        brush.GradientStops[0].Color = start;
        brush.GradientStops[1].Color = middle;
        brush.GradientStops[2].Color = end;
    }

    private static void SetBlob(Ellipse blob, Color center, Color middle)
    {
        if (blob.Fill is not RadialGradientBrush brush || brush.GradientStops.Count < 4) return;
        brush.GradientStops[0].Color = center;
        brush.GradientStops[1].Color = middle;
        brush.GradientStops[2].Color = Color.FromArgb(
            (byte)Math.Round(middle.A * 0.45), middle.R, middle.G, middle.B);
        brush.GradientStops[3].Color = Color.FromArgb(0, center.R, center.G, center.B);
    }

    private static Color Hsl(double hue, double sat, double light, double alpha = 1.0)
    {
        (byte r, byte g, byte b) = MonetPalette.HslRgb(hue, light, sat);
        byte a = (byte)Math.Round(Math.Clamp(alpha, 0.0, 1.0) * 255);
        return Color.FromArgb(a, r, g, b);
    }

    /// <summary>解码一张小封面，交给 Core 的莫奈取色算主色相。</summary>
    private static async Task<double> LoadCoverHueAsync(string path)
    {
        if (HueCache.TryGetValue(path, out double cached)) return cached;

        StorageFile file = await StorageFile.GetFileFromPathAsync(path);
        using IRandomAccessStream stream = await file.OpenAsync(FileAccessMode.Read);
        BitmapDecoder decoder = await BitmapDecoder.CreateAsync(stream);
        using SoftwareBitmap bitmap = await decoder.GetSoftwareBitmapAsync(
            BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied);

        int width = bitmap.PixelWidth;
        int height = bitmap.PixelHeight;
        int count = width * height;
        var buffer = new Windows.Storage.Streams.Buffer((uint)(count * 4));
        bitmap.CopyToBuffer(buffer);
        var reader = DataReader.FromBuffer(buffer);
        byte[] bytes = new byte[buffer.Length];
        reader.ReadBytes(bytes);

        // 大封面不必逐像素：抽稀到 ~4k 个采样点，取色的统计效果一样。
        int step = Math.Max(1, (int)Math.Sqrt(count / 4096.0));
        int samples = (count + step - 1) / step;
        var pixels = new uint[samples];
        int n = 0;
        for (int i = 0; i < count; i += step)
        {
            int o = i * 4;
            pixels[n++] = ((uint)bytes[o + 3] << 24) | ((uint)bytes[o + 2] << 16)
                          | ((uint)bytes[o + 1] << 8) | bytes[o];
        }

        double hue = MonetPalette.DominantHue(pixels);
        if (HueCache.Count > 32) HueCache.Clear();
        HueCache[path] = hue;
        return hue;
    }
}
