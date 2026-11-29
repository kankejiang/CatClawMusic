namespace CatClawMusic.Core.Lyrics;

/// <summary>
/// 桌面歌词窗口的几何规则（纯函数）：把拖动像素换算成「自屏幕顶部起算的比例」，以及加载时比例 → 顶部偏移。
///
/// 存比例而不是存像素是 Android/MAUI 一致的做法：换屏幕、缩放、转屏后位置仍然一致。
/// 窗口高度参与钳位，保证窗口不会被拖到完全看不见（顶部不高于 0、底部不超出屏幕底边）。
/// </summary>
public static class DesktopLyricGeometry
{
    /// <summary>比例钳位（默认 0.1..0.95；NaN 回落默认 0.75）。</summary>
    public static double ClampRatio(
        double ratio,
        double min = DesktopLyricSettings.MinPosYRatio,
        double max = DesktopLyricSettings.MaxPosYRatio)
    {
        if (double.IsNaN(ratio)) return DesktopLyricSettings.DefaultPosYRatio;
        if (max < min) (min, max) = (max, min);
        return Math.Clamp(ratio, min, max);
    }

    /// <summary>比例 → 窗口顶部像素偏移（先钳位比例；屏幕高度非法时返回 0）。</summary>
    public static double TopOffsetFromRatio(double ratio, double screenHeight)
    {
        if (screenHeight <= 0 || double.IsNaN(screenHeight)) return 0;
        return ClampRatio(ratio) * screenHeight;
    }

    /// <summary>比例 → 窗口顶部像素偏移（四舍五入为整数，供 XAML 定位）。</summary>
    public static int TopOffsetPixels(double ratio, double screenHeight) =>
        (int)Math.Round(TopOffsetFromRatio(ratio, screenHeight), MidpointRounding.AwayFromZero);

    /// <summary>窗口顶部像素偏移 → 比例（再钳位）。</summary>
    public static double RatioFromTop(double topPixels, double screenHeight)
    {
        if (screenHeight <= 0 || double.IsNaN(screenHeight) || double.IsNaN(topPixels))
        {
            return DesktopLyricSettings.DefaultPosYRatio;
        }
        return ClampRatio(topPixels / screenHeight);
    }

    /// <summary>
    /// 把窗口顶部像素钳到屏幕内：<c>0 ≤ top ≤ screenHeight - windowHeight</c>
    /// （窗口比屏幕还高时固定为 0）。
    /// </summary>
    public static double ClampTopOffset(double topPixels, double screenHeight, double windowHeight)
    {
        if (screenHeight <= 0 || double.IsNaN(screenHeight) || double.IsNaN(topPixels)) return 0;
        if (windowHeight < 0 || double.IsNaN(windowHeight)) windowHeight = 0;
        double max = Math.Max(0, screenHeight - windowHeight);
        return Math.Clamp(topPixels, 0, max);
    }

    /// <summary>
    /// 拖动过程中的窗口顶部像素：起始顶部 + 指针位移，再按窗口高度钳位。
    /// （与 Android <c>dragListener</c> 的 <c>dragStartParamsY + (rawY - dragStartY)</c> 同形，
    /// 但把「能拖出屏幕」收紧成「窗口至少完整留在屏幕内」。）
    /// </summary>
    public static double TopFromDrag(
        double dragStartTopPixels,
        double dragStartPointerY,
        double currentPointerY,
        double screenHeight,
        double windowHeight)
    {
        if (double.IsNaN(dragStartTopPixels) || double.IsNaN(dragStartPointerY) || double.IsNaN(currentPointerY))
        {
            return 0;
        }
        double moved = dragStartTopPixels + (currentPointerY - dragStartPointerY);
        return ClampTopOffset(moved, screenHeight, windowHeight);
    }

    /// <summary>拖动结束后要持久化的比例：钳位后顶部 / 屏幕高度，再钳到 0.1..0.95。</summary>
    public static double RatioFromDrag(
        double dragStartTopPixels,
        double dragStartPointerY,
        double currentPointerY,
        double screenHeight,
        double windowHeight)
    {
        if (screenHeight <= 0 || double.IsNaN(screenHeight)) return DesktopLyricSettings.DefaultPosYRatio;
        double top = TopFromDrag(
            dragStartTopPixels, dragStartPointerY, currentPointerY, screenHeight, windowHeight);
        return ClampRatio(top / screenHeight);
    }
}
