using CatClawMusic.Core.Plugins;
using CatClawMusic.Data;
using CatClawMusic.Data.Plugins;
using Xunit;

namespace CatClawMusic.Tests.Data;

public class PluginManifestEditorDataTests
{
    private const string Manifest =
        """{"protocolVersion":2,"id":"demo","name":"Demo","version":"1.0.0","entrypoint":"demo.exe"}""";

    private static string TempRoot(string prefix)
    {
        string root = Path.Combine(
            Path.GetTempPath(), "CatClawMusicTests", prefix + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }

    [Fact]
    public async Task ReadAndSaveManifest_RoundTrips()
    {
        string root = TempRoot("plugin-manifest");
        try
        {
            var installer = new PluginInstaller(new AppPaths(root));
            string dir = Path.Combine(installer.PluginsRoot, "demo");
            Directory.CreateDirectory(dir);
            await File.WriteAllTextAsync(Path.Combine(dir, "plugin.json"), Manifest);

            Assert.NotNull(await installer.ReadManifestAsync("demo"));

            PluginManifestSaveResult saved = await installer.SaveManifestAsync(
                "demo", Manifest.Replace("Demo", "Demo2"));
            Assert.True(saved.Ok, saved.Error);

            string? text = await installer.ReadManifestAsync("demo");
            Assert.Contains("Demo2", text);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task SaveManifest_RejectsInvalidJsonAndIdMismatch()
    {
        string root = TempRoot("plugin-manifest-bad");
        try
        {
            var installer = new PluginInstaller(new AppPaths(root));
            Directory.CreateDirectory(Path.Combine(installer.PluginsRoot, "demo"));

            PluginManifestSaveResult broken = await installer.SaveManifestAsync("demo", "{ nope");
            Assert.False(broken.Ok);
            Assert.Contains("JSON", broken.Error);

            string otherId = Manifest.Replace("\"id\":\"demo\"", "\"id\":\"other\"");
            PluginManifestSaveResult mismatch = await installer.SaveManifestAsync("demo", otherId);
            Assert.False(mismatch.Ok);
            Assert.Contains("一致", mismatch.Error);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ReadManifest_ReturnsNullForUnknownPlugin()
    {
        string root = TempRoot("plugin-manifest-missing");
        try
        {
            var installer = new PluginInstaller(new AppPaths(root));
            Assert.Null(await installer.ReadManifestAsync("missing"));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
