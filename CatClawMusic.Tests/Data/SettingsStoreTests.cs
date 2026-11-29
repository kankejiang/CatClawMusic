using CatClawMusic.Core.Playback;
using CatClawMusic.Core.Settings;
using CatClawMusic.Data;
using CatClawMusic.Data.Settings;
using Xunit;

namespace CatClawMusic.Tests.Data;

public class SettingsStoreTests
{
    [Fact]
    public async Task RoundTripsTypedSettings()
    {
        string root = TestPaths.TempDirectory("settings");
        var paths = new AppPaths(root);
        var store = new JsonSettingsStore(paths);
        var settings = new AppSettings
        {
            ScanFolders = new[] { @"D:\Music", @"E:\无损" },
            Volume = 0.35f,
            PlayMode = PlayMode.SingleRepeat,
        };

        await store.SaveAsync(settings);
        var loaded = await store.LoadAsync();

        Assert.Equal(settings.ScanFolders, loaded.ScanFolders);
        Assert.Equal(0.35f, loaded.Volume);
        Assert.Equal(PlayMode.SingleRepeat, loaded.PlayMode);
        Assert.True(File.Exists(paths.SettingsPath));
    }

    [Fact]
    public async Task CorruptJsonFallsBackToDefaults()
    {
        string root = TestPaths.TempDirectory("settings2");
        var paths = new AppPaths(root);
        await File.WriteAllTextAsync(paths.SettingsPath, "{ not json");
        var loaded = await new JsonSettingsStore(paths).LoadAsync();
        Assert.Empty(loaded.ScanFolders);
        Assert.Equal(PlayMode.ListRepeat, loaded.PlayMode);
    }

    [Fact]
    public async Task MissingFileReturnsDefaults()
    {
        string root = TestPaths.TempDirectory("settings3");
        var loaded = await new JsonSettingsStore(new AppPaths(root)).LoadAsync();
        Assert.Equal(0.8f, loaded.Volume);
        Assert.Empty(loaded.ScanFolders);
    }
}
