using System.Net.Http;
using System.Reflection;
using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Update;

namespace CatClawMusic.Data.Update;

/// <summary>
/// GitHub Release 更新检查，移植自 Android <c>data/update/UpdateService.kt</c>：
/// 拉 <c>releases/latest</c> → 取 <c>tag_name</c> → 与本机版本比前三段 → 有更新才给版本号。
///
/// 与 Android 的区别只有「多给信息」：release notes / release 页面 / 本平台资产也一起返回，
/// 桌面端「关于」页不必再请求一次 GitHub。三态语义完全一致：
/// 网络失败、非 2xx、坏 JSON、超时一律 <see cref="UpdateStatus.Unreachable"/>（不抛），
/// 绝不把断网说成「已是最新」。
///
/// 当前版本口径：优先**入口程序集**（WinUI exe）的 <c>AssemblyVersion</c>，取三段
/// （如 <c>1.8.13</c>），对应 Android 的 <c>versionName</c>；入口程序集是测试宿主或取不到时
/// 回落到本程序集。生产版本号请由 csproj 的 <c>&lt;Version&gt;</c> 驱动。
/// </summary>
public sealed class UpdateService : IUpdateService, IDisposable
{
    /// <summary>与 Android 完全一致的 API 地址。</summary>
    public const string ApiUrl = "https://api.github.com/repos/kankejiang/CatClawMusic/releases/latest";

    /// <summary>与 Android 完全一致的 User-Agent（GitHub API 要求可识别 UA）。</summary>
    public const string UserAgent = "CatClawMusic";

    /// <summary>与 Android 一致的 Accept 头（GitHub 推荐的 API 版本协商头）。</summary>
    public const string AcceptHeader = "application/vnd.github+json";

    /// <summary>与 Android 一致的超时（10s）。</summary>
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(10);

    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly Func<string> _currentVersionProvider;
    private readonly TimeSpan _timeout;

    /// <param name="http">可注入的 HttpClient（测试 stub）；为空时自建并随 Dispose 释放。</param>
    /// <param name="currentVersionProvider">本机版本提供者；为空时读程序集版本。</param>
    /// <param name="timeout">请求超时；默认 10s（测试可注入更短值触发超时分支）。</param>
    public UpdateService(
        HttpClient? http = null,
        Func<string>? currentVersionProvider = null,
        TimeSpan? timeout = null)
    {
        _ownsHttp = http is null;
        _http = http ?? new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        _currentVersionProvider = currentVersionProvider ?? DefaultCurrentVersion;
        _timeout = timeout is { TotalMilliseconds: > 0 } ? timeout.Value : DefaultTimeout;
    }

    /// <inheritdoc />
    public string CurrentVersion => ReadCurrentVersion();

    /// <inheritdoc />
    public string? LastError { get; private set; }

    /// <inheritdoc />
    public async Task<UpdateCheckResult> CheckAsync(CancellationToken ct = default)
    {
        string current = ReadCurrentVersion();
        LastError = null;

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(_timeout);

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, ApiUrl);
            request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
            request.Headers.TryAddWithoutValidation("Accept", AcceptHeader);

            using HttpResponseMessage response = await _http
                .SendAsync(request, HttpCompletionOption.ResponseContentRead, timeoutCts.Token)
                .ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                return Unreachable(current, $"GitHub HTTP {(int)response.StatusCode}");
            }

            string body = await response.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
            ReleaseInfo? release = UpdateRules.ParseRelease(body);
            if (release is null)
            {
                return Unreachable(current, "GitHub 响应解析失败");
            }
            if (release.Version.Length == 0)
            {
                return Unreachable(current, "GitHub 响应缺少 tag_name");
            }

            UpdateAsset? windowsAsset = MapAsset(UpdateRules.MatchWindowsAsset(release.Assets));
            IReadOnlyList<UpdateAsset> assets = release.Assets
                .Select(MapAsset)
                .Where(asset => asset is not null)
                .Select(asset => asset!)
                .ToList();

            int comparison = UpdateRules.CompareVersion(release.Version, current);
            if (comparison > 0)
            {
                return UpdateCheckResult.Available(
                    current,
                    release.Version,
                    release.Name,
                    UpdateRules.TruncateReleaseNotes(release.Body),
                    release.HtmlUrl,
                    release.PublishedAt,
                    windowsAsset,
                    assets);
            }

            return UpdateCheckResult.UpToDate(
                current,
                release.Version,
                release.Name,
                release.HtmlUrl,
                release.PublishedAt);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // 只有本客户端的超时预算用完才会走到这里；调用方取消按 .NET 约定继续上抛。
            return Unreachable(current, $"GitHub 请求超时（{_timeout.TotalSeconds:0}s）");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            return Unreachable(current, "GitHub 请求失败：" + ex.Message);
        }
        catch (Exception ex)
        {
            return Unreachable(current, "GitHub 检查失败：" + ex.Message);
        }
    }

    private UpdateCheckResult Unreachable(string current, string error)
    {
        LastError = error;
        return UpdateCheckResult.Unreachable(current, error);
    }

    private static UpdateAsset? MapAsset(ReleaseAssetInfo? asset) =>
        asset is null ? null : new UpdateAsset(asset.Name, asset.Url, asset.SizeBytes);

    private string ReadCurrentVersion()
    {
        try
        {
            string value = (NormalizeVersion(_currentVersionProvider()) ?? "").Trim();
            if (value.Length > 0) return value;
        }
        catch (Exception)
        {
            // 版本提供者异常不能影响「检查更新」本身
        }
        return DefaultCurrentVersion();
    }

    /// <summary>允许传入 <c>v1.8.13</c> 形态（从 release tag 复用时）；空串保持空。</summary>
    private static string NormalizeVersion(string? value) =>
        string.IsNullOrWhiteSpace(value) ? "" : UpdateRules.StripTagPrefix(value);

    /// <summary>
    /// 程序集版本 → 三段字符串。跳过测试宿主（<c>testhost</c>/<c>vstest</c>），
    /// 否则跑单测时当前版本会变成测试宿主的版本号。
    /// </summary>
    private static string DefaultCurrentVersion()
    {
        Assembly?[] assemblies = { Assembly.GetEntryAssembly(), typeof(UpdateService).Assembly };
        foreach (Assembly? assembly in assemblies)
        {
            if (assembly is null) continue;

            string name = assembly.GetName().Name ?? "";
            if (name.Contains("testhost", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("vstest", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            Version? version = assembly.GetName().Version;
            if (version is null) continue;
            return $"{version.Major}.{Math.Max(0, version.Minor)}.{Math.Max(0, version.Build)}";
        }
        return "0.0.0";
    }

    public void Dispose()
    {
        if (_ownsHttp) _http.Dispose();
    }
}
