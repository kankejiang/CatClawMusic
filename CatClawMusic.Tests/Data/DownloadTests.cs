using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Download;
using CatClawMusic.Data;
using CatClawMusic.Data.Download;
using Xunit;

namespace CatClawMusic.Tests.Data;

/// <summary>
/// Core 下载纯规则：限速算术、并发闸门、Range 解析、文件名与断点决策。
/// 每条都对应 Android <c>core/download/*.kt</c> 与 <c>core/test/download/*</c> 的用例。
/// </summary>
public sealed class DownloadRulesTests
{
    [Fact]
    public void SpeedStepsMatchAndroidAndNormalizeUnknownValues()
    {
        Assert.Equal(new[] { 0, 256, 512, 1024, 2048, 4096 }, DownloadLimits.SpeedStepsKbps);
        Assert.Equal(0, DownloadLimits.NormalizeSpeedKbps(100));
        Assert.Equal(0, DownloadLimits.NormalizeSpeedKbps(-7));
        Assert.Equal(512, DownloadLimits.NormalizeSpeedKbps(512));
        Assert.Equal(256, DownloadLimits.NextSpeedKbps(0));
        Assert.Equal(0, DownloadLimits.NextSpeedKbps(4096));
        Assert.Equal(256, DownloadLimits.NextSpeedKbps(100));
    }

    [Fact]
    public void SpeedBytesPerSecondTreatsZeroAndNegativeAsUnlimited()
    {
        Assert.Equal(0L, DownloadLimits.SpeedBytesPerSecond(0));
        Assert.Equal(0L, DownloadLimits.SpeedBytesPerSecond(-100));
        Assert.Equal(256L * 1024, DownloadLimits.SpeedBytesPerSecond(256));
        Assert.Equal(4096L * 1024, DownloadLimits.SpeedBytesPerSecond(4096));
    }

    [Fact]
    public void ThrottleDelayIsZeroWhenUnlimited()
    {
        Assert.Equal(0L, DownloadLimits.ThrottleDelayMs(1024, 0, 0));
        Assert.Equal(0L, DownloadLimits.ThrottleDelayMs(sessionBytes: 0, elapsedMs: 0, bytesPerSecond: 1_048_576));
    }

    [Fact]
    public void ThrottleDelayUsesSessionBytesOnly()
    {
        // 1 MiB 在 1 MiB/s 下应当正好花 1000ms。
        Assert.Equal(1000L, DownloadLimits.ThrottleDelayMs(1024L * 1024, 0, 1024L * 1024));
        Assert.Equal(600L, DownloadLimits.ThrottleDelayMs(1024L * 1024, 400, 1024L * 1024));
        // 已经花掉的时间超过应花时间：不用再等。
        Assert.Equal(0L, DownloadLimits.ThrottleDelayMs(64 * 1024, 100, 1024L * 1024));
    }

    [Fact]
    public void ClampConcurrentMatchesAndroidGate()
    {
        Assert.Equal(2, DownloadGate.DefaultConcurrent);
        Assert.Equal(1, DownloadGate.ClampConcurrent(0));
        Assert.Equal(1, DownloadGate.ClampConcurrent(-7));
        Assert.Equal(5, DownloadGate.ClampConcurrent(99));
        Assert.Equal(3, DownloadGate.ClampConcurrent(3));
        Assert.Equal(5, new DownloadGate(99).Limit);
        Assert.Equal(1, new DownloadGate(0).Limit);
    }

    [Fact]
    public async Task GateStopsAtLimitUntilRelease()
    {
        var gate = new DownloadGate(1);
        await gate.AcquireAsync();
        Assert.Equal(1, gate.Active);

        Task second = gate.AcquireAsync();
        await Task.Delay(50);
        Assert.False(second.IsCompleted);
        Assert.Equal(1, gate.Waiting);

        gate.Release();
        await second.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(1, gate.Active);

        gate.Release();
        Assert.Equal(0, gate.Active);
    }

    [Fact]
    public async Task GateRaisingLimitWakesQueuedTasksImmediately()
    {
        var gate = new DownloadGate(1);
        await gate.AcquireAsync();

        using var cts = new CancellationTokenSource();
        Task waiting = gate.AcquireAsync(cts.Token);
        await Task.Delay(50);
        Assert.Equal(1, gate.Waiting);

        gate.SetLimit(3);
        await waiting.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(2, gate.Active);
        Assert.Equal(0, gate.Waiting);
        Assert.Equal(3, gate.Limit);
    }

    [Fact]
    public async Task GateLoweringLimitLetsRunningTasksFinish()
    {
        var gate = new DownloadGate(2);
        await gate.AcquireAsync();
        await gate.AcquireAsync();

        gate.SetLimit(1);
        Task third = gate.AcquireAsync();
        await Task.Delay(50);
        Assert.False(third.IsCompleted);

        gate.Release(); // 名额移交给排队者，不打断已在跑的任务
        await third.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(1, gate.Limit);

        gate.Release();
        gate.Release();
        Assert.Equal(0, gate.Active);
    }

    [Fact]
    public async Task GateCanceledWaiterDoesNotLeakSlot()
    {
        var gate = new DownloadGate(1);
        await gate.AcquireAsync();

        using var cts = new CancellationTokenSource();
        Task waiting = gate.AcquireAsync(cts.Token);
        await Task.Delay(30);
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);

        gate.Release();
        await gate.AcquireAsync().WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(1, gate.Active);
        gate.Release();
        Assert.Equal(0, gate.Active);
    }

    [Fact]
    public void RangeHeaderOnlySentFromPositiveOffset()
    {
        Assert.Null(DownloadRanges.HeaderValue(0));
        Assert.Null(DownloadRanges.HeaderValue(-1));
        Assert.Equal("bytes=1-", DownloadRanges.HeaderValue(1));
        Assert.Equal("bytes=120000-", DownloadRanges.HeaderValue(120_000));
    }

    [Fact]
    public void ParsesContentRangeWithKnownAndUnknownTotal()
    {
        Assert.True(DownloadRanges.TryParseContentRange("bytes 100-299/300", out long start, out long? total));
        Assert.Equal(100, start);
        Assert.Equal(300, total);

        Assert.True(DownloadRanges.TryParseContentRange("bytes 0-99/*", out start, out total));
        Assert.Equal(0, start);
        Assert.Null(total);

        Assert.True(DownloadRanges.TryParseContentRange("  bytes 5-9/10  ", out start, out total));
        Assert.Equal(5, start);
        Assert.Equal(10, total);

        Assert.False(DownloadRanges.TryParseContentRange(null, out _, out _));
        Assert.False(DownloadRanges.TryParseContentRange("", out _, out _));
        Assert.False(DownloadRanges.TryParseContentRange("bytes abc-10/20", out _, out _));
        Assert.False(DownloadRanges.TryParseContentRange("bytes 1-2", out _, out _));
    }

    [Fact]
    public void TotalAfterResumeFallsBackToContentLength()
    {
        Assert.Equal(300L, DownloadRanges.TotalAfterResume(300, 100, 200));
        Assert.Equal(300L, DownloadRanges.TotalAfterResume(null, 100, 200));
        Assert.Equal(DownloadRanges.UnknownTotal, DownloadRanges.TotalAfterResume(null, null, 200));
        Assert.Equal(DownloadRanges.UnknownTotal, DownloadRanges.TotalAfterResume(0, 0, 0));
    }

    [Fact]
    public void IsCompleteAcceptsEofOnlyWhenTotalUnknown()
    {
        Assert.True(DownloadRanges.IsComplete(123, DownloadRanges.UnknownTotal));
        Assert.True(DownloadRanges.IsComplete(300, 300));
        Assert.False(DownloadRanges.IsComplete(299, 300));
    }

    [Fact]
    public void SegmentClampsToTotalAndMaxBytes()
    {
        Assert.Equal((0L, 99L), DownloadRanges.Segment(0, 300, 100));
        Assert.Equal((250L, 299L), DownloadRanges.Segment(250, 300, 100));
        Assert.Equal((0L, -1L), DownloadRanges.Segment(0, DownloadRanges.UnknownTotal, 100));
        Assert.Equal((10L, -1L), DownloadRanges.Segment(10, 300, 0));
    }

    [Fact]
    public void SanitizeReplacesSeparatorsAndControlChars()
    {
        Assert.Equal("a_b_c.mp3", DownloadFiles.Sanitize("a/b/c.mp3"));
        Assert.Equal("_etc_passwd", DownloadFiles.Sanitize("/etc/passwd"));
        Assert.Equal("win_path", DownloadFiles.Sanitize("win\\path"));
        Assert.Equal("a_b", DownloadFiles.Sanitize("a\u0000b"));
        Assert.Equal("name_.mp3", DownloadFiles.Sanitize("name\u0009.mp3"));
    }

    [Fact]
    public void SanitizeStripsLeadingDotsAndFallsBack()
    {
        Assert.Equal("hidden.mp3", DownloadFiles.Sanitize(".hidden.mp3"));
        Assert.Equal(DownloadFiles.Fallback, DownloadFiles.Sanitize(".."));
        Assert.Equal(DownloadFiles.Fallback, DownloadFiles.Sanitize("..."));
        Assert.Equal(DownloadFiles.Fallback, DownloadFiles.Sanitize(""));
        Assert.Equal(DownloadFiles.Fallback, DownloadFiles.Sanitize(null));
        Assert.Equal(DownloadFiles.Fallback, DownloadFiles.Sanitize("   "));
    }

    [Fact]
    public void SanitizeTruncatesToMaxLength()
    {
        string sanitized = DownloadFiles.Sanitize(new string('a', 400) + ".mp3");
        Assert.Equal(DownloadFiles.MaxLength, sanitized.Length);
    }

    [Fact]
    public void SanitizeHandlesWindowsReservedNamesAndTrailingDots()
    {
        Assert.Equal("_CON", DownloadFiles.Sanitize("CON"));
        Assert.Equal("_con.mp3", DownloadFiles.Sanitize("con.mp3"));
        Assert.Equal("a_b_c_.mp3", DownloadFiles.Sanitize("a:b*c?.mp3"));
        Assert.Equal("song", DownloadFiles.Sanitize("song... "));
        Assert.Equal("晴天.mp3", DownloadFiles.Sanitize("晴天.mp3"));
    }

    [Fact]
    public void TargetNameKeepsExistingExtensionOrAppendsUrlOne()
    {
        Assert.Equal("song.mp3", DownloadFiles.TargetName("song.mp3", "http://host/a.flac"));
        Assert.Equal("song.flac", DownloadFiles.TargetName("song", "http://host/a.flac"));
        Assert.Equal("歌.mp3", DownloadFiles.TargetName("歌", "http://host/a.mp3?token=1"));
        Assert.Equal("song.mp3", DownloadFiles.TargetName("song", "http://host/no-extension"));
        Assert.Equal("song.flac", DownloadFiles.TargetName("song", "/local/file.FLAC"));
    }

    [Fact]
    public void PartAndMetaNamesAreCountedAsInternalArtifacts()
    {
        Assert.Equal("song.mp3.part", DownloadFiles.PartName("song.mp3"));
        Assert.Equal("song.mp3.part.json", DownloadFiles.MetaName("song.mp3"));
        Assert.True(DownloadFiles.IsInternalArtifact("song.mp3.part"));
        Assert.True(DownloadFiles.IsInternalArtifact("song.mp3.PART"));
        Assert.True(DownloadFiles.IsInternalArtifact("song.mp3.part.json"));
        Assert.False(DownloadFiles.IsInternalArtifact("song.mp3"));
        Assert.False(DownloadFiles.IsInternalArtifact("part.mp3"));
    }

    [Fact]
    public void DecideResumeUsesMetadataWhenAvailable()
    {
        Assert.Equal(ResumeAction.StartOver, DownloadResume.Decide(null, "http://h/a.mp3", 0));
        // 老版本 .part 没有元数据：与 Android 一致，有就续。
        Assert.Equal(ResumeAction.Resume, DownloadResume.Decide(null, "http://h/a.mp3", 1000));

        var metadata = new ResumeMetadata { Url = "http://h/a.mp3", TotalBytes = 5000 };
        Assert.Equal(ResumeAction.Resume, DownloadResume.Decide(metadata, "http://h/a.mp3", 1000));
        Assert.Equal(ResumeAction.StartOver, DownloadResume.Decide(metadata, "http://h/b.mp3", 1000));
        Assert.Equal(ResumeAction.StartOver, DownloadResume.Decide(metadata, "http://h/a.mp3", 5000));
        Assert.Equal(ResumeAction.StartOver, DownloadResume.Decide(metadata, "http://h/a.mp3", 6000));
    }

    [Fact]
    public void SameRemoteVersionPrefersETagThenLastModified()
    {
        var metadata = new ResumeMetadata
        {
            Url = "http://h/a.mp3",
            ETag = "\"v1\"",
            LastModified = "Wed, 21 Oct 2015 07:28:00 GMT",
        };
        Assert.True(DownloadResume.IsSameRemoteVersion(null, "\"v2\"", null));
        Assert.True(DownloadResume.IsSameRemoteVersion(metadata, "\"v1\"", null));
        Assert.False(DownloadResume.IsSameRemoteVersion(metadata, "\"v2\"", null));
        Assert.False(DownloadResume.IsSameRemoteVersion(metadata, null, "Thu, 22 Oct 2015 07:28:00 GMT"));
        Assert.True(DownloadResume.IsSameRemoteVersion(metadata, null, null));
        Assert.True(DownloadResume.IsSameRemoteVersion(
            new ResumeMetadata { Url = "u" }, null, null));
    }

    [Fact]
    public void SplitCredentialsMovesUserInfoToBasicHeader()
    {
        (string plain, string? noAuth) = DownloadUrls.SplitCredentials("http://host/a.mp3");
        Assert.Equal("http://host/a.mp3", plain);
        Assert.Null(noAuth);

        (string clean, string? auth) = DownloadUrls.SplitCredentials("http://cat:p%40ss@host/secure/a.mp3");
        Assert.Equal("http://host/secure/a.mp3", clean);
        // base64("cat:p@ss")
        Assert.Equal("Basic Y2F0OnBAc3M=", auth);

        (string raw, string? rawAuth) = DownloadUrls.SplitCredentials("not a url");
        Assert.Equal("not a url", raw);
        Assert.Null(rawAuth);
    }
}

/// <summary>
/// 下载器的行为闸门：断点续传、服务器不认 Range、截断校验、取消、并发上限、限速、凭据。
/// 用本地 <see cref="HttpMessageHandler"/> 桩模拟 200/206/416/404 与半截响应，不联网。
/// </summary>
public sealed class DownloadServiceTests : IDisposable
{
    private const string Url = "http://stub.local/a.mp3";

    private readonly string _root;
    private readonly AppPaths _paths;

    public DownloadServiceTests()
    {
        _root = TestPaths.TempDirectory("download");
        _paths = new AppPaths(_root);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { /* 测试清理失败不影响结果 */ }
    }

    [Fact]
    public async Task DownloadsWholeFileAndCommitsAtomically()
    {
        byte[] payload = MakePayload(200_000);
        var stub = new DownloadStub(payload);
        using var http = new HttpClient(stub);
        using var service = new DownloadService(_paths, http);

        DownloadResult result = await service.DownloadAsync(Url, "song");

        Assert.True(result.Ok, result.Error);
        Assert.Equal(payload.Length, result.TotalBytes);
        Assert.Equal(0, result.ResumedFrom);
        Assert.Equal("song.mp3", Path.GetFileName(result.FilePath));
        Assert.Equal(payload, await File.ReadAllBytesAsync(result.FilePath!));
        Assert.Single(stub.RangeHeaders);
        Assert.Null(stub.RangeHeaders.Single());
        Assert.False(File.Exists(Path.Combine(service.Directory, "song.mp3.part")));
        Assert.False(File.Exists(Path.Combine(service.Directory, "song.mp3.part.json")));
    }

    [Fact]
    public async Task ResumesFromExistingPartWithRange()
    {
        byte[] payload = MakePayload(300_000);
        var stub = new DownloadStub(payload);
        using var http = new HttpClient(stub);
        using var service = new DownloadService(_paths, http);

        int resumeFrom = 120_000;
        await File.WriteAllBytesAsync(Path.Combine(service.Directory, "song.mp3.part"), payload[..resumeFrom]);

        DownloadResult result = await service.DownloadAsync(Url, "song.mp3");

        Assert.True(result.Ok, result.Error);
        Assert.Equal(resumeFrom, result.ResumedFrom);
        Assert.Equal("bytes=120000-", stub.RangeHeaders.Single());
        Assert.Equal(payload, await File.ReadAllBytesAsync(result.FilePath!));
        Assert.False(File.Exists(Path.Combine(service.Directory, "song.mp3.part")));
    }

    [Fact]
    public async Task DiscardsPartWhenServerIgnoresRange()
    {
        byte[] payload = MakePayload(300_000);
        var stub = new DownloadStub(payload) { RangeCapable = false };
        using var http = new HttpClient(stub);
        using var service = new DownloadService(_paths, http);

        string partPath = Path.Combine(service.Directory, "song.mp3.part");
        await File.WriteAllBytesAsync(partPath, Enumerable.Repeat((byte)0x7F, 50_000).ToArray());

        DownloadResult result = await service.DownloadAsync(Url, "song.mp3");

        Assert.True(result.Ok, result.Error);
        Assert.Equal(0, result.ResumedFrom);
        Assert.Equal(payload, await File.ReadAllBytesAsync(result.FilePath!));
        Assert.False(File.Exists(partPath));
    }

    [Fact]
    public async Task TruncatedResponseKeepsPartAndMetadata()
    {
        byte[] payload = MakePayload(300_000);
        var stub = new DownloadStub(payload) { TruncateRequests = 1, TruncateAfter = 100_000 };
        using var http = new HttpClient(stub);
        using var service = new DownloadService(_paths, http);

        DownloadResult result = await service.DownloadAsync(Url, "song.mp3");

        Assert.False(result.Ok);
        Assert.Contains("不完整", result.Error);

        string partPath = Path.Combine(service.Directory, "song.mp3.part");
        long partBytes = new FileInfo(partPath).Length;
        Assert.InRange(partBytes, 1, 100_000);
        Assert.False(File.Exists(Path.Combine(service.Directory, "song.mp3")));

        string metaPath = Path.Combine(service.Directory, "song.mp3.part.json");
        Assert.True(File.Exists(metaPath));
        using JsonDocument document = JsonDocument.Parse(await File.ReadAllTextAsync(metaPath));
        JsonElement root = document.RootElement;
        Assert.Equal(Url, root.GetProperty("url").GetString());
        Assert.Equal(payload.Length, root.GetProperty("totalBytes").GetInt64());
        Assert.True(root.GetProperty("partBytes").GetInt64() > 0);
        Assert.Equal(1, root.GetProperty("version").GetInt32());
    }

    [Fact]
    public async Task ResumesAfterTruncatedResponse()
    {
        byte[] payload = MakePayload(300_000);
        var stub = new DownloadStub(payload) { TruncateRequests = 1, TruncateAfter = 100_000 };
        using var http = new HttpClient(stub);
        using var service = new DownloadService(_paths, http);

        DownloadResult first = await service.DownloadAsync(Url, "song.mp3");
        Assert.False(first.Ok);
        long partBytes = new FileInfo(Path.Combine(service.Directory, "song.mp3.part")).Length;

        DownloadResult second = await service.DownloadAsync(Url, "song.mp3");

        Assert.True(second.Ok, second.Error);
        Assert.Equal(partBytes, second.ResumedFrom);
        Assert.Equal("bytes=" + partBytes + "-", stub.RangeHeaders.Last());
        Assert.Equal(payload, await File.ReadAllBytesAsync(second.FilePath!));
        Assert.False(File.Exists(Path.Combine(service.Directory, "song.mp3.part")));
        Assert.False(File.Exists(Path.Combine(service.Directory, "song.mp3.part.json")));
    }

    [Fact]
    public async Task HttpErrorFailsWithoutCreatingTarget()
    {
        var stub = new DownloadStub(MakePayload(1000)) { FailStatus = 404 };
        using var http = new HttpClient(stub);
        using var service = new DownloadService(_paths, http);

        DownloadResult result = await service.DownloadAsync(Url, "song.mp3");

        Assert.False(result.Ok);
        Assert.Contains("404", result.Error);
        Assert.False(File.Exists(Path.Combine(service.Directory, "song.mp3")));
        Assert.False(File.Exists(Path.Combine(service.Directory, "song.mp3.part")));
    }

    [Fact]
    public async Task RangeNotSatisfiableFallsBackToFullDownload()
    {
        byte[] payload = MakePayload(120_000);
        var stub = new DownloadStub(payload) { ResetRangeStatus = 416 };
        using var http = new HttpClient(stub);
        using var service = new DownloadService(_paths, http);
        await File.WriteAllBytesAsync(
            Path.Combine(service.Directory, "song.mp3.part"),
            Enumerable.Repeat((byte)0x11, 50_000).ToArray());

        DownloadResult result = await service.DownloadAsync(Url, "song.mp3");

        Assert.True(result.Ok, result.Error);
        Assert.Equal(0, result.ResumedFrom);
        Assert.Equal(payload, await File.ReadAllBytesAsync(result.FilePath!));
        Assert.Equal(2, stub.Requests);
    }

    [Fact]
    public async Task CancellationKeepsPartThenResumeCompletes()
    {
        byte[] payload = MakePayload(200_000);
        var stub = new DownloadStub(payload) { ChunkBytes = 8 * 1024, ChunkDelay = TimeSpan.FromMilliseconds(20) };
        using var http = new HttpClient(stub);
        using var service = new DownloadService(_paths, http);

        using var cts = new CancellationTokenSource();
        Task<DownloadResult> task = service.DownloadAsync(new DownloadJob(Url, "song.mp3"), null, cts.Token);
        await WaitUntilAsync(() => stub.BytesSent >= 32 * 1024, TimeSpan.FromSeconds(5));
        cts.Cancel();
        DownloadResult canceled = await task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.False(canceled.Ok);
        Assert.Equal("已取消", canceled.Error);
        string partPath = Path.Combine(service.Directory, "song.mp3.part");
        Assert.True(File.Exists(partPath));
        long partBytes = new FileInfo(partPath).Length;
        Assert.InRange(partBytes, 1, payload.Length - 1);

        DownloadResult resumed = await service.DownloadAsync(Url, "song.mp3");

        Assert.True(resumed.Ok, resumed.Error);
        Assert.True(resumed.ResumedFrom > 0);
        Assert.Equal(payload, await File.ReadAllBytesAsync(resumed.FilePath!));
    }

    [Fact]
    public async Task BatchHonoursConcurrencyLimit()
    {
        var stub = new DownloadStub(MakePayload(64_000)) { ChunkBytes = 8 * 1024, ChunkDelay = TimeSpan.FromMilliseconds(30) };
        using var http = new HttpClient(stub);
        using var service = new DownloadService(_paths, http);
        service.SetConcurrentLimit(2);

        var jobs = Enumerable.Range(0, 4)
            .Select(i => new DownloadJob("http://stub.local/" + i + ".mp3", "s" + i + ".mp3"))
            .ToList();
        IReadOnlyList<DownloadResult> results = await service.DownloadAllAsync(jobs, null);

        Assert.All(results, result => Assert.True(result.Ok, result.Error));
        Assert.Equal(4, stub.Requests);
        Assert.True(stub.MaxConcurrentStreams <= 2, $"并发超过上限：{stub.MaxConcurrentStreams}");
        Assert.True(stub.MaxConcurrentStreams >= 1);
    }

    [Fact]
    public async Task BatchIsolatesIndividualFailures()
    {
        var stub = new DownloadStub(MakePayload(1000)) { FailStatus = 500 };
        using var http = new HttpClient(stub);
        using var service = new DownloadService(_paths, http);

        IReadOnlyList<DownloadResult> results = await service.DownloadAllAsync(new[]
        {
            new DownloadJob("http://stub.local/bad.mp3", "bad.mp3"),
            new DownloadJob("http://stub.local/good.mp3", "good.mp3"),
        }, null);

        Assert.Equal(2, results.Count);
        Assert.False(results[0].Ok);
        Assert.False(results[1].Ok); // 桩一律 500，两件都失败但都返回了结果
        Assert.Contains("500", results[1].Error);
    }

    [Fact]
    public async Task SpeedLimitDelaysTransfer()
    {
        var stub = new DownloadStub(MakePayload(128_000)) { ChunkBytes = 16 * 1024 };
        using var http = new HttpClient(stub);
        using var service = new DownloadService(_paths, http);
        service.SetSpeedLimitKbps(256); // 128KB / 256KBps ≈ 500ms

        var clock = Stopwatch.StartNew();
        DownloadResult result = await service.DownloadAsync(Url, "song.mp3");
        clock.Stop();

        Assert.True(result.Ok, result.Error);
        Assert.True(clock.ElapsedMilliseconds >= 250, $"限速未生效：{clock.ElapsedMilliseconds}ms");
    }

    [Fact]
    public async Task SpeedAndConcurrencySettingsAreClamped()
    {
        using var http = new HttpClient(new DownloadStub(MakePayload(10)));
        using var service = new DownloadService(_paths, http);

        Assert.Equal(2, service.ConcurrentLimit);
        service.SetConcurrentLimit(99);
        Assert.Equal(5, service.ConcurrentLimit);
        service.SetConcurrentLimit(0);
        Assert.Equal(1, service.ConcurrentLimit);

        Assert.Equal(0, service.SpeedLimitKbps);
        service.SetSpeedLimitKbps(512);
        Assert.Equal(512, service.SpeedLimitKbps);
        service.SetSpeedLimitKbps(999);
        Assert.Equal(0, service.SpeedLimitKbps);
        Assert.Empty(service.ActiveDownloads);
    }

    [Fact]
    public async Task EmbeddedCredentialsBecomeAuthorizationHeader()
    {
        var stub = new DownloadStub(MakePayload(10_000)) { RequireAuthorization = "Basic Y2F0OnBAc3M=" };
        using var http = new HttpClient(stub);
        using var service = new DownloadService(_paths, http);

        DownloadResult anonymous = await service.DownloadAsync(Url, "noauth.mp3");
        Assert.False(anonymous.Ok);
        Assert.Contains("401", anonymous.Error);

        DownloadResult authorized = await service.DownloadAsync(
            "http://cat:p%40ss@stub.local/secure/a.mp3", "auth.mp3");
        Assert.True(authorized.Ok, authorized.Error);
        Assert.Equal("Basic Y2F0OnBAc3M=", stub.AuthorizationHeaders.Last());
        Assert.Equal(10_000, new FileInfo(authorized.FilePath!).Length);
    }

    [Fact]
    public async Task CatalogHidesPartFilesButCountsTheirBytes()
    {
        string root = TestPaths.TempDirectory("download-catalog");
        try
        {
            var paths = new AppPaths(root);
            var catalog = new DownloadCatalog(paths);
            await File.WriteAllBytesAsync(Path.Combine(catalog.Directory, "a.mp3"), new byte[10]);
            await File.WriteAllBytesAsync(Path.Combine(catalog.Directory, "a.mp3.part"), new byte[5]);
            await File.WriteAllBytesAsync(Path.Combine(catalog.Directory, "a.mp3.part.json"), new byte[2]);

            IReadOnlyList<DownloadFileItem> items = await catalog.ListAsync();

            Assert.Single(items);
            Assert.Equal("a.mp3", items[0].Name);
            Assert.Equal(17, await catalog.TotalBytesAsync());
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { /* 清理失败不影响结果 */ }
        }
    }

    private static byte[] MakePayload(int size)
    {
        var payload = new byte[size];
        for (int i = 0; i < size; i++) payload[i] = (byte)(i % 251);
        return payload;
    }

    private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        var clock = Stopwatch.StartNew();
        while (!condition() && clock.Elapsed < timeout) await Task.Delay(10);
        Assert.True(condition(), "等待条件超时");
    }

    /// <summary>本地 HTTP 桩：支持 Range/206、忽略 Range 的 200、截断的干净 EOF、416/404/500、鉴权与并发计数。</summary>
    private sealed class DownloadStub : HttpMessageHandler
    {
        private readonly byte[] _payload;
        private int _requests;
        private int _openStreams;
        private int _maxOpenStreams;
        private long _bytesSent;
        private int _truncationsLeft;

        public DownloadStub(byte[] payload) => _payload = payload;

        public bool RangeCapable { get; init; } = true;

        /// <summary>回多少条 Range 请求后开始截断（0 = 从不截断）。</summary>
        public int TruncateRequests
        {
            get => _truncationsLeft;
            init => _truncationsLeft = value;
        }

        /// <summary>截断时只发这么多字节，但 Content-Range 里声明完整总长。</summary>
        public int TruncateAfter { get; init; }

        /// <summary>非 0 时一律回这个错误码（例如 404/500）。</summary>
        public int FailStatus { get; init; }

        /// <summary>有 Range 时回这个状态码（例如 416）。</summary>
        public int ResetRangeStatus { get; init; }

        /// <summary>要求 <c>Authorization</c> 等于该值，否则 401。</summary>
        public string? RequireAuthorization { get; init; }

        public int ChunkBytes { get; init; } = 81_920;

        public TimeSpan ChunkDelay { get; init; }

        public ConcurrentQueue<string?> RangeHeaders { get; } = new();

        public ConcurrentQueue<string?> AuthorizationHeaders { get; } = new();

        public int Requests => Volatile.Read(ref _requests);

        public int MaxConcurrentStreams => Volatile.Read(ref _maxOpenStreams);

        public long BytesSent => Interlocked.Read(ref _bytesSent);

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _requests);
            string? range = request.Headers.TryGetValues("Range", out IEnumerable<string>? values)
                ? values.FirstOrDefault()
                : null;
            string? authorization = request.Headers.TryGetValues("Authorization", out IEnumerable<string>? authValues)
                ? authValues.FirstOrDefault()
                : null;
            RangeHeaders.Enqueue(range);
            AuthorizationHeaders.Enqueue(authorization);

            if (RequireAuthorization is not null &&
                !string.Equals(authorization, RequireAuthorization, StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.Unauthorized)
                {
                    Content = new ByteArrayContent(Array.Empty<byte>()),
                };
            }

            if (FailStatus != 0)
            {
                return new HttpResponseMessage((HttpStatusCode)FailStatus)
                {
                    Content = new ByteArrayContent(Array.Empty<byte>()),
                };
            }

            long from = RangeCapable ? ParseRangeStart(range) : 0;
            if (from > _payload.Length)
                return new HttpResponseMessage(HttpStatusCode.RequestedRangeNotSatisfiable);
            if (ResetRangeStatus != 0 && from > 0)
                return new HttpResponseMessage((HttpStatusCode)ResetRangeStatus);

            int remaining = _payload.Length - (int)from;
            bool truncate = false;
            if (Interlocked.CompareExchange(ref _truncationsLeft, 0, 0) > 0)
            {
                Interlocked.Decrement(ref _truncationsLeft);
                truncate = true;
            }
            int sendLength = truncate ? Math.Min(remaining, TruncateAfter) : remaining;

            var stream = new PacedStream(
                _payload,
                (int)from,
                sendLength,
                ChunkBytes,
                ChunkDelay,
                onOpened: TrackOpen,
                onDisposed: () => Interlocked.Decrement(ref _openStreams),
                onBytesRead: count => Interlocked.Add(ref _bytesSent, count));

            var response = new HttpResponseMessage(
                (HttpStatusCode)(from > 0 || truncate ? 206 : 200))
            {
                Content = new StreamContent(stream),
            };
            if (from > 0 || truncate)
            {
                // 与 Android 测试桩一致：即使只发一部分，也按完整总长声明 Content-Range。
                response.Content.Headers.ContentRange =
                    new ContentRangeHeaderValue(from, _payload.Length - 1, _payload.Length);
            }
            response.Content.Headers.ContentLength = sendLength;
            await Task.Yield();
            return response;
        }

        private void TrackOpen()
        {
            int open = Interlocked.Increment(ref _openStreams);
            while (true)
            {
                int current = Volatile.Read(ref _maxOpenStreams);
                if (open <= current) return;
                if (Interlocked.CompareExchange(ref _maxOpenStreams, open, current) == current) return;
            }
        }

        private static long ParseRangeStart(string? range)
        {
            if (string.IsNullOrEmpty(range)) return 0;
            int equals = range.IndexOf('=');
            if (equals < 0) return 0;
            string tail = range[(equals + 1)..];
            int dash = tail.IndexOf('-');
            string number = dash < 0 ? tail : tail[..dash];
            return long.TryParse(number, out long value) && value > 0 ? value : 0;
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
        }
        /// <summary>按块 + 可选延迟吐字节流的假响应体；打开/关闭回调用于统计并发。</summary>
        private sealed class PacedStream : Stream
        {
            private readonly byte[] _data;
            private readonly int _start;
            private readonly int _length;
            private readonly int _chunkBytes;
            private readonly TimeSpan _delay;
            private readonly Action _onOpened;
            private readonly Action _onDisposed;
            private readonly Action<int> _onBytesRead;
            private int _offset;
            private bool _disposed;

            public PacedStream(
                byte[] data,
                int start,
                int length,
                int chunkBytes,
                TimeSpan delay,
                Action onOpened,
                Action onDisposed,
                Action<int> onBytesRead)
            {
                _data = data;
                _start = start;
                _length = length;
                _chunkBytes = Math.Max(1, chunkBytes);
                _delay = delay;
                _onOpened = onOpened;
                _onDisposed = onDisposed;
                _onBytesRead = onBytesRead;
                _onOpened();
            }

            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => _length;

            public override long Position
            {
                get => _offset;
                set => throw new NotSupportedException();
            }

            public override async ValueTask<int> ReadAsync(
                Memory<byte> buffer,
                CancellationToken cancellationToken = default)
            {
                if (_offset >= _length) return 0;
                if (_delay > TimeSpan.Zero)
                    await Task.Delay(_delay, cancellationToken).ConfigureAwait(false);
                int count = Math.Min(Math.Min(_chunkBytes, _length - _offset), buffer.Length);
                _data.AsSpan(_start + _offset, count).CopyTo(buffer.Span);
                _offset += count;
                _onBytesRead(count);
                return count;
            }

            public override int Read(byte[] buffer, int offset, int count) =>
                ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

            public override void Flush() { }

            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

            public override void SetLength(long value) => throw new NotSupportedException();

            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

            protected override void Dispose(bool disposing)
            {
                if (disposing && !_disposed)
                {
                    _disposed = true;
                    _onDisposed();
                }
                base.Dispose(disposing);
            }

            public override async ValueTask DisposeAsync()
            {
                if (!_disposed)
                {
                    _disposed = true;
                    _onDisposed();
                }
                await base.DisposeAsync().ConfigureAwait(false);
            }
        }
    }
}
