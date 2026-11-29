namespace CatClawMusic.Core.Abstractions;

public sealed record DownloadResult(bool Ok, string? FilePath, string? Error)
{
    /// <summary>远端总字节数；未知（无 Content-Length）时为 0。</summary>
    public long TotalBytes { get; init; }

    /// <summary>本次从断点续传的起点（0 = 从头下载），供界面区分「续传/新下」。</summary>
    public long ResumedFrom { get; init; }

    public static DownloadResult Fail(string error) => new(false, null, error);
}

/// <summary>下载目录的只读清单；IO 留在 Data 层，ViewModel 只拿展示记录。</summary>
public sealed record DownloadFileItem(string Name, string Path, long SizeBytes, long ModifiedTicks);

public interface IDownloadCatalog
{
    string Directory { get; }
    Task<IReadOnlyList<DownloadFileItem>> ListAsync(CancellationToken ct = default);
    Task<long> TotalBytesAsync(CancellationToken ct = default);
    Task<bool> DeleteAsync(string path, CancellationToken ct = default);
}

/// <summary>一次下载请求：远端 URL + 期望文件名（实现会清洗并补扩展名）。</summary>
public sealed record DownloadJob(string Url, string SuggestedName);

/// <summary>
/// 下载进度。<see cref="DownloadedBytes"/> 含断点续传前已落盘的部分，
/// <see cref="TotalBytes"/> 未知时为 -1，<see cref="ResumedFrom"/> 为本次续传起点。
/// </summary>
public sealed record DownloadProgress(string FileName, long DownloadedBytes, long TotalBytes, long ResumedFrom);

/// <summary>正在下载的条目快照，供界面显示「下载中」（并发上限外的任务不计入）。</summary>
public sealed record DownloadActivity(string FileName, long DownloadedBytes, long TotalBytes);

/// <summary>在线/远程曲目下载到本机 downloads 目录；单文件下载，不进入扫描队列。</summary>
public interface IDownloadService
{
    string Directory { get; }
    Task<DownloadResult> DownloadAsync(string url, string suggestedName, CancellationToken ct = default);
}

/// <summary>
/// 下载服务的扩展能力：HTTP Range 断点续传、并发闸门（可运行中调整上限）、每任务限速。
///
/// 刻意做成 <see cref="IDownloadService"/> 的子接口：现有调用方（网易云下载按钮等）
/// 仍然只依赖旧签名，装配换一个接口也不会破坏它们。
/// </summary>
public interface IDownloadManager : IDownloadService
{
    /// <summary>当前并发上限（1..5，默认 2）。</summary>
    int ConcurrentLimit { get; }

    /// <summary>当前每任务限速档位（KB/s，0 = 不限）。</summary>
    int SpeedLimitKbps { get; }

    /// <summary>调整并发上限；调高会立刻唤醒排队任务，调低不打断已在跑的任务。</summary>
    void SetConcurrentLimit(int value);

    /// <summary>调整限速档位；非档位值归 0（不限），下个数据块即生效。</summary>
    void SetSpeedLimitKbps(int kbps);

    /// <summary>正在下载的任务快照。</summary>
    IReadOnlyList<DownloadActivity> ActiveDownloads { get; }

    /// <summary>单任务下载（带进度回调与断点续传）。</summary>
    Task<DownloadResult> DownloadAsync(
        DownloadJob job,
        IProgress<DownloadProgress>? progress,
        CancellationToken ct = default);

    /// <summary>批量下载：受并发闸门约束，逐个失败不影响其余；返回顺序与入参一致。</summary>
    Task<IReadOnlyList<DownloadResult>> DownloadAllAsync(
        IReadOnlyList<DownloadJob> jobs,
        IProgress<DownloadProgress>? progress,
        CancellationToken ct = default);
}
