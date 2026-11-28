using Microsoft.UI.Xaml;

namespace CatClawMusic.WinUI;

public partial class App : Application
{
    private Window? _window;

    public App()
    {
        InstallCrashLogger();
        InitializeComponent();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        _window = new MainWindow();
        _window.Activate();
    }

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
