using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml.Input;

namespace CatClawMusic.WinUI.Interop;

/// <summary>
/// 无系统标题栏时的拖拽：让系统进入它自己的移动循环（WM_NCLBUTTONDOWN + HTCAPTION）。
/// 好处是贴边布局、双击最大化、Win + 方向键这些系统行为全部保留，不用自己写一行动画。
/// </summary>
internal static class WindowDrag
{
    private const int WM_NCLBUTTONDOWN = 0x00A1;
    private const int HTCAPTION = 0x0002;

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    /// <summary>在可拖拽区域的 PointerPressed 里调用。</summary>
    public static void Begin(IntPtr hwnd, PointerRoutedEventArgs e)
    {
        // 触摸/笔交给系统手势；双击交给窗口过程处理最大化
        if (!e.GetCurrentPoint(null).Properties.IsLeftButtonPressed) return;

        SetForegroundWindow(hwnd);
        ReleaseCapture();
        SendMessage(hwnd, WM_NCLBUTTONDOWN, (IntPtr)HTCAPTION, IntPtr.Zero);
        e.Handled = true;
    }
}
