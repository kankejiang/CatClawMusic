using System.Text.Json;
using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Settings;

namespace CatClawMusic.Data.Settings;

/// <summary>
/// 主窗口「上次关闭时的尺寸」落盘：<c>window-state.json</c>，和 settings.json 同目录。
///
/// 单独放一个小文件而不是塞进 AppSettings：窗口尺寸要在 ShellWindow 构造时同步读到
/// （异步读会先按默认尺寸显示再跳一下），关闭时也要同步写完（窗口关掉进程随时退出）。
/// 读失败/文件损坏一律当作「没有记录」，走首次启动的默认尺寸，不影响启动与关闭。
/// </summary>
public sealed class WindowStateStore(IAppPaths paths) : IWindowStateStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    private readonly object _gate = new();

    private string FilePath => Path.Combine(paths.DataDirectory, "window-state.json");

    public WindowPlacement? Load()
    {
        lock (_gate)
        {
            try
            {
                if (!File.Exists(FilePath)) return null;
                WindowPlacement? placement =
                    JsonSerializer.Deserialize<WindowPlacement>(File.ReadAllText(FilePath), Options);
                // 正常尺寸 + 是否最大化（只剩最大化标记也有效：首次就是最大化关闭的，
                // 下次启动先按默认尺寸算，再恢复最大化）。
                return placement is { } p && (p.HasSize || p.Maximized) ? p : null;
            }
            catch
            {
                return null;
            }
        }
    }

    public void Save(WindowPlacement placement)
    {
        lock (_gate)
        {
            Directory.CreateDirectory(paths.DataDirectory);
            string temp = FilePath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(placement, Options));
            File.Move(temp, FilePath, overwrite: true);
        }
    }
}
