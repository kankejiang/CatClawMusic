using CatClawMusic.Core.Backup;

namespace CatClawMusic.Core.Abstractions;

/// <summary>备份/恢复入口。压缩包格式与 Android `BackupService` 对齐，可跨端交换。</summary>
public interface IBackupService
{
    string BackupDirectory { get; }
    Task<BackupFileInfo> CreateAsync(BackupItems items, IProgress<BackupProgress>? progress = null,
        CancellationToken ct = default);
    Task<IReadOnlyList<BackupFileInfo>> ListAsync(CancellationToken ct = default);
    Task RestoreAsync(string path, BackupItems items, IProgress<BackupProgress>? progress = null,
        CancellationToken ct = default);
}
