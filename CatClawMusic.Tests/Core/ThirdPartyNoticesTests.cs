using CatClawMusic.Core.Licenses;
using Xunit;

namespace CatClawMusic.Tests.Core;

/// <summary>第三方许可清单：直接依赖覆盖、运行时过滤、许可标识与纯文本格式。</summary>
public sealed class ThirdPartyNoticesTests
{
    [Fact]
    public void AllDirectDependenciesAreListed()
    {
        string[] expected =
        {
            "Microsoft.WindowsAppSDK", "Microsoft.Graphics.Win2D", "CommunityToolkit.Mvvm",
            "Microsoft.Extensions.DependencyInjection", "Microsoft.Data.Sqlite", "NAudio",
            "TagLibSharp", "xunit", "xunit.runner.visualstudio", "Microsoft.NET.Test.Sdk",
        };
        Assert.Equal(expected, ThirdPartyNotices.All.Select(notice => notice.Package));

        // TagLibSharp 是 LGPL，必须准确（其它 MIT/Apache 也钉住防手滑）
        Assert.Equal("LGPL-2.1-only", ThirdPartyNotices.LicenseOf("taglibsharp"));
        Assert.Equal("MIT", ThirdPartyNotices.LicenseOf("NAudio"));
        Assert.Equal("Apache-2.0", ThirdPartyNotices.LicenseOf("XUNIT"));
        Assert.Equal("", ThirdPartyNotices.LicenseOf("not-a-package"));
        Assert.Equal("", ThirdPartyNotices.LicenseOf(null));
    }

    [Fact]
    public void RuntimeExcludesTestOnlyPackages()
    {
        Assert.Equal(7, ThirdPartyNotices.Runtime.Count);
        Assert.DoesNotContain(ThirdPartyNotices.Runtime, notice => notice.Package == "xunit");
        Assert.DoesNotContain(ThirdPartyNotices.Runtime, notice => notice.Package == "Microsoft.NET.Test.Sdk");
        Assert.All(ThirdPartyNotices.Runtime, notice => Assert.True(notice.Runtime));
    }

    [Fact]
    public void FormatTextListsEveryPackageWithVersionLicenseAndUrl()
    {
        string text = ThirdPartyNotices.FormatText();
        string[] lines = text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);

        Assert.Equal(ThirdPartyNotices.All.Count * 2, lines.Length);
        Assert.Contains("TagLibSharp 2.3.0 — LGPL-2.1-only", text);
        Assert.Contains("  https://github.com/mono/taglib-sharp", text);
        Assert.Equal("Microsoft.WindowsAppSDK 2.6.5 — MIT", lines[0]);
    }
}
