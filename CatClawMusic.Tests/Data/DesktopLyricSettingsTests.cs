using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Lyrics;
using CatClawMusic.Core.Settings;
using CatClawMusic.Data.Lyrics;
using CatClawMusic.Data.Settings;
using Xunit;

namespace CatClawMusic.Tests.Data;

/// <summary>
/// 桌面歌词设置持久化：默认值、往返、Normalize 钳位口径、坏配置回退、
/// 保存不覆盖其它 AppSettings 字段（尤其是旧 DesktopLyricsOpacity 语义保留）、Changed/Reset。
/// </summary>
public sealed class DesktopLyricSettingsTests
{
    private static DesktopLyricSettingsStore Store(TestDatabase test)
        => new(new JsonSettingsStore(test.Paths));

    private static JsonSettingsStore Json(TestDatabase test) => new(test.Paths);

    [Fact]
    public async Task DefaultsMatchAndroidAndLegacyFontSizeStays30()
    {
        using var test = new TestDatabase();

        DesktopLyricSettings settings = await Store(test).GetAsync();

        Assert.False(settings.Enabled);
        Assert.True(settings.Topmost);
        // 旧 AppSettings 默认字号 30 在 Core 的合法范围 14..32 内 → Normalize 后仍是 30（不是越界）。
        Assert.Equal(30, settings.FontSize, 6);
        Assert.Equal(DesktopLyricSettings.DefaultTextColor, settings.TextColor);
        Assert.Equal(DesktopLyricSettings.DefaultHighlightColor, settings.HighlightColor);
        Assert.Equal(DesktopLyricSettings.DefaultBackgroundOpacity, settings.BackgroundOpacity, 6);
        Assert.Equal(DesktopLyricSettings.DefaultPosYRatio, settings.PosYRatio, 6);
        Assert.False(settings.Locked);
        Assert.Equal(DesktopLyricLineMode.DoubleLine, settings.LineMode);
    }

    [Fact]
    public async Task SaveAndReloadRoundTripsAllFields()
    {
        using var test = new TestDatabase();
        var json = Json(test);
        // 先塞入“其它设置”，验证保存只改桌面歌词字段
        await json.SaveAsync(new AppSettings
        {
            Volume = 0.5f,
            Theme = "Light",
            AiModel = "keep-me",
            DesktopLyricsOpacity = 0.5,
        });
        var store = Store(test);
        var custom = new DesktopLyricSettings
        {
            Enabled = true,
            Topmost = false,
            FontSize = 28,
            TextColor = "#FF26C6DA",
            HighlightColor = "#FFFF7043",
            BackgroundOpacity = 0.55,
            PosYRatio = 0.42,
            Locked = true,
            LineMode = DesktopLyricLineMode.SingleLine,
        };

        await store.SaveAsync(custom);
        DesktopLyricSettings loaded = await Store(test).GetAsync();

        Assert.Equal(custom, loaded);
        Assert.Equal(28, loaded.FontSize, 6);
        Assert.Equal(DesktopLyricLineMode.SingleLine, loaded.LineMode);

        AppSettings app = await json.LoadAsync();
        Assert.Equal(0.5f, app.Volume, 6);
        Assert.Equal("Light", app.Theme);
        Assert.Equal("keep-me", app.AiModel);
        // 旧“窗口整体不透明度”语义保留，不被新的黑底透明度覆盖。
        Assert.Equal(0.5, app.DesktopLyricsOpacity, 6);
        Assert.Equal(0.55, app.DesktopLyricsBackgroundOpacity, 6);
        Assert.True(app.DesktopLyricsLocked);
        Assert.Equal((int)DesktopLyricLineMode.SingleLine, app.DesktopLyricsLineMode);
    }

    [Fact]
    public async Task OutOfRangeValuesAreClampedOnRead()
    {
        using var test = new TestDatabase();
        await Json(test).SaveAsync(new AppSettings
        {
            DesktopLyricsFontSize = 40,
            DesktopLyricsBackgroundOpacity = 2,
            DesktopLyricsPosYRatio = 0,
            DesktopLyricsTextColor = "not-a-color",
            DesktopLyricsHighlightColor = "",
            DesktopLyricsLineMode = 99,
        });

        DesktopLyricSettings settings = await Store(test).GetAsync();

        Assert.Equal(DesktopLyricSettings.MaxFontSize, settings.FontSize, 6); // 40 → 32
        Assert.Equal(1, settings.BackgroundOpacity, 6); // 2 → 1
        Assert.Equal(DesktopLyricSettings.MinPosYRatio, settings.PosYRatio, 6); // 0 → 0.1
        Assert.Equal(DesktopLyricSettings.DefaultTextColor, settings.TextColor);
        Assert.Equal(DesktopLyricSettings.DefaultHighlightColor, settings.HighlightColor);
        Assert.Equal(DesktopLyricLineMode.DoubleLine, settings.LineMode); // 未知枚举 → 双行

        await Json(test).SaveAsync(new AppSettings
        {
            DesktopLyricsFontSize = 10,
            DesktopLyricsPosYRatio = 1.5,
        });
        DesktopLyricSettings second = await Store(test).GetAsync();
        // 新 store 不共享缓存，读到的是新的 AppSettings
        Assert.Equal(DesktopLyricSettings.MinFontSize, second.FontSize, 6); // 10 → 14
        Assert.Equal(DesktopLyricSettings.MaxPosYRatio, second.PosYRatio, 6); // 1.5 → 0.95
    }

    [Fact]
    public async Task SaveNormalizesBeforePersisting()
    {
        using var test = new TestDatabase();
        var store = Store(test);
        var wild = new DesktopLyricSettings
        {
            FontSize = 99,
            BackgroundOpacity = -3,
            PosYRatio = 2,
            TextColor = "bogus",
            HighlightColor = "#RRGGBB",
            LineMode = (DesktopLyricLineMode)42,
        };

        await store.SaveAsync(wild);

        AppSettings app = await Json(test).LoadAsync();
        Assert.Equal(DesktopLyricSettings.MaxFontSize, app.DesktopLyricsFontSize, 6);
        Assert.Equal(0, app.DesktopLyricsBackgroundOpacity, 6);
        Assert.Equal(DesktopLyricSettings.MaxPosYRatio, app.DesktopLyricsPosYRatio, 6);
        Assert.Equal(DesktopLyricSettings.NormalizeColor(wild.TextColor), app.DesktopLyricsTextColor);
        Assert.Equal(DesktopLyricSettings.DefaultHighlightColor, app.DesktopLyricsHighlightColor);
        Assert.Equal((int)DesktopLyricLineMode.DoubleLine, app.DesktopLyricsLineMode);
    }

    [Fact]
    public async Task CorruptJsonFallsBackToDefaults()
    {
        using var test = new TestDatabase();
        Directory.CreateDirectory(Path.GetDirectoryName(test.Paths.SettingsPath)!);
        await File.WriteAllTextAsync(test.Paths.SettingsPath, "{ not valid json");

        DesktopLyricSettings settings = await Store(test).GetAsync();

        // JsonSettingsStore 坏 JSON → new AppSettings()，映射后仍是旧默认字号 30 + Core 默认颜色/位置。
        Assert.Equal(30, settings.FontSize, 6);
        Assert.Equal(DesktopLyricSettings.DefaultTextColor, settings.TextColor);
        Assert.False(settings.Enabled);
        Assert.Equal(DesktopLyricLineMode.DoubleLine, settings.LineMode);
    }

    [Fact]
    public async Task SaveAndResetPreserveOtherAppSettingsFields()
    {
        using var test = new TestDatabase();
        var json = Json(test);
        await json.SaveAsync(new AppSettings
        {
            Volume = 0.42f,
            DownloadConcurrency = 4,
            DesktopLyricsOpacity = 0.66,
        });
        var store = Store(test);
        int changed = 0;
        DesktopLyricSettings? notified = null;
        store.Changed += (_, settings) =>
        {
            changed++;
            notified = settings;
        };

        await store.SaveAsync(new DesktopLyricSettings { Enabled = true, FontSize = 26, Locked = true });
        Assert.Equal(1, changed);
        Assert.NotNull(notified);
        Assert.True(notified!.Enabled);

        await store.ResetAsync();

        Assert.Equal(2, changed);
        DesktopLyricSettings reset = await Store(test).GetAsync();
        Assert.False(reset.Enabled);
        Assert.True(reset.Topmost);
        Assert.Equal(30, reset.FontSize, 6); // 重置回 AppSettings 默认（旧字号 30）
        Assert.False(reset.Locked);
        Assert.Equal(DesktopLyricSettings.DefaultTextColor, reset.TextColor);
        Assert.Equal(DesktopLyricSettings.DefaultBackgroundOpacity, reset.BackgroundOpacity, 6);

        AppSettings app = await json.LoadAsync();
        Assert.Equal(0.42f, app.Volume, 6);
        Assert.Equal(4, app.DownloadConcurrency);
        Assert.Equal(0.66, app.DesktopLyricsOpacity, 6); // 旧字段不受 Reset 影响
        Assert.False(app.DesktopLyricsLocked);
    }

    [Fact]
    public async Task NullOrMissingColorFieldsFallBackToDefaults()
    {
        using var test = new TestDatabase();
        Directory.CreateDirectory(Path.GetDirectoryName(test.Paths.SettingsPath)!);
        await File.WriteAllTextAsync(test.Paths.SettingsPath, """
            {"DesktopLyricsTextColor":null,"DesktopLyricsHighlightColor":null,
             "DesktopLyricsFontSize":0,"DesktopLyricsBackgroundOpacity":0.3}
            """);

        DesktopLyricSettings settings = await Store(test).GetAsync();

        Assert.Equal(DesktopLyricSettings.DefaultTextColor, settings.TextColor);
        Assert.Equal(DesktopLyricSettings.DefaultHighlightColor, settings.HighlightColor);
        Assert.Equal(DesktopLyricSettings.MinFontSize, settings.FontSize, 6); // 0 → 14（0 不是 NaN）
    }
}
