using System.Collections.Concurrent;
using CatClawMusic.Core.Diagnostics;

namespace CatClawMusic.Data.Diagnostics;

/// <summary>
/// 进程级「最近日志环」注册表（容量 200，语义见 <see cref="DiagnosticRingBuffer"/>）：
/// <see cref="DiagnosticService"/> 按日志目录写入，<see cref="DiagnosticPackageService"/> 按同一目录读出来
/// 附成 <c>recent-log.txt</c>（崩溃时最后 200 行最有用）。
///
/// 以日志目录为键而不是全局单例：多份 <see cref="IAppPaths"/>（测试、多个数据目录）互不串日志。
/// </summary>
internal static class DiagnosticLogRing
{
    /// <summary>环容量（Android <c>AppLog.RING_CAPACITY</c>）。</summary>
    public const int Capacity = DiagnosticRingBuffer.DefaultCapacity;

    /// <summary>诊断包里「最近日志」的条目名（与 trace.log 等并列的附加条目）。</summary>
    public const string RecentLogEntryName = "recent-log.txt";

    private static readonly ConcurrentDictionary<string, DiagnosticRingBuffer> Rings =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>取（必要时创建）该日志目录对应的最近日志环。</summary>
    public static DiagnosticRingBuffer ForDirectory(string? logsDirectory) =>
        Rings.GetOrAdd(Normalize(logsDirectory), _ => new DiagnosticRingBuffer(Capacity));

    private static string Normalize(string? directory)
    {
        if (string.IsNullOrWhiteSpace(directory)) return "";
        try { return Path.GetFullPath(directory); }
        catch (Exception) { return directory; }
    }
}
