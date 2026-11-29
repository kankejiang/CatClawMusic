namespace CatClawMusic.Core.Lyrics;

/// <summary>二分找当前行 + 逐字进度，播放页/全屏页/桌面歌词共用。</summary>
public static class LyricsState
{
    /// <summary>二分找最后一条 StartMs ≤ position 的行；没有则 -1。</summary>
    public static int FindLineIndex(IReadOnlyList<LyricLine> lines, long positionMs)
    {
        if (lines.Count == 0) return -1;
        int low = 0, high = lines.Count - 1, result = -1;
        while (low <= high)
        {
            int mid = (low + high) >>> 1;
            if (lines[mid].StartMs <= positionMs)
            {
                result = mid;
                low = mid + 1;
            }
            else
            {
                high = mid - 1;
            }
        }
        return result;
    }

    public static LyricPresentation? Present(Lyrics? lyrics, long positionMs, bool lineMode = false)
    {
        if (lyrics is null || lyrics.Lines.Count == 0) return null;
        int index = FindLineIndex(lyrics.Lines, positionMs);
        if (index < 0) return null;
        var line = lyrics.Lines[index];
        return new LyricPresentation(
            index,
            line,
            LyricFillCalculator.ComputeFillProgress(line, index, lyrics.Lines, positionMs, lineMode),
            index + 1 < lyrics.Lines.Count ? lyrics.Lines[index + 1] : null);
    }
}
