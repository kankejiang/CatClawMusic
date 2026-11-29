using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Download;

namespace CatClawMusic.Data.Download;

/// <summary>
/// 下载目录清单实现；所有磁盘 IO 留在 Data 层。
///
/// 列表只展示**完成品**：<c>.part</c> / <c>.part.json</c> 是断点续传的中间产物，
/// 列出来会被当成"半截歌曲"；但占用体积仍按目录内全部文件算，否则"已用空间"会少算。
/// </summary>
public sealed class DownloadCatalog : IDownloadCatalog
{
    public DownloadCatalog(IAppPaths paths)
    {
        Directory = Path.Combine(paths.DataDirectory, "downloads");
        System.IO.Directory.CreateDirectory(Directory);
    }

    public string Directory { get; }

    public Task<IReadOnlyList<DownloadFileItem>> ListAsync(CancellationToken ct = default)
        => Task.Run<IReadOnlyList<DownloadFileItem>>(() =>
        {
            var items = System.IO.Directory
                .EnumerateFiles(Directory, "*", SearchOption.TopDirectoryOnly)
                .Where(path => !DownloadFiles.IsInternalArtifact(Path.GetFileName(path)))
                .Select(path => new FileInfo(path))
                .OrderByDescending(info => info.LastWriteTimeUtc)
                .Select(info => new DownloadFileItem(
                    info.Name,
                    info.FullName,
                    info.Length,
                    info.LastWriteTimeUtc.Ticks))
                .ToList();
            return items;
        }, ct);

    /// <summary>目录内全部文件的占用（含未完成的 <c>.part</c>，那才是真实磁盘占用）。</summary>
    public Task<long> TotalBytesAsync(CancellationToken ct = default)
        => Task.Run(() => System.IO.Directory
            .EnumerateFiles(Directory, "*", SearchOption.TopDirectoryOnly)
            .Sum(path => new FileInfo(path).Length), ct);

    public Task<bool> DeleteAsync(string path, CancellationToken ct = default)
        => Task.Run(() =>
        {
            try
            {
                if (File.Exists(path)) File.Delete(path);
                return true;
            }
            catch
            {
                return false;
            }
        }, ct);
}
