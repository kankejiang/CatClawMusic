using System.Net;
using System.Net.Http;
using System.Text;
using CatClawMusic.Core.Abstractions;
using CatClawMusic.Data.Update;
using Xunit;

namespace CatClawMusic.Tests.Data;

/// <summary>
/// UpdateService：请求口径（URL/UA/Accept）、三态结果、资产匹配、错误/超时收敛。
/// 全部走本地 HttpMessageHandler，不联网。
/// </summary>
public sealed class UpdateServiceTests
{
    private const string ReleaseJson = """
        {
          "tag_name": "v1.8.13",
          "name": "猫爪音乐 1.8.13",
          "body": "## 更新内容\n- 修复若干问题",
          "html_url": "https://github.com/kankejiang/CatClawMusic/releases/tag/v1.8.13",
          "published_at": "2026-11-30T01:02:03Z",
          "assets": [
            {"name":"CatClawMusic-win-x64.zip","browser_download_url":"https://x/win-x64.zip","size":12345678},
            {"name":"CatClawMusic-win-arm64.zip","browser_download_url":"https://x/arm64.zip","size":12000000}
          ]
        }
        """;

    private static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private sealed record Captured(string Url, string? UserAgent, string? Accept);

    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly Func<int, HttpResponseMessage> _respond;
        private int _calls;

        public StubHandler(Func<int, HttpResponseMessage> respond) => _respond = respond;

        public List<Captured> Requests { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Requests.Add(new Captured(
                request.RequestUri!.AbsoluteUri,
                request.Headers.TryGetValues("User-Agent", out IEnumerable<string>? agents)
                    ? string.Join(" ", agents)
                    : null,
                request.Headers.TryGetValues("Accept", out IEnumerable<string>? accept)
                    ? string.Join(",", accept)
                    : null));
            return Task.FromResult(_respond(_calls++));
        }
    }

    private static UpdateService Service(StubHandler handler, string current = "1.8.12") =>
        new(new HttpClient(handler), () => current);

    // ---------- 有更新 ----------

    [Fact]
    public async Task CheckAsyncSendsAlignedRequestAndReportsAvailable()
    {
        var handler = new StubHandler(_ => Json(ReleaseJson));
        using var service = Service(handler);

        UpdateCheckResult result = await service.CheckAsync();

        Assert.Equal(UpdateStatus.Available, result.Status);
        Assert.True(result.HasUpdate);
        Assert.Equal("1.8.12", result.CurrentVersion);
        Assert.Equal("1.8.13", result.LatestVersion);
        Assert.Equal("猫爪音乐 1.8.13", result.ReleaseName);
        Assert.Contains("修复若干问题", result.ReleaseNotes);
        Assert.Equal(
            "https://github.com/kankejiang/CatClawMusic/releases/tag/v1.8.13",
            result.ReleaseUrl);
        Assert.Equal(new DateTimeOffset(2026, 11, 30, 1, 2, 3, TimeSpan.Zero), result.PublishedAt);
        Assert.NotNull(result.WindowsAsset);
        Assert.Equal("CatClawMusic-win-x64.zip", result.WindowsAsset!.Name);
        Assert.Equal("https://x/win-x64.zip", result.WindowsAsset.Url);
        Assert.Equal(12_345_678, result.WindowsAsset.SizeBytes);
        Assert.Equal(2, result.Assets.Count);
        Assert.Null(result.Error);
        Assert.Null(service.LastError);

        Captured request = Assert.Single(handler.Requests);
        Assert.Equal(UpdateService.ApiUrl, request.Url);
        Assert.Equal(UpdateService.UserAgent, request.UserAgent);
        Assert.Contains("application/vnd.github+json", request.Accept);
    }

    [Fact]
    public async Task CheckAsyncIgnoresOtherPlatformAssets()
    {
        const string json = """
            {"tag_name":"v2.0.0","assets":[
              {"name":"CatClawMusic-linux-x64.tar.gz","browser_download_url":"https://x/linux","size":1},
              {"name":"CatClawMusic-win-x64.zip","browser_download_url":"https://x/win","size":2},
              {"name":"CatClawMusic-win-arm64.zip","browser_download_url":"https://x/arm","size":3}
            ]}
            """;
        var handler = new StubHandler(_ => Json(json));
        using var service = Service(handler);

        UpdateCheckResult result = await service.CheckAsync();

        Assert.Equal("https://x/win", result.WindowsAsset!.Url);
        Assert.Equal(3, result.Assets.Count); // 全部资产仍然给全
    }

    // ---------- 已最新 ----------

    [Fact]
    public async Task CheckAsyncReportsUpToDateWhenSameVersion()
    {
        var handler = new StubHandler(_ => Json(ReleaseJson));
        using var service = Service(handler, current: "1.8.13");

        UpdateCheckResult result = await service.CheckAsync();

        Assert.Equal(UpdateStatus.UpToDate, result.Status);
        Assert.False(result.HasUpdate);
        Assert.Equal("1.8.13", result.LatestVersion);
        Assert.Null(result.Error);
        Assert.Null(service.LastError);
    }

    [Fact]
    public async Task CheckAsyncReportsUpToDateWhenLocalIsNewerOrFourthSegmentDiffers()
    {
        var handler = new StubHandler(_ => Json(ReleaseJson));

        using var newer = Service(handler, current: "1.9.0");
        Assert.Equal(UpdateStatus.UpToDate, (await newer.CheckAsync()).Status);

        using var fourthSegment = Service(handler, current: "1.8.13.4");
        Assert.Equal(UpdateStatus.UpToDate, (await fourthSegment.CheckAsync()).Status);
    }

    // ---------- 失败一律 Unreachable ----------

    [Fact]
    public async Task CheckAsyncHttpErrorIsUnreachable()
    {
        var handler = new StubHandler(_ => Json("""{"message":"Not Found"}""", HttpStatusCode.NotFound));
        using var service = Service(handler);

        UpdateCheckResult result = await service.CheckAsync();

        Assert.Equal(UpdateStatus.Unreachable, result.Status);
        Assert.False(result.HasUpdate);
        Assert.Contains("404", result.Error!);
        Assert.Contains("404", service.LastError!);
        Assert.Equal("", result.LatestVersion);
        Assert.Equal("1.8.12", result.CurrentVersion);
    }

    [Fact]
    public async Task CheckAsyncNetworkFailureIsUnreachable()
    {
        var handler = new StubHandler(_ => throw new HttpRequestException("DNS 不通"));
        using var service = Service(handler);

        UpdateCheckResult result = await service.CheckAsync();

        Assert.Equal(UpdateStatus.Unreachable, result.Status);
        Assert.Contains("请求失败", result.Error!);
        Assert.NotNull(service.LastError);
    }

    [Fact]
    public async Task CheckAsyncBadJsonIsUnreachable()
    {
        var handler = new StubHandler(_ => Json("<html>502 Bad Gateway</html>"));
        using var service = Service(handler);

        UpdateCheckResult result = await service.CheckAsync();

        Assert.Equal(UpdateStatus.Unreachable, result.Status);
        Assert.Contains("解析失败", result.Error!);
    }

    [Fact]
    public async Task CheckAsyncMissingTagIsUnreachable()
    {
        var handler = new StubHandler(_ => Json("""{"name":"没有 tag 的 release"}"""));
        using var service = Service(handler);

        UpdateCheckResult result = await service.CheckAsync();

        Assert.Equal(UpdateStatus.Unreachable, result.Status);
        Assert.Contains("tag_name", result.Error!);
    }

    [Fact]
    public async Task CheckAsyncTimeoutIsUnreachable()
    {
        var handler = new SlowHandler();
        using var service = new UpdateService(
            new HttpClient(handler),
            () => "1.8.12",
            timeout: TimeSpan.FromMilliseconds(1));

        UpdateCheckResult result = await service.CheckAsync();

        Assert.Equal(UpdateStatus.Unreachable, result.Status);
        Assert.Contains("超时", result.Error!);
        Assert.NotNull(service.LastError);
    }

    [Fact]
    public async Task CheckAsyncPropagatesCallerCancellation()
    {
        var handler = new StubHandler(_ => Json(ReleaseJson));
        using var service = Service(handler);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.CheckAsync(cts.Token));
    }

    // ---------- 当前版本口径 ----------

    [Fact]
    public void CurrentVersionUsesProviderWithTagPrefixStripped()
    {
        using var service = new UpdateService(
            new HttpClient(new StubHandler(_ => Json("{}"))),
            () => " v1.8.13 ");

        Assert.Equal("1.8.13", service.CurrentVersion);
    }

    [Fact]
    public void CurrentVersionFallsBackToAssemblyWhenProviderFails()
    {
        using var service = new UpdateService(
            new HttpClient(new StubHandler(_ => Json("{}"))),
            () => throw new InvalidOperationException("版本读不到"));

        Assert.Matches(@"^\d+\.\d+\.\d+$", service.CurrentVersion);
    }

    [Fact]
    public void CurrentVersionDefaultsToAssemblyVersion()
    {
        using var service = new UpdateService(new HttpClient(new StubHandler(_ => Json("{}"))));
        Assert.Matches(@"^\d+\.\d+\.\d+$", service.CurrentVersion);
    }

    [Fact]
    public async Task LastErrorClearsAfterSuccessfulCheck()
    {
        var handler = new StubHandler(call => call == 0
            ? Json("boom", HttpStatusCode.InternalServerError)
            : Json(ReleaseJson));
        using var service = Service(handler);

        UpdateCheckResult failed = await service.CheckAsync();
        Assert.Equal(UpdateStatus.Unreachable, failed.Status);
        Assert.NotNull(service.LastError);

        UpdateCheckResult ok = await service.CheckAsync();
        Assert.Equal(UpdateStatus.Available, ok.Status);
        Assert.Null(service.LastError);
    }

    /// <summary>永不及时返回的 handler：触发客户端自己的 10s/注入超时。</summary>
    private sealed class SlowHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            await Task.Delay(300, cancellationToken).ConfigureAwait(false);
            return Json(ReleaseJson);
        }
    }
}
