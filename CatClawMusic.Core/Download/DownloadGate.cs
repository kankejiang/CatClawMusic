namespace CatClawMusic.Core.Download;

/// <summary>
/// 下载并发闸门 —— 逐条对齐 Android <c>core/download/DownloadGate.kt</c>。
///
/// 为什么不用 <see cref="SemaphoreSlim"/> 了事：许可是一次性的，而这里的上限可以在运行中调
/// （设置页那个滑杆）。把上限调高时，正排着队的任务必须**立刻**开工；调低时则只能等已在跑的
/// 任务自然结束，不能去打断它们 —— 这两条不对称的语义用「显式计数 + 等待队列」写出来才不会含糊。
///
/// 名额只有两种去向：新任务直接占，或从队首移交给一个等待者。所以 <see cref="Release"/> 里
/// **要么**唤醒一个等待者（名额转移，计数不变），**要么**把计数减一，两件事只做一件。
/// </summary>
public sealed class DownloadGate
{
    /// <summary>与 Android <c>DEFAULT_CONCURRENT</c> 同值。</summary>
    public const int DefaultConcurrent = 2;

    public const int MinConcurrent = 1;
    public const int MaxConcurrent = 5;

    private readonly object _lock = new();
    private readonly Queue<TaskCompletionSource<bool>> _waiters = new();
    private int _active;
    private int _limit;

    public DownloadGate(int limit = DefaultConcurrent) => _limit = ClampConcurrent(limit);

    /// <summary>夹取到 [<see cref="MinConcurrent"/>, <see cref="MaxConcurrent"/>]。</summary>
    public static int ClampConcurrent(int value) => Math.Clamp(value, MinConcurrent, MaxConcurrent);

    public int Limit
    {
        get { lock (_lock) return _limit; }
    }

    /// <summary>已发出的名额数（含正在跑的任务）。</summary>
    public int Active
    {
        get { lock (_lock) return _active; }
    }

    /// <summary>排队等名额的任务数。</summary>
    public int Waiting
    {
        get { lock (_lock) return _waiters.Count; }
    }

    /// <summary>取一个名额；取不到就在队列里等。取消时抛出且不占用名额。</summary>
    public async Task AcquireAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        TaskCompletionSource<bool> waiter;
        lock (_lock)
        {
            if (_active < _limit)
            {
                _active++;
                return;
            }
            waiter = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _waiters.Enqueue(waiter);
        }

        try
        {
            await waiter.Task.WaitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // 两种可能：还在排队（标记取消，之后 Release 遇到它会丢掉名额），
            // 或已经被授予名额（名额已转移，必须交还，否则漏一个并发槽位）。
            if (!waiter.TrySetCanceled(ct) && waiter.Task.IsCompletedSuccessfully)
                Release();
            throw;
        }
    }

    /// <summary>交还名额：有人等着就移交给队首（计数不变），没人等才真的减一。</summary>
    public void Release()
    {
        while (true)
        {
            TaskCompletionSource<bool>? next;
            lock (_lock)
            {
                if (_waiters.Count == 0)
                {
                    if (_active > 0) _active--;
                    return;
                }
                next = _waiters.Dequeue(); // 名额移交给它，_active 不变
            }

            if (next.TrySetResult(true)) return;
            // 该等待者已取消：名额没人接，回到循环让给下一个或真正归还。
        }
    }

    /// <summary>调整上限。调高会立刻唤醒相应数量的等待者；调低不会打断已在跑的任务。</summary>
    public void SetLimit(int value)
    {
        lock (_lock) _limit = ClampConcurrent(value);
        Drain();
    }

    private void Drain()
    {
        while (true)
        {
            TaskCompletionSource<bool>? next;
            lock (_lock)
            {
                if (_active >= _limit || _waiters.Count == 0) return;
                _active++;
                next = _waiters.Dequeue();
            }

            if (!next.TrySetResult(true))
            {
                // 等待者已取消：名额退回，继续尝试唤醒后面的。
                lock (_lock) _active--;
            }
        }
    }
}
