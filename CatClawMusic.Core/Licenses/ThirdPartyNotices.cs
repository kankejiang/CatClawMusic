namespace CatClawMusic.Core.Licenses;

/// <summary>一条第三方依赖的许可信息（只放元数据，不放正文，避免把几十 KB 许可证文本塞进 Core）。</summary>
public sealed record ThirdPartyNotice(
    string Package,
    string Version,
    string License,
    string Url,
    bool Runtime = true);

/// <summary>
/// 直接依赖的第三方许可清单，对应 Android <c>lyrico/ui/ThirdPartyNotices.kt</c> +
/// <c>OpenSourceLicensesScreen</c>（Windows 此前没有许可页）。
///
/// 范围：只列各 <c>.csproj</c> 的**直接依赖**与已知许可标识；传递依赖（SQLitePCLRaw、Skia 等）
/// 请以 NuGet 页面为准。完整许可证文本不复制进 Core（体积大且易过期），许可页按
/// <see cref="Url"/> 打开上游即可。
/// </summary>
public static class ThirdPartyNotices
{
    public static IReadOnlyList<ThirdPartyNotice> All { get; } = new[]
    {
        new ThirdPartyNotice("Microsoft.WindowsAppSDK", "2.6.5", "MIT", "https://github.com/microsoft/WindowsAppSDK"),
        new ThirdPartyNotice("Microsoft.Graphics.Win2D", "1.4.0", "MIT", "https://github.com/microsoft/Win2D"),
        new ThirdPartyNotice("CommunityToolkit.Mvvm", "8.4.2", "MIT", "https://github.com/CommunityToolkit/dotnet"),
        new ThirdPartyNotice("Microsoft.Extensions.DependencyInjection", "10.0.11", "MIT", "https://github.com/dotnet/runtime"),
        new ThirdPartyNotice("Microsoft.Data.Sqlite", "9.0.9", "MIT", "https://github.com/dotnet/efcore"),
        new ThirdPartyNotice("NAudio", "3.3.0", "MIT", "https://github.com/naudio/NAudio"),
        new ThirdPartyNotice("TagLibSharp", "2.3.0", "LGPL-2.1-only", "https://github.com/mono/taglib-sharp"),
        new ThirdPartyNotice("xunit", "2.9.2", "Apache-2.0", "https://github.com/xunit/xunit", Runtime: false),
        new ThirdPartyNotice("xunit.runner.visualstudio", "2.8.2", "Apache-2.0", "https://github.com/xunit/visualstudio.xunit", Runtime: false),
        new ThirdPartyNotice("Microsoft.NET.Test.Sdk", "17.13.0", "MIT", "https://github.com/microsoft/vstest", Runtime: false),
    };

    /// <summary>随应用分发的依赖（排除仅测试用包，许可页应只展示这一部分）。</summary>
    public static IReadOnlyList<ThirdPartyNotice> Runtime { get; } =
        All.Where(notice => notice.Runtime).ToArray();

    /// <summary>按包名查许可标识（大小写不敏感）；未知返回空串。</summary>
    public static string LicenseOf(string? package) =>
        All.FirstOrDefault(notice =>
                notice.Package.Equals((package ?? "").Trim(), StringComparison.OrdinalIgnoreCase))
            ?.License ?? "";

    /// <summary>
    /// 纯文本清单（许可页/关于页直接显示；每条两行：<c>包 版本 — 许可</c> + 缩进 URL）。
    /// 顺序固定为 <see cref="All"/> 的顺序，便于快照测试。
    /// </summary>
    public static string FormatText()
    {
        var builder = new System.Text.StringBuilder(All.Count * 96);
        foreach (ThirdPartyNotice notice in All)
        {
            builder.Append(notice.Package).Append(' ').Append(notice.Version)
                .Append(" — ").Append(notice.License).AppendLine();
            builder.Append("  ").AppendLine(notice.Url);
        }
        return builder.ToString().TrimEnd();
    }
}
