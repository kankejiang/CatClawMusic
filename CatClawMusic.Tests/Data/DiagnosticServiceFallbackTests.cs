using CatClawMusic.Core.Abstractions;
using CatClawMusic.Data;
using CatClawMusic.Data.Diagnostics;
using Xunit;

namespace CatClawMusic.Tests.Data;

public class DiagnosticServiceFallbackTests
{
    private sealed class FakePaths : IAppPaths
    {
        public FakePaths(string dataDirectory) => DataDirectory = dataDirectory;
        public string DataDirectory { get; }
        public string DatabasePath => Path.Combine(DataDirectory, "catclaw.db");
        public string CoversDirectory => Path.Combine(DataDirectory, "covers");
        public string SettingsPath => Path.Combine(DataDirectory, "settings.json");
        public string LogsDirectory => Path.Combine(DataDirectory, "logs");
    }

    [Fact]
    public void FallsBackToTempDirectory_WhenDataDirectoryIsUnusable()
    {
        string root = TestPaths.TempDirectory("diagnostic-fallback");
        string blocked = Path.Combine(root, "not-a-directory");
        File.WriteAllText(blocked, "blocked");

        var service = new DiagnosticService(new FakePaths(blocked));

        Assert.StartsWith(Path.GetTempPath(), service.LogDirectory, StringComparison.OrdinalIgnoreCase);
        Assert.True(Directory.Exists(service.LogDirectory));
    }

    [Fact]
    public void AppPaths_DoesNotThrow_WhenRootIsAFile()
    {
        string root = TestPaths.TempDirectory("apppaths-file");
        string blocked = Path.Combine(root, "root-as-file");
        File.WriteAllText(blocked, "x");

        var paths = new AppPaths(blocked);

        Assert.Equal(blocked, paths.DataDirectory);
    }

    [Fact]
    public void WritesToFallbackDirectory_AreSafe()
    {
        string root = TestPaths.TempDirectory("diagnostic-write");
        string blocked = Path.Combine(root, "blocked-dir");
        File.WriteAllText(blocked, "x");

        var service = new DiagnosticService(new FakePaths(blocked));
        service.Log(CatClawMusic.Core.Diagnostics.DiagnosticLevel.Info, "test", "hello");

        Assert.NotEmpty(service.RecentLines());
    }
}
