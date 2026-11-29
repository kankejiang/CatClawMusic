namespace CatClawMusic.Core.Abstractions;

/// <summary>
/// 诊断包导出结果。失败用 <see cref="Error"/> 表达（不抛异常），取消仍按 .NET 约定抛
/// <see cref="OperationCanceledException"/>。
/// </summary>
public sealed record DiagnosticPackageResult(
    string? ZipPath = null,
    string? Error = null,
    int EntryCount = 0,
    long TotalBytes = 0,
    bool CrashIncluded = false)
{
    public bool IsSuccess => Error is null && !string.IsNullOrEmpty(ZipPath);

    public static DiagnosticPackageResult Ok(
        string zipPath,
        int entryCount,
        long totalBytes,
        bool crashIncluded) =>
        new(zipPath, null, entryCount, totalBytes, crashIncluded);

    public static DiagnosticPackageResult Fail(string error) => new(null, error);
}

/// <summary>
/// 一键导出诊断包：把本机日志（trace/崩溃/应用日志）与系统摘要写进一个 zip，供用户反馈时附带。
/// 契约：失败返回 <see cref="DiagnosticPackageResult.Error"/>，不抛；缺失日志不失败（清单标注「无」）。
/// </summary>
public interface IDiagnosticPackageService
{
    /// <summary>
    /// 生成 zip 并返回其完整路径。<paramref name="ct"/> 取消时抛
    /// <see cref="OperationCanceledException"/>，其余异常收敛成 <see cref="DiagnosticPackageResult.Error"/>。
    /// </summary>
    Task<DiagnosticPackageResult> ExportAsync(CancellationToken ct = default);
}
