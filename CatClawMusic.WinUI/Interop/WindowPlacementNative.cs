using System.Runtime.InteropServices;

namespace CatClawMusic.WinUI.Interop;

/// <summary>
/// Win32 窗口位置查询。窗口最小化/最大化时 <c>AppWindow.Size</c> 不是用户调好的「正常尺寸」，
/// 这里用 <c>GetWindowPlacement</c> 的 <c>rcNormalPosition</c> 拿到恢复后的窗口矩形。
/// </summary>
internal static class WindowPlacementNative
{
    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WINDOWPLACEMENT
    {
        public int Length;
        public int Flags;
        public int ShowCmd;
        public POINT PtMinPosition;
        public POINT PtMaxPosition;
        public RECT RcNormalPosition;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetWindowPlacement(IntPtr hWnd, ref WINDOWPLACEMENT placement);

    /// <summary>窗口处于正常状态时的宽高（物理像素，含边框）；查不到返回 null。</summary>
    public static (int Width, int Height)? GetNormalSize(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return null;
        var placement = new WINDOWPLACEMENT { Length = Marshal.SizeOf<WINDOWPLACEMENT>() };
        if (!GetWindowPlacement(hwnd, ref placement)) return null;
        int width = placement.RcNormalPosition.Right - placement.RcNormalPosition.Left;
        int height = placement.RcNormalPosition.Bottom - placement.RcNormalPosition.Top;
        return width > 0 && height > 0 ? (width, height) : null;
    }
}
