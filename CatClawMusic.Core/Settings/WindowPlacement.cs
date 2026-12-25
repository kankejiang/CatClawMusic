using System.Text.Json.Serialization;

namespace CatClawMusic.Core.Settings;

/// <summary>
/// 主窗口上次关闭时的尺寸（物理像素）与是否最大化。
///
/// 只记尺寸不记位置：启动时按当前显示器工作区居中摆放，换了显示器/分辨率也不会跑到屏幕外。
/// <see cref="Width"/>/<see cref="Height"/> 为 0 表示还没量到正常窗口尺寸（例如首次就是最大化关闭的），
/// 下次启动先按默认尺寸算，再恢复最大化。
/// </summary>
public sealed record WindowPlacement(int Width, int Height, bool Maximized = false)
{
    [JsonIgnore]
    public bool HasSize => Width > 0 && Height > 0;
}
