namespace CatClawMusic.Core.Abstractions;

/// <summary>
/// 检查更新的三态结果。**Unreachable 专指「没问到」**，必须与「问到了但没有更新」区分开：
/// 把断网说成「已是最新版本」，用户就会停止找更新（Android 注释里点名的坑）。
/// </summary>
public enum UpdateStatus
{
    /// <summary>有更高版本。</summary>
    Available,

    /// <summary>请求成功且已是最新。</summary>
    UpToDate,

    /// <summary>无法判断（网络失败 / 非 2xx / 坏 JSON / 超时）。</summary>
    Unreachable,
}

/// <summary>一条 release 资产（GitHub <c>assets[]</c>）。</summary>
public sealed record UpdateAsset(string Name, string Url, long SizeBytes)
{
    /// <summary>是否 zip 资产（桌面端分发包一般是 zip）。</summary>
    public bool IsZip => Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);

    /// <summary>人类可读大小，界面直接用（0 表示未知）。</summary>
    public string SizeText => SizeBytes <= 0
        ? ""
        : SizeBytes >= 1_048_576
            ? $"{SizeBytes / 1_048_576.0:0.0} MB"
            : SizeBytes >= 1024
                ? $"{SizeBytes / 1024.0:0.0} KB"
                : $"{SizeBytes} B";
}

/// <summary>
/// 一次「检查更新」的完整结果：三态 + 当前/最新版本 + release 元信息 + 本平台资产。
/// 界面只需要读这一个对象，「关于」页/提示条不必再拼装字段。
/// </summary>
public sealed record UpdateCheckResult
{
    public UpdateStatus Status { get; init; } = UpdateStatus.Unreachable;

    /// <summary>有更新（等价于 <c>Status == Available</c>），界面绑定用。</summary>
    public bool HasUpdate => Status == UpdateStatus.Available;

    /// <summary>本机版本（三段式，如 <c>1.8.13</c>）。</summary>
    public string CurrentVersion { get; init; } = "0.0.0";

    /// <summary>GitHub latest release 的版本（已剥掉 tag 的 <c>v</c> 前缀）；Unreachable 时为空串。</summary>
    public string LatestVersion { get; init; } = "";

    /// <summary>release 标题（<c>name</c>），可能为空。</summary>
    public string ReleaseName { get; init; } = "";

    /// <summary>release notes（markdown 原文，已按上限截断）。</summary>
    public string ReleaseNotes { get; init; } = "";

    /// <summary>release 页面 URL（<c>html_url</c>），桌面端交给浏览器打开。</summary>
    public string ReleaseUrl { get; init; } = "";

    public DateTimeOffset? PublishedAt { get; init; }

    /// <summary>按平台匹配到的下载资产（win-x64 zip / 安装包）；没匹配到为 null。</summary>
    public UpdateAsset? WindowsAsset { get; init; }

    /// <summary>release 里的全部资产（界面可展开「其它平台」用）。</summary>
    public IReadOnlyList<UpdateAsset> Assets { get; init; } = Array.Empty<UpdateAsset>();

    /// <summary>Unreachable 时的原因（可直接显示）；其余状态为 null。</summary>
    public string? Error { get; init; }

    public static UpdateCheckResult Available(
        string currentVersion,
        string latestVersion,
        string releaseName,
        string releaseNotes,
        string releaseUrl,
        DateTimeOffset? publishedAt,
        UpdateAsset? windowsAsset,
        IReadOnlyList<UpdateAsset> assets) => new()
    {
        Status = UpdateStatus.Available,
        CurrentVersion = currentVersion,
        LatestVersion = latestVersion,
        ReleaseName = releaseName,
        ReleaseNotes = releaseNotes,
        ReleaseUrl = releaseUrl,
        PublishedAt = publishedAt,
        WindowsAsset = windowsAsset,
        Assets = assets,
    };

    public static UpdateCheckResult UpToDate(
        string currentVersion,
        string latestVersion,
        string releaseName = "",
        string releaseUrl = "",
        DateTimeOffset? publishedAt = null) => new()
    {
        Status = UpdateStatus.UpToDate,
        CurrentVersion = currentVersion,
        LatestVersion = latestVersion,
        ReleaseName = releaseName,
        ReleaseUrl = releaseUrl,
        PublishedAt = publishedAt,
    };

    public static UpdateCheckResult Unreachable(string currentVersion, string error) => new()
    {
        Status = UpdateStatus.Unreachable,
        CurrentVersion = currentVersion,
        Error = error,
    };
}

/// <summary>
/// 检查更新入口。契约：网络失败/非 2xx/坏 JSON 一律返回 <see cref="UpdateStatus.Unreachable"/>，
/// 不抛异常；只有调用方自己的 <c>ct</c> 被取消才抛 <see cref="OperationCanceledException"/>。
/// 本接口不实现自动下载与静默安装（桌面端交给浏览器/安装包）。
/// </summary>
public interface IUpdateService
{
    /// <summary>本机版本（三段式）。</summary>
    string CurrentVersion { get; }

    /// <summary>最近一次检查失败的原因（成功时为 null）。</summary>
    string? LastError { get; }

    Task<UpdateCheckResult> CheckAsync(CancellationToken ct = default);
}
