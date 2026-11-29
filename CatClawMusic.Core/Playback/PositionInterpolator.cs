namespace CatClawMusic.Core.Playback;

/// <summary>
/// 把播放器粗粒度上报的位置插值成连续位置。
/// 播放器位置只在音频缓冲边界更新（约 22 次/秒），直接拿去驱动逐字歌词会一格一格跳；
/// 插值让每个 tick 的值都在前进，也避免 StateFlow 式的相同值去重吃掉帧。
/// </summary>
public sealed class PositionInterpolator
{
    private readonly Func<long> _nowMs;
    private long _anchorPos;
    private long _anchorAt;
    private long _lastRaw = long.MinValue;
    private bool _playing;
    private bool _started;

    public PositionInterpolator(Func<long>? nowMs = null)
    {
        _nowMs = nowMs ?? (() => Environment.TickCount64);
    }

    public long Sample(long rawMs, bool isPlaying)
    {
        long now = _nowMs();
        // 暂停/恢复时即使播放器原始位置没变，也要重新锚定；否则恢复播放会把暂停时长算进进度。
        if (!_started || rawMs != _lastRaw || isPlaying != _playing)
        {
            _anchorPos = rawMs;
            _anchorAt = now;
            _lastRaw = rawMs;
            _started = true;
        }
        _playing = isPlaying;
        return ValueAt(now);
    }

    public long ValueAt() => ValueAt(_nowMs());

    public long ValueAt(long now)
    {
        if (!_playing) return _anchorPos;
        long elapsed = Math.Max(0, now - _anchorAt);
        return _anchorPos + elapsed;
    }
}
