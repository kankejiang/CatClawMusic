using CatClawMusic.Core.Theme;
using Xunit;

namespace CatClawMusic.Tests.Core;

public sealed class ThemeProcessorTests
{
    [Fact]
    public void MonetSaturationClampsAndHslRedIsCorrect()
    {
        Assert.Equal(0.15, MonetPalette.ClampSaturation(0.01));
        Assert.Equal(0.60, MonetPalette.ClampSaturation(0.99));
        var red = MonetPalette.HslRgb(0, 0.5, 1);
        Assert.Equal(((byte)255, (byte)0, (byte)0), red);
        Assert.Equal(300.0, MonetPalette.RotateHue(240));
    }

    [Fact]
    public void DominantHuePrefersSaturatedPixels()
    {
        uint red = 0xFFCC2020;
        uint gray = 0xFF808080;
        var pixels = new[] { gray, red, red, gray, red };
        Assert.InRange(MonetPalette.DominantHue(pixels), 0, 10);
        Assert.Equal(330.0, MonetPalette.DominantHue(new[] { gray }));
    }

    [Fact]
    public void FrostedFlowRendersNonBasePixelsAndIsDeterministic()
    {
        var preset = FrostedFlowPreset.Dark;
        var colors = FrostedFlowProcessor.InterpolateColors(preset, 0.5f);
        var a = new int[16 * 10];
        var b = new int[16 * 10];
        FrostedFlowProcessor.Render(a, 16, 10, preset, colors, 1.25f, 0, 0, 1, 1);
        FrostedFlowProcessor.Render(b, 16, 10, preset, colors, 1.25f, 0, 0, 1, 1);
        Assert.Equal(a, b);
        Assert.Contains(a, p => p != FrostedFlowProcessor.BaseArgb);
        Assert.Equal((12, 6), FrostedFlowProcessor.SuggestBufferSize(192, 96, 240));
    }

    [Fact]
    public void AnimatorUsesHalfTimeScale()
    {
        var animator = new FrostedFlowAnimator(5);
        animator.Advance(2, playing: true);
        Assert.Equal(0.9f, animator.AnimTime, 3);
    }

    [Fact]
    public void CoverFlowScalesAndSaturates()
    {
        int w = 512, h = 256;
        var pixels = Enumerable.Repeat(unchecked((int)0xFF808080), w * h).ToArray();
        var scaled = CoverFlowProcessor.ScaleSource(pixels, w, h);
        Assert.Equal(256, scaled.Width);
        Assert.Equal(128, scaled.Height);

        int gray = unchecked((int)0xFF808080);
        int saturated = CoverFlowProcessor.ApplySaturation(gray, 2f);
        Assert.Equal(gray, saturated); // 灰色没有饱和度可加

        int red = unchecked((int)0xFFBF4040);
        int stronger = CoverFlowProcessor.ApplySaturation(red, 1.6f);
        var (h1, s1, v1) = CoverFlowProcessor.RgbToHsv((red >> 16) & 0xFF, (red >> 8) & 0xFF, red & 0xFF);
        var (h2, s2, v2) = CoverFlowProcessor.RgbToHsv((stronger >> 16) & 0xFF, (stronger >> 8) & 0xFF, stronger & 0xFF);
        Assert.True(s2 > s1);
        Assert.Equal(v1, v2, 2);
        Assert.Equal(h1, h2, 1);
    }

    [Fact]
    public void CoverFlowFrameHasExpectedCropAndBlur()
    {
        var src = new CoverSource(Enumerable.Repeat(unchecked((int)0xFF3366CC), 64 * 64).ToArray(), 64, 64);
        var frame = CoverFlowProcessor.Render(src, 80, 40, 12_000, 60, unchecked((int)0xFFF27DA8), true);
        Assert.Equal(80, frame.Width);
        Assert.Equal(40, frame.Height);
        Assert.Equal(80 * 40, frame.Pixels.Length);
        Assert.Contains(frame.Pixels, p => (p & 0xFFFFFF) != 0);
    }
}
