using CatClawMusic.Core.Update;
using Xunit;

namespace CatClawMusic.Tests.Core;

/// <summary>
/// 检查更新的纯规则：三段版本比较（对齐 Android UpdateRules.kt）、GitHub release JSON 解析、
/// release notes 截断、win-x64 资产匹配。
/// </summary>
public sealed class UpdateRulesTests
{
    // ---------- 版本解析 ----------

    [Theory]
    [InlineData("1.8.13", new[] { 1, 8, 13 })]
    [InlineData("1.8", new[] { 1, 8, 0 })]
    [InlineData("1", new[] { 1, 0, 0 })]
    [InlineData("1.8.13.4", new[] { 1, 8, 13 })] // 第四段被忽略
    [InlineData(" 1 . 8 . 13 ", new[] { 1, 8, 13 })]
    [InlineData("1..13", new[] { 1, 0, 13 })] // 空段按 0
    [InlineData("1.8.abc", new[] { 1, 8, 0 })] // 非数字段按 0
    [InlineData("abc", new[] { 0, 0, 0 })]
    [InlineData("", new[] { 0, 0, 0 })]
    [InlineData(null, new[] { 0, 0, 0 })]
    [InlineData("01.008.13", new[] { 1, 8, 13 })]
    [InlineData("v1.8.13", new[] { 0, 8, 13 })] // v 由 StripTagPrefix 处理，parseVersion 不剥
    public void ParseVersionKeepsThreeSegmentsAndZerosGarbage(string? input, int[] expected) =>
        Assert.Equal(expected, UpdateRules.ParseVersion(input));

    // ---------- 版本比较 ----------

    [Theory]
    [InlineData("1.8.14", "1.8.13", 1)]
    [InlineData("1.9.0", "1.8.99", 1)]
    [InlineData("2.0.0", "1.99.99", 1)]
    [InlineData("1.8.13", "1.8.14", -1)]
    [InlineData("1.8.12", "1.8.13", -1)]
    [InlineData("1.8.13", "1.8.13", 0)]
    [InlineData("1.8", "1.8.0", 0)]
    [InlineData("1.8.13.4", "1.8.13", 0)] // 只比前三段：第四段不算更新
    [InlineData("1.8.13", "1.8.13.9", 0)]
    [InlineData("abc", "0.0.0", 0)] // 脏数据不抛、也不判成有更新
    [InlineData(null, "0.0.0", 0)]
    [InlineData(null, "1.0.0", -1)]
    public void CompareVersionOnlyUsesFirstThreeSegments(string? a, string? b, int expected) =>
        Assert.Equal(expected, UpdateRules.CompareVersion(a, b));

    [Fact]
    public void CompareVersionAfterStrippingTagPrefix()
    {
        Assert.Equal(1, UpdateRules.CompareVersion(
            UpdateRules.StripTagPrefix("v1.8.14"), "1.8.13"));
        Assert.Equal(0, UpdateRules.CompareVersion(
            UpdateRules.StripTagPrefix("v1.8.13"), "1.8.13"));
    }

    // ---------- tag 前缀 ----------

    [Theory]
    [InlineData("v1.8.13", "1.8.13")]
    [InlineData(" v1.8.13 ", "1.8.13")]
    [InlineData("1.8.13", "1.8.13")]
    [InlineData("V1.8.13", "V1.8.13")] // 与 Android removePrefix("v") 一致：大小写敏感
    [InlineData("v", "")]
    [InlineData(null, "")]
    public void StripTagPrefixRemovesLowercaseV(string? tag, string expected) =>
        Assert.Equal(expected, UpdateRules.StripTagPrefix(tag));

    // ---------- latestVersionFrom（Android 语义） ----------

    [Fact]
    public void LatestVersionFromHandlesAndroidCases()
    {
        Assert.Equal("1.8.13", UpdateRules.LatestVersionFrom("""{"tag_name":"v1.8.13"}"""));
        Assert.Equal("1.8.13", UpdateRules.LatestVersionFrom("""{"tag_name":"1.8.13","name":"x"}"""));
        Assert.Equal("1.8.13", UpdateRules.LatestVersionFrom("""{"tag_name":" v1.8.13 "}"""));

        Assert.Null(UpdateRules.LatestVersionFrom("""{"message":"Not Found"}"""));
        Assert.Null(UpdateRules.LatestVersionFrom("""{"tag_name":""}"""));
        Assert.Null(UpdateRules.LatestVersionFrom("""{"tag_name":"v"}"""));
        Assert.Null(UpdateRules.LatestVersionFrom("""{"tag_name":123}"""));
        Assert.Null(UpdateRules.LatestVersionFrom("not json at all"));
        Assert.Null(UpdateRules.LatestVersionFrom(null));
    }

    // ---------- release JSON 解析 ----------

    private const string FullReleaseJson = """
        {
          "tag_name": "v1.9.0",
          "name": "猫爪音乐 1.9.0",
          "body": "## 更新内容\n- 修复若干问题",
          "html_url": "https://github.com/kankejiang/CatClawMusic/releases/tag/v1.9.0",
          "published_at": "2026-11-30T01:02:03Z",
          "assets": [
            {"name":"CatClawMusic-win-x64.zip","browser_download_url":"https://x/win-x64.zip","size":12345678},
            {"name":"CatClawMusic-win-arm64.zip","browser_download_url":"https://x/arm64.zip","size":12000000},
            {"name":"CatClawMusic-linux-x64.tar.gz","browser_download_url":"https://x/linux.tar.gz","size":1}
          ]
        }
        """;

    [Fact]
    public void ParseReleaseMapsAllFields()
    {
        ReleaseInfo? release = UpdateRules.ParseRelease(FullReleaseJson);

        Assert.NotNull(release);
        Assert.Equal("v1.9.0", release!.TagName);
        Assert.Equal("1.9.0", release.Version);
        Assert.Equal("猫爪音乐 1.9.0", release.Name);
        Assert.Contains("修复若干问题", release.Body);
        Assert.Equal("https://github.com/kankejiang/CatClawMusic/releases/tag/v1.9.0", release.HtmlUrl);
        Assert.Equal(new DateTimeOffset(2026, 11, 30, 1, 2, 3, TimeSpan.Zero), release.PublishedAt);
        Assert.Equal(3, release.Assets.Count);
        Assert.Equal("CatClawMusic-win-x64.zip", release.Assets[0].Name);
        Assert.Equal("https://x/win-x64.zip", release.Assets[0].Url);
        Assert.Equal(12_345_678, release.Assets[0].SizeBytes);
    }

    [Fact]
    public void ParseReleaseToleratesMissingOptionalFields()
    {
        ReleaseInfo? release = UpdateRules.ParseRelease("""{"tag_name":"1.8.13"}""");

        Assert.NotNull(release);
        Assert.Equal("1.8.13", release!.Version);
        Assert.Equal("", release.Name);
        Assert.Equal("", release.Body);
        Assert.Equal("", release.HtmlUrl);
        Assert.Null(release.PublishedAt);
        Assert.Empty(release.Assets);
    }

    [Fact]
    public void ParseReleaseSkipsBrokenAssetsAndBadSizes()
    {
        ReleaseInfo? release = UpdateRules.ParseRelease("""
            {"tag_name":"1.0.0","assets":[
              {"name":"no-url.zip"},
              {"browser_download_url":"https://x/no-name.zip"},
              {"name":"bad-size.zip","browser_download_url":"https://x/a","size":"123"},
              {"name":"negative.zip","browser_download_url":"https://x/b","size":-5},
              "不是对象"
            ]}
            """);

        Assert.NotNull(release);
        // 只有 name 与 url 都齐全的资产保留；坏 size 归 0
        Assert.Equal(new[] { "bad-size.zip", "negative.zip" },
            release!.Assets.Select(asset => asset.Name));
        Assert.All(release.Assets, asset => Assert.Equal(0, asset.SizeBytes));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("")]
    [InlineData(null)]
    public void ParseReleaseReturnsNullForNonObject(string? json) =>
        Assert.Null(UpdateRules.ParseRelease(json));

    // ---------- release notes 截断 ----------

    [Fact]
    public void TruncateReleaseNotesKeepsShortTextAndCapsLongText()
    {
        Assert.Equal("简短说明", UpdateRules.TruncateReleaseNotes("简短说明"));
        Assert.Equal("", UpdateRules.TruncateReleaseNotes(null));

        string longNotes = new string('说', UpdateRules.MaxReleaseNotesChars + 500);
        string truncated = UpdateRules.TruncateReleaseNotes(longNotes);

        Assert.StartsWith(new string('说', UpdateRules.MaxReleaseNotesChars), truncated);
        Assert.EndsWith(UpdateRules.TruncatedMarker, truncated);
        Assert.Equal(
            UpdateRules.MaxReleaseNotesChars + UpdateRules.TruncatedMarker.Length,
            truncated.Length);
    }

    // ---------- win-x64 资产匹配 ----------

    private static ReleaseAssetInfo Asset(string name, long size = 1_000) =>
        new(name, "https://x/" + name, size);

    [Fact]
    public void MatchWindowsAssetPrefersX64ZipOverInstaller()
    {
        ReleaseAssetInfo? match = UpdateRules.MatchWindowsAsset(new[]
        {
            Asset("CatClawMusic-win-x64-setup.exe"),
            Asset("CatClawMusic-win-x64.zip"),
            Asset("CatClawMusic-win-arm64.zip"),
            Asset("CatClawMusic-linux-x64.tar.gz"),
        });

        Assert.NotNull(match);
        Assert.Equal("CatClawMusic-win-x64.zip", match!.Name);
    }

    [Fact]
    public void MatchWindowsAssetUsesInstallerWhenNoZip()
    {
        ReleaseAssetInfo? match = UpdateRules.MatchWindowsAsset(new[]
        {
            Asset("CatClawMusic-windows-x64-installer.exe"),
        });
        Assert.Equal("CatClawMusic-windows-x64-installer.exe", match!.Name);
    }

    [Fact]
    public void MatchWindowsAssetFallsBackToGenericWindowsZip()
    {
        ReleaseAssetInfo? match = UpdateRules.MatchWindowsAsset(new[]
        {
            Asset("CatClawMusic-Windows.zip"),
            Asset("CatClawMusic-macOS.zip"),
        });
        Assert.Equal("CatClawMusic-Windows.zip", match!.Name);
    }

    [Fact]
    public void MatchWindowsAssetFallsBackToSetupExe()
    {
        ReleaseAssetInfo? match = UpdateRules.MatchWindowsAsset(new[]
        {
            Asset("CatClawMusic-win-setup.exe"),
        });
        Assert.Equal("CatClawMusic-win-setup.exe", match!.Name);
    }

    [Fact]
    public void MatchWindowsAssetSupportsUnderscoreVariant()
    {
        ReleaseAssetInfo? match = UpdateRules.MatchWindowsAsset(new[] { Asset("app-win_x64.zip") });
        Assert.Equal("app-win_x64.zip", match!.Name);
    }

    [Fact]
    public void MatchWindowsAssetReturnsNullWhenOnlyOtherPlatforms()
    {
        Assert.Null(UpdateRules.MatchWindowsAsset(new[]
        {
            Asset("CatClawMusic-win-arm64.zip"),
            Asset("CatClawMusic-linux-x64.tar.gz"),
            Asset("CatClawMusic-macos.zip"),
            Asset("CatClawMusic-release.apk"),
        }));
        Assert.Null(UpdateRules.MatchWindowsAsset(null));
        Assert.Null(UpdateRules.MatchWindowsAsset(Array.Empty<ReleaseAssetInfo>()));
    }
}
