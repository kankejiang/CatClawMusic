namespace CatClawMusic.Core.Diagnostics;

/// <summary>
/// 崩溃前日志的定长环形缓冲，对齐 Android <c>core/diagnostic/AppLog.kt</c> 的
/// <c>RING_CAPACITY = 200</c> 语义：**不落盘**、只占内存，所以可以一直开着；
/// 崩溃时由诊断包/崩溃报告取最近若干行（Android <c>CrashReportRules</c> 取它）。
///
/// Windows 现状：崩溃处理只写异常本身（<c>%TEMP%\CatClawMusic\last-crash.log</c>），
/// 没有「崩溃前最后几行日志」；本轮补这个纯数据结构，Data 层把
/// <see cref="DiagnosticLogRules.Format"/> 的结果 Append 进来即可。
/// 线程安全（日志可能从任意线程写入，崩溃处理器可能并发读取快照）。
/// </summary>
public sealed class DiagnosticRingBuffer
{
    /// <summary>默认容量（Android <c>AppLog.RING_CAPACITY</c>）：200 行足够覆盖一次崩溃前的上下文。</summary>
    public const int DefaultCapacity = 200;

    private readonly object _gate = new();
    private readonly Queue<string> _lines;

    public DiagnosticRingBuffer(int capacity = DefaultCapacity)
    {
        Capacity = capacity > 0 ? capacity : DefaultCapacity;
        _lines = new Queue<string>(Capacity);
    }

    /// <summary>容量（构造时钳到正数，<=0 用默认值）。</summary>
    public int Capacity { get; }

    public int Count
    {
        get
        {
            lock (_gate) return _lines.Count;
        }
    }

    /// <summary>追加一行；空白行忽略（不占容量）。超过容量时丢最旧的。</summary>
    public void Append(string? line)
    {
        if (string.IsNullOrWhiteSpace(line)) return;

        lock (_gate)
        {
            _lines.Enqueue(line);
            while (_lines.Count > Capacity) _lines.Dequeue();
        }
    }

    /// <summary>
    /// 取最近 <paramref name="limit"/> 行（**旧→新**，与写入顺序一致；调用方拿来做崩溃附件）。
    /// <paramref name="limit"/> <= 0 时返回空列表。
    /// </summary>
    public IReadOnlyList<string> Recent(int limit = int.MaxValue)
    {
        if (limit <= 0) return Array.Empty<string>();

        lock (_gate)
        {
            int skip = Math.Max(0, _lines.Count - limit);
            return _lines.Skip(skip).ToList();
        }
    }

    public void Clear()
    {
        lock (_gate) _lines.Clear();
    }
}
