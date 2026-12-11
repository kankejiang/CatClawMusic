using System;
using System.IO;
using System.Runtime.InteropServices;

namespace CatClawMusic.WinUI.Interop;

/// <summary>
/// 启动时截一张桌面（在应用窗口出现之前），作为毛玻璃背景的素材。
/// 截不出来（比如远程会话没有桌面合成）就返回 null，由玻璃层退回壁纸/程序化背景。
/// </summary>
internal static class ScreenCapture
{
    private const int SM_CXSCREEN = 0;
    private const int SM_CYSCREEN = 1;

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    public static byte[]? CapturePng()
    {
        try
        {
            int width = GetSystemMetrics(SM_CXSCREEN);
            int height = GetSystemMetrics(SM_CYSCREEN);
            if (width <= 0 || height <= 0) return null;

            using var bitmap = new System.Drawing.Bitmap(width, height);
            using (var graphics = System.Drawing.Graphics.FromImage(bitmap))
            {
                graphics.CopyFromScreen(0, 0, 0, 0, new System.Drawing.Size(width, height));
            }

            using var stream = new MemoryStream();
            bitmap.Save(stream, System.Drawing.Imaging.ImageFormat.Png);
            return stream.ToArray();
        }
        catch
        {
            return null;
        }
    }
}
