using CatClawMusic.Core.Abstractions;

namespace CatClawMusic.Data;

/// <summary>
/// 应用数据目录。默认 %LOCALAPPDATA%\CatClawMusic；环境变量 CATCLAW_HOME 可覆盖（测试/便携模式）。
/// </summary>
public sealed class AppPaths : IAppPaths
{
    public AppPaths(string? root = null)
    {
        DataDirectory = root
            ?? Environment.GetEnvironmentVariable("CATCLAW_HOME")
            ?? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "CatClawMusic");
        // 受限环境（只读配置目录/沙箱）创建失败不致命：后续写入各自有失败兜底。
        try { Directory.CreateDirectory(DataDirectory); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        CoversDirectory = Path.Combine(DataDirectory, "covers");
        LogsDirectory = Path.Combine(DataDirectory, "logs");
        DatabasePath = Path.Combine(DataDirectory, "catclaw.db");
        SettingsPath = Path.Combine(DataDirectory, "settings.json");
    }

    public string DataDirectory { get; }
    public string DatabasePath { get; }
    public string CoversDirectory { get; }
    public string SettingsPath { get; }
    public string LogsDirectory { get; }
}
