using CatClawMusic.Core.Settings;
using CatClawMusic.Data;
using CatClawMusic.Data.Settings;
using Xunit;

namespace CatClawMusic.Tests.Data;

public class WindowStateStoreTests
{
    private static WindowStateStore NewStore(out string dataDirectory)
    {
        dataDirectory = TestPaths.TempDirectory("window-state");
        return new WindowStateStore(new AppPaths(dataDirectory));
    }

    [Fact]
    public void MissingFileMeansNoSavedPlacement()
    {
        WindowStateStore store = NewStore(out _);

        Assert.Null(store.Load());
    }

    [Fact]
    public void SaveThenLoadRoundTripsSize()
    {
        WindowStateStore store = NewStore(out string dir);
        store.Save(new WindowPlacement(1234, 777));

        WindowPlacement? loaded = store.Load();

        Assert.NotNull(loaded);
        Assert.Equal(1234, loaded!.Width);
        Assert.Equal(777, loaded.Height);
        Assert.False(loaded.Maximized);
        Assert.True(File.Exists(Path.Combine(dir, "window-state.json")));
    }

    [Fact]
    public void SaveOverwritesPreviousPlacement()
    {
        WindowStateStore store = NewStore(out _);
        store.Save(new WindowPlacement(1000, 700));
        store.Save(new WindowPlacement(1400, 900, Maximized: true));

        Assert.Equal(new WindowPlacement(1400, 900, Maximized: true), store.Load());
    }

    [Fact]
    public void CorruptOrEmptyFileIsIgnored()
    {
        WindowStateStore store = NewStore(out string dir);
        string file = Path.Combine(dir, "window-state.json");

        File.WriteAllText(file, "{not-json");
        Assert.Null(store.Load());

        File.WriteAllText(file, """{"Width":0,"Height":0}""");
        Assert.Null(store.Load());
    }

    [Fact]
    public void ZeroSizeWithMaximizedStillLoads()
    {
        // 首次启动就是最大化关闭的：没有正常尺寸，只有最大化标记；下次启动要能恢复最大化。
        WindowStateStore store = NewStore(out _);
        store.Save(new WindowPlacement(0, 0, Maximized: true));

        WindowPlacement? loaded = store.Load();

        Assert.NotNull(loaded);
        Assert.False(loaded!.HasSize);
        Assert.True(loaded.Maximized);
    }
}
