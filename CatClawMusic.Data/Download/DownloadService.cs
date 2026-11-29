using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Text.Json;
using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Download;

namespace CatClawMusic.Data.Download;

/// <summary>
/// 下载器：HTTP Range 断点续传 + 并发闸门 + 每任务限速，逐条对齐 Android
/// <c>core/download/RangeDownloader.kt</c> / <c>DownloadGate.kt</c> / <c>DownloadLimits.kt</c>。
///
/// 文件布局（与 Android 同构，另加一份断点元数据）：
/// <code>
/// downloads/&lt;目标名&gt;            完成品，最后一步原子改名得到
/// downloads/&lt;目标名&gt;.part       下载中/失败/取消留下的未完成体（保留供续传）
/// downloads/&lt;目标名&gt;.part.json  断点元数据：url / totalBytes / etag / lastModified / partBytes
/// </code>
///
/// 关键语义：
/// 1. 有 <c>.part</c> 就带 <c>Range: bytes=&lt;len&gt;-</c> 续；206 追加写；
/// 2. 服务器不认 Range（回 200）必须**先删 `.part`** 再从头写，否则拼出坏文件；
/// 3. 取消/出错保留 <c>.part</c>，只有「长度与总长一致」才改名落盘；
/// 4. 续传前用 ETag/Last-Modified 校验远端版本，换版本就清断点重下（Android 无此保护）。
/// </summary>
public sealed class DownloadService : IDownloadManager, IDisposable
{
    private const int BufferBytes = 81_920;
    private const int ProgressIntervalMs = 500;
    private const int MaxAttempts = 3;
    private const string CanceledMessage = "已取消";

    private static readonly JsonSerializerOptions MetadataJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly DownloadGate _gate;
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _fileGates = new();
    private readonly ConcurrentDictionary<string, DownloadActivity> _active = new();
    private int _speedKbps;

    public DownloadService(IAppPaths paths, HttpClient? http = null)
    {
        Directory = Path.Combine(paths.DataDirectory, "downloads");
        System.IO.Directory.CreateDirectory(Directory);
        _ownsHttp = http is null;
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        _gate = new DownloadGate();
    }

    public string Directory { get; }

    public int ConcurrentLimit => _gate.Limit;

    public int SpeedLimitKbps => Volatile.Read(ref _speedKbps);

    public IReadOnlyList<DownloadActivity> ActiveDownloads =>
        _active.Values.OrderBy(activity => activity.FileName, StringComparer.Ordinal).ToList();

    public void SetConcurrentLimit(int value) => _gate.SetLimit(value);

    public void SetSpeedLimitKbps(int kbps) =>
        Volatile.Write(ref _speedKbps, DownloadLimits.NormalizeSpeedKbps(kbps));

    public async Task<DownloadResult> DownloadAsync(
        string url,
        string suggestedName,
        CancellationToken ct = default)
    {
        try
        {
            return await DownloadCoreAsync(new DownloadJob(url, suggestedName), null, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return DownloadResult.Fail(CanceledMessage);
        }
    }

    public async Task<DownloadResult> DownloadAsync(
        DownloadJob job,
        IProgress<DownloadProgress>? progress,
        CancellationToken ct = default)
    {
        try
        {
            return await DownloadCoreAsync(job, progress, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return DownloadResult.Fail(CanceledMessage);
        }
    }

    /// <summary>批量下载：所有任务同时排队，由闸门决定谁真的开工；单个失败不影响其余。</summary>
    public async Task<IReadOnlyList<DownloadResult>> DownloadAllAsync(
        IReadOnlyList<DownloadJob> jobs,
        IProgress<DownloadProgress>? progress,
        CancellationToken ct = default)
    {
        if (jobs.Count == 0) return Array.Empty<DownloadResult>();

        var results = new DownloadResult[jobs.Count];
        var tasks = new Task[jobs.Count];
        for (int i = 0; i < jobs.Count; i++)
        {
            int index = i;
            tasks[i] = RunQueuedAsync(jobs[index], progress, results, index, ct);
        }
        await Task.WhenAll(tasks).ConfigureAwait(false);
        return results;
    }

    private async Task RunQueuedAsync(
        DownloadJob job,
        IProgress<DownloadProgress>? progress,
        DownloadResult[] results,
        int index,
        CancellationToken ct)
    {
        try
        {
            await _gate.AcquireAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            results[index] = DownloadResult.Fail(CanceledMessage);
            return;
        }

        try
        {
            if (ct.IsCancellationRequested)
            {
                results[index] = DownloadResult.Fail(CanceledMessage);
                return;
            }
            results[index] = await DownloadCoreAsync(job, progress, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            results[index] = DownloadResult.Fail(CanceledMessage);
        }
        catch (Exception ex)
        {
            results[index] = DownloadResult.Fail(ex.Message);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<DownloadResult> DownloadCoreAsync(
        DownloadJob job,
        IProgress<DownloadProgress>? progress,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(job.Url)) return DownloadResult.Fail("下载地址为空");

        (string url, string? authorization) = DownloadUrls.SplitCredentials(job.Url);
        string targetName = DownloadFiles.TargetName(job.SuggestedName, url);
        string targetPath = Path.Combine(Directory, targetName);
        string partPath = Path.Combine(Directory, DownloadFiles.PartName(targetName));
        string metaPath = Path.Combine(Directory, DownloadFiles.MetaName(targetName));

        // 同名任务串行：两个任务同时写一个 .part 会互相覆盖（Android 靠任务表去重）。
        SemaphoreSlim fileGate = _fileGates.GetOrAdd(targetName, _ => new SemaphoreSlim(1, 1));
        await fileGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await TransferWithRetryAsync(
                url, authorization, targetName, targetPath, partPath, metaPath, progress, ct)
                .ConfigureAwait(false);
        }
        finally
        {
            fileGate.Release();
        }
    }

    private async Task<DownloadResult> TransferWithRetryAsync(
        string url,
        string? authorization,
        string targetName,
        string targetPath,
        string partPath,
        string metaPath,
        IProgress<DownloadProgress>? progress,
        CancellationToken ct)
    {
        long resumeFrom = PartLength(partPath);
        ResumeMetadata? metadata = ReadMetadata(metaPath);
        if (DownloadResume.Decide(metadata, url, resumeFrom) == ResumeAction.StartOver)
        {
            TryDelete(partPath);
            TryDelete(metaPath);
            resumeFrom = 0;
            metadata = null;
        }

        string? lastError = null;
        for (int attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                return await TransferOnceAsync(
                    url, authorization, targetName, targetPath, partPath, metaPath,
                    resumeFrom, metadata, progress, ct).ConfigureAwait(false);
            }
            catch (RangeResetException)
            {
                // .part 与远端对不上（比远端长、起始偏移不符、远端换版本）：清干净从头来。
                TryDelete(partPath);
                TryDelete(metaPath);
                resumeFrom = 0;
                metadata = null;
                lastError = "服务器拒绝断点续传，已从头重试";
            }
            catch (TransientDownloadException ex)
            {
                // 网络掉线/5xx：保留 .part，下一轮带 Range 接着传。
                lastError = ex.Message;
                if (attempt == MaxAttempts) break;
                resumeFrom = PartLength(partPath);
                metadata = ReadMetadata(metaPath);
                await Task.Delay(TimeSpan.FromMilliseconds(200 * attempt), ct).ConfigureAwait(false);
            }
        }

        return DownloadResult.Fail(lastError ?? "下载失败");
    }

    private async Task<DownloadResult> TransferOnceAsync(
        string url,
        string? authorization,
        string targetName,
        string targetPath,
        string partPath,
        string metaPath,
        long resumeFrom,
        ResumeMetadata? metadata,
        IProgress<DownloadProgress>? progress,
        CancellationToken ct)
    {
        using HttpRequestMessage request = BuildRequest(url, authorization, resumeFrom);
        using HttpResponseMessage response = await SendAsync(request, ct).ConfigureAwait(false);

        int status = (int)response.StatusCode;
        string? etag = response.Headers.ETag?.ToString();
        string? lastModified = response.Content.Headers.LastModified?.ToString("R");
        long? contentLength = response.Content.Headers.ContentLength;

        bool resumed;
        long total;
        if (status == 206)
        {
            bool parsed = DownloadRanges.TryParseContentRange(
                response.Content.Headers.ContentRange?.ToString(), out long start, out long? rangeTotal);
            if (resumeFrom > 0)
            {
                if (!parsed || start != resumeFrom) throw new RangeResetException();
                if (!DownloadResume.IsSameRemoteVersion(metadata, etag, lastModified))
                    throw new RangeResetException();
            }
            resumed = resumeFrom > 0;
            total = DownloadRanges.TotalAfterResume(rangeTotal, contentLength, resumed ? resumeFrom : 0);
        }
        else if (status == 200)
        {
            // 服务器不认 Range：遗留的 .part 必须先清掉，否则会把它当成前缀拼出坏文件。
            if (resumeFrom > 0) TryDelete(partPath);
            resumed = false;
            total = DownloadRanges.TotalAfterResume(null, contentLength, 0);
        }
        else if (status == 416)
        {
            // .part 比远端还长（远端换过/上次写坏）：清断点，下一轮从头下。
            TryDelete(partPath);
            throw new RangeResetException();
        }
        else if (IsTransientStatus(status))
        {
            throw new TransientDownloadException($"下载 HTTP {status}");
        }
        else
        {
            return DownloadResult.Fail($"下载 HTTP {status}");
        }

        long written = resumed ? resumeFrom : 0;
        long sessionBase = written;
        var clock = Stopwatch.StartNew();
        long lastReportAt = 0;
        _active[targetName] = new DownloadActivity(targetName, written, total);

        try
        {
            await using (Stream input = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            await using (var output = new FileStream(
                partPath,
                resumed ? FileMode.Append : FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                BufferBytes,
                useAsync: true))
            {
                byte[] buffer = new byte[BufferBytes];
                while (true)
                {
                    ct.ThrowIfCancellationRequested();
                    int read = await input.ReadAsync(buffer.AsMemory(), ct).ConfigureAwait(false);
                    if (read <= 0) break;

                    await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    written += read;

                    // 限速按「本次会话」的写入量算：续传前那部分不是这两秒下的。
                    long bytesPerSecond = DownloadLimits.SpeedBytesPerSecond(Volatile.Read(ref _speedKbps));
                    long delay = DownloadLimits.ThrottleDelayMs(
                        written - sessionBase, clock.ElapsedMilliseconds, bytesPerSecond);
                    if (delay > 0) await Task.Delay(TimeSpan.FromMilliseconds(delay), ct).ConfigureAwait(false);

                    long now = clock.ElapsedMilliseconds;
                    if (now - lastReportAt < ProgressIntervalMs) continue;
                    lastReportAt = now;
                    Report(progress, targetName, written, total, resumed ? resumeFrom : 0);
                    _active[targetName] = new DownloadActivity(targetName, written, total);
                }

                await output.FlushAsync(ct).ConfigureAwait(false);
            }

            // 干净 EOF 不等于下完整：代理/服务器提前收尾时，只有比总长才发现文件被截断。
            if (!DownloadRanges.IsComplete(written, total))
            {
                WriteMetadata(metaPath, url, total, etag, lastModified, written);
                Report(progress, targetName, written, total, resumed ? resumeFrom : 0);
                return DownloadResult.Fail($"下载不完整: {written}/{total}") with
                {
                    TotalBytes = total > 0 ? total : 0,
                    ResumedFrom = resumed ? resumeFrom : 0,
                };
            }

            if (File.Exists(targetPath)) File.Delete(targetPath);
            File.Move(partPath, targetPath);
            TryDelete(metaPath);

            long finalTotal = total > 0 ? total : written;
            Report(progress, targetName, finalTotal, finalTotal, resumed ? resumeFrom : 0);
            return new DownloadResult(true, targetPath, null)
            {
                TotalBytes = finalTotal,
                ResumedFrom = resumed ? resumeFrom : 0,
            };
        }
        catch (OperationCanceledException)
        {
            // 取消：.part 原样留着，下次接着传（进度不清零，界面不会以为白下了）。
            PersistProgress(metaPath, partPath, url, total, etag, lastModified);
            Report(progress, targetName, written, total, resumed ? resumeFrom : 0);
            throw;
        }
        catch (IOException ex)
        {
            PersistProgress(metaPath, partPath, url, total, etag, lastModified);
            throw new TransientDownloadException("下载中断：" + ex.Message);
        }
        finally
        {
            _active.TryRemove(targetName, out _);
        }
    }

    private static HttpRequestMessage BuildRequest(string url, string? authorization, long from)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        string? range = DownloadRanges.HeaderValue(from);
        if (range is not null) request.Headers.TryAddWithoutValidation("Range", range);
        if (authorization is not null) request.Headers.TryAddWithoutValidation("Authorization", authorization);
        // Range 与传输压缩不能共存：要求服务器按原字节回，偏移才对得上。
        request.Headers.TryAddWithoutValidation("Accept-Encoding", "identity");
        return request;
    }

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        try
        {
            return await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct)
                .ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            throw new TransientDownloadException("下载请求失败：" + ex.Message);
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TransientDownloadException("下载超时");
        }
    }

    private static bool IsTransientStatus(int status) => status is 408 or 429 or >= 500 and < 600;

    private static void Report(
        IProgress<DownloadProgress>? progress,
        string fileName,
        long downloaded,
        long total,
        long resumedFrom) =>
        progress?.Report(new DownloadProgress(fileName, downloaded, total, resumedFrom));

    private static long PartLength(string partPath)
    {
        try
        {
            return File.Exists(partPath) ? new FileInfo(partPath).Length : 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    private static void PersistProgress(
        string metaPath,
        string partPath,
        string url,
        long total,
        string? etag,
        string? lastModified)
    {
        long partBytes = PartLength(partPath);
        if (partBytes > 0) WriteMetadata(metaPath, url, total, etag, lastModified, partBytes);
    }

    private static void WriteMetadata(
        string metaPath,
        string url,
        long total,
        string? etag,
        string? lastModified,
        long partBytes)
    {
        try
        {
            var metadata = new ResumeMetadata
            {
                Url = url,
                TotalBytes = total > 0 ? total : 0,
                ETag = etag,
                LastModified = lastModified,
                PartBytes = partBytes,
                UpdatedAtUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            };
            File.WriteAllText(metaPath, JsonSerializer.Serialize(metadata, MetadataJson));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            // 元数据只是续传的锦上添花；写不进去仍能按 .part 长度续传，不影响下载主流程。
        }
    }

    private static ResumeMetadata? ReadMetadata(string metaPath)
    {
        try
        {
            if (!File.Exists(metaPath)) return null;
            return JsonSerializer.Deserialize<ResumeMetadata>(File.ReadAllText(metaPath), MetadataJson);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 正在被别的任务占用就下次再清；这里失败不阻断主流程。
        }
    }

    public void Dispose()
    {
        if (_ownsHttp) _http.Dispose();
    }

    /// <summary>服务器给的断点与本地对不上，清断点后从头重来（重试一次）。</summary>
    private sealed class RangeResetException : Exception;

    /// <summary>可重试的传输失败（网络掉线、超时、5xx）：保留 .part 后用 Range 续传。</summary>
    private sealed class TransientDownloadException(string message) : Exception(message);
}
