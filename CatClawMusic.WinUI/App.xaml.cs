using CatClawMusic.Core.Abstractions;
using CatClawMusic.WinUI.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;

namespace CatClawMusic.WinUI;

public partial class App : Application
{
    public static IServiceProvider Services { get; private set; } = null!;
    public static Window? MainWindow { get; private set; }

    public App()
    {
        InstallCrashLogger();
        InitializeComponent();
        Services = CompositionRoot.Build();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        // 先截一张还没有本应用窗口的桌面，作为毛玻璃背景的素材
        Effects.SkiaGlassLayer.CapturedBackground = Interop.ScreenCapture.CapturePng();
        var window = new Views.ShellWindow();
        MainWindow = window;
        window.Activate();
        AttachSystemMediaControls(window);
        AttachPlaybackQueueRestore(window);
        _ = RestoreDesktopLyricsAsync();
        StartNetworkSyncScheduler();
    }

    /// <summary>
    /// 接入系统媒体控制（任务栏媒体弹窗/媒体键）。
    /// 必须在窗口 Activate 之后：SMTC 要主窗口 HWND；失败只静默降级，不影响启动与播放。
    /// </summary>
    private static void AttachSystemMediaControls(Window window)
    {
        try
        {
            ISystemMediaControlsService? controls = GetService<ISystemMediaControlsService>();
            controls.Start(window);
            window.Closed += (_, _) =>
            {
                try
                {
                    controls.Dispose();
                }
                catch
                {
                    // 退出路径不因 SMTC 清理失败而中断。
                }
            };
        }
        catch
        {
            // SMTC 不可用（旧系统/无媒体会话）时保持无系统媒体条，播放照常。
        }
    }

    /// <summary>
    /// 播放队列恢复接线：启动时恢复上次队列（暂停态），队列/模式变化由服务自动落盘，退出前强制 Flush。
    /// 快照不存在/损坏/落盘失败都只静默降级，不影响播放与启动。
    /// </summary>
    private static void AttachPlaybackQueueRestore(Window window)
    {
        try
        {
            IPlaybackQueueRestoreService restore = GetService<IPlaybackQueueRestoreService>();
            restore.Start();
            window.Closed += (_, _) =>
            {
                try
                {
                    // 退出前必须落盘：同步等 Flush（服务内部全 ConfigureAwait(false)，2s 超时兜底不卡退出）。
                    restore.FlushAsync().Wait(TimeSpan.FromSeconds(2));
                }
                catch
                {
                    // 退出路径不因落盘失败中断。
                }
                finally
                {
                    restore.Dispose();
                }
            };
        }
        catch
        {
            // 队列恢复不可用时保持旧行为：每次启动从空队列开始。
        }
    }

    private static async Task RestoreDesktopLyricsAsync()
    {
        try
        {
            var settings = await GetService<ISettingsStore>().LoadAsync().ConfigureAwait(true);
            GetService<IDesktopLyricsService>().SetEnabled(settings.DesktopLyricsEnabled);
        }
        catch
        {
            // 桌面歌词恢复失败不应阻止主窗口启动。
        }
    }

    /// <summary>启动 CatClaw Server 自动同步调度；未配置服务器或未开启时每轮检查会直接跳过。</summary>
    private static void StartNetworkSyncScheduler()
    {
        try
        {
            GetService<NetworkSyncScheduler>().Start();
        }
        catch
        {
            // 调度器启动失败不影响主窗口。
        }
    }

    public static T GetService<T>() where T : notnull => Services.GetRequiredService<T>();

    /// <summary>
    /// 托管异常穿过 XAML / WinRT 边界后会变成 stowed exception（0xc000027b）直接终止进程，
    /// 事件日志里只剩一堆无用信息。这里在进程死掉之前把真实异常写进 %TEMP%\CatClawMusic\last-crash.log。
    /// </summary>
    private void InstallCrashLogger()
    {
        void Log(Exception ex, string source)
            => File.WriteAllText(CrashLogPath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{source}]\n{ex}\n");

        UnhandledException += (_, e) => Log(e.Exception, "XAML UnhandledException");
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception ex) Log(ex, "AppDomain");
        };
        TaskScheduler.UnobservedTaskException += (_, e) => Log(e.Exception, "UnobservedTask");
    }

    public static string CrashLogPath
        => Path.Combine(Path.GetTempPath(), "CatClawMusic", "last-crash.log");

    /// <summary>逐步骤追踪。定位原生崩溃时，最后一行就是死点。</summary>
    public static void Trace(string step)
    {
        try
        {
            File.AppendAllText(Path.Combine(Path.GetDirectoryName(CrashLogPath)!, "trace.log"),
                $"{DateTime.Now:HH:mm:ss.fff} {step}\n");
        }
        catch { /* 追踪失败不致命 */ }
    }
}
