using System.Runtime.InteropServices;

namespace CatClawMusic.WinUI.Interop;

/// <summary>
/// DWM 窗口效果。全部是 Win32 原生属性，不经过任何框架包装层。
/// 参考：https://learn.microsoft.com/windows/win32/api/dwmapi/ne-dwmapi-dwmwindowattribute
/// </summary>
internal static class DwmEffects
{
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWA_BORDER_COLOR = 34;
    private const int DWMWA_SYSTEMBACKDROP_TYPE = 38;

    private const int DWMWCP_DEFAULT = 0;
    private const int DWMWCP_DONOTROUND = 1;
    private const int DWMWCP_ROUND = 2;
    private const int DWMWCP_ROUNDSMALL = 3;

    // 对应 DWMSBT_*：2 = Mica，3 = Acrylic，4 = Tabbed
    private const int DWMSBT_AUTO = 0;
    private const int DWMSBT_NONE = 1;
    private const int DWMSBT_MAINWINDOW = 2;
    private const int DWMSBT_TRANSIENTWINDOW = 3;
    private const int DWMSBT_TABBEDWINDOW = 4;

    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_LAYERED = 0x00080000;
    private const uint LWA_ALPHA = 0x2;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int GetWindowLong(IntPtr hwnd, int index);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int SetWindowLong(IntPtr hwnd, int index, int value);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint colorKey, byte alpha, uint flags);

    /// <summary>整窗 alpha 透明（RDP 下 DWM 材质不可用时的真透明兜底）。</summary>
    public static void SetWindowAlpha(IntPtr hwnd, byte alpha)
    {
        int exStyle = GetWindowLong(hwnd, GWL_EXSTYLE);
        if ((exStyle & WS_EX_LAYERED) == 0)
        {
            SetWindowLong(hwnd, GWL_EXSTYLE, exStyle | WS_EX_LAYERED);
        }
        SetLayeredWindowAttributes(hwnd, 0, alpha, LWA_ALPHA);
    }
    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    private const int SM_REMOTESESSION = 0x1000;

    /// <summary>当前是否运行在远程桌面会话里（RDP 会降级 DWM 材质）。</summary>
    public static bool IsRemoteSession() => GetSystemMetrics(SM_REMOTESESSION) != 0;
    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    private static bool TrySet(IntPtr hwnd, int attr, int value)
        => DwmSetWindowAttribute(hwnd, attr, ref value, sizeof(int)) == 0;

    /// <summary>Win11 22H2+ 才有效；更早系统静默失败。</summary>
    public static void UseDarkMode(IntPtr hwnd, bool dark) => TrySet(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, dark ? 1 : 0);

    /// <summary>无边框窗口也必须显式要求圆角，否则客户区是直角。</summary>
    public static void RoundCorners(IntPtr hwnd, bool small = false)
        => TrySet(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, small ? DWMWCP_ROUNDSMALL : DWMWCP_ROUND);

    /// <summary>默认给 0 表示交给系统；传 ARGB 可自定义描边色。</summary>
    public static void NoBorder(IntPtr hwnd) => TrySet(hwnd, DWMWA_BORDER_COLOR, unchecked((int)0xFFFFFFFE));

    /// <summary>Win11 22621+ 的系统背景材质（Mica / Acrylic / Tabbed）。</summary>
    public static void SetSystemBackdrop(IntPtr hwnd, SystemBackdropKind kind)
    {
        var value = kind switch
        {
            SystemBackdropKind.None => DWMSBT_NONE,
            SystemBackdropKind.Mica => DWMSBT_MAINWINDOW,
            SystemBackdropKind.Acrylic => DWMSBT_TRANSIENTWINDOW,
            SystemBackdropKind.Tabbed => DWMSBT_TABBEDWINDOW,
            _ => DWMSBT_AUTO,
        };
        TrySet(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, value);
    }

    private const uint WDA_EXCLUDEFROMCAPTURE = 0x00000011;

    [DllImport("user32.dll")]
    private static extern bool SetWindowDisplayAffinity(IntPtr hwnd, uint affinity);

    /// <summary>把窗口排除在截屏之外，这样实时抓屏拿到的是本窗口「下面」的画面（实时亚克力）。</summary>
    public static void ExcludeFromCapture(IntPtr hwnd)
    {
        try { SetWindowDisplayAffinity(hwnd, WDA_EXCLUDEFROMCAPTURE); }
        catch { }
    }
}

internal enum SystemBackdropKind
{
    Auto = 0,
    None = 1,
    Mica = 2,
    Acrylic = 3,
    Tabbed = 4,
}