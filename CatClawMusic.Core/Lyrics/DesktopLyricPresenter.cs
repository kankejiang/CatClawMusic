namespace CatClawMusic.Core.Lyrics;

/// <summary>
/// 桌面歌词一次展示的快照：当前行/下一行（可含译文）、高亮进度、可见性、点击穿透与样式。
/// 由 <see cref="DesktopLyricPresenter.Build"/> 纯函数产出，WinUI 窗口只负责绑定与绘制。
/// </summary>
public sealed record DesktopLyricDisplay
{
    /// <summary>用户是否开启了桌面歌词（与窗口实际是否在场区分开）。</summary>
    public bool Visible { get; init; }

    /// <summary>锁定后窗口不吃鼠标、点击穿透到桌面（= <see cref="DesktopLyricSettings.Locked"/>）。</summary>
    public bool ClickThrough { get; init; }

    /// <summary>当前位置是否落在某一行上（false 表示还没到第一行或歌词全空）。</summary>
    public bool HasLine { get; init; }

    /// <summary>实际展示的行下标（当前行是空行时会回退到上一非空行）。</summary>
    public int CurrentIndex { get; init; } = -1;

    public string CurrentText { get; init; } = "";

    public string CurrentTranslation { get; init; } = "";

    /// <summary>双行模式的下一行文本；单行模式/最后一行恒为空。</summary>
    public string NextText { get; init; } = "";

    public string NextTranslation { get; init; } = "";

    /// <summary>当前行高亮进度（0..1，逐字填充；空行回退时通常是 1）。</summary>
    public double Progress { get; init; }

    public DesktopLyricLineMode LineMode { get; init; } = DesktopLyricLineMode.DoubleLine;

    public double FontSize { get; init; } = DesktopLyricSettings.DefaultFontSize;

    public string TextColor { get; init; } = DesktopLyricSettings.DefaultTextColor;

    public string HighlightColor { get; init; } = DesktopLyricSettings.DefaultHighlightColor;

    public double BackgroundOpacity { get; init; } = DesktopLyricSettings.DefaultBackgroundOpacity;

    public bool ShowNextLine => LineMode == DesktopLyricLineMode.DoubleLine;

    public static DesktopLyricDisplay Empty { get; } = new();

    internal static DesktopLyricDisplay EmptyFor(DesktopLyricSettings settings) => new()
    {
        Visible = settings.Enabled,
        ClickThrough = settings.Locked,
        LineMode = settings.LineMode,
        FontSize = settings.FontSize,
        TextColor = settings.TextColor,
        HighlightColor = settings.HighlightColor,
        BackgroundOpacity = settings.BackgroundOpacity,
    };
}

/// <summary>
/// 桌面歌词展示状态机（纯规则，无状态）：歌词行 + 播放位置 + 设置 → <see cref="DesktopLyricDisplay"/>。
///
/// 规则：
/// - 当前行 = 二分查找到的「最后一个 StartMs ≤ 位置」的行（O(log n)，复用 <see cref="LyricsState.FindLineIndex"/>）；
/// - 位置在第一行之前 → 无线（调用方保留上一帧，不闪空，对齐 Android <c>update</c> 的空行处理）；
/// - **空行不闪空**：当前行原文为空时回退到前面最近的非空行，进度按回退行算（通常是 1）；
/// - 双行模式的下一行跳过空行（取播放位置之后最近的非空行）；单行模式下一行恒为空；
///   最后一行没有下一行；seek 到中间直接按新位置重算，不依赖上一帧；
/// - 进度复用 <see cref="LyricFillCalculator"/> 的逐字填充（最后一行按 5s 窗口封顶）；
/// - 设置先 <see cref="DesktopLyricSettings.Normalize"/> 再使用（旧盘上越界值也能正确展示）。
/// </summary>
public static class DesktopLyricPresenter
{
    /// <summary>二分查找当前行下标；没有则 -1。</summary>
    public static int FindLineIndex(IReadOnlyList<LyricLine>? lines, long positionMs) =>
        lines is null || lines.Count == 0 ? -1 : LyricsState.FindLineIndex(lines, positionMs);

    /// <summary>构造一次展示快照。</summary>
    public static DesktopLyricDisplay Build(
        Lyrics? lyrics,
        long positionMs,
        DesktopLyricSettings? settings = null)
    {
        DesktopLyricSettings normalized = (settings ?? new DesktopLyricSettings()).Normalize();
        IReadOnlyList<LyricLine>? lines = lyrics?.Lines;
        int playbackIndex = FindLineIndex(lines, positionMs);
        if (playbackIndex < 0) return DesktopLyricDisplay.EmptyFor(normalized);

        // 空行不闪空：回退到前面最近的非空行
        int displayIndex = playbackIndex;
        while (displayIndex >= 0 && string.IsNullOrWhiteSpace(lines![displayIndex].Text))
        {
            displayIndex--;
        }
        if (displayIndex < 0) return DesktopLyricDisplay.EmptyFor(normalized);

        LyricLine current = lines![displayIndex];
        double progress = LyricFillCalculator.ComputeFillProgress(
            current, displayIndex, lines, positionMs);

        int nextIndex = FindNextNonBlankLine(lines!, playbackIndex);
        bool showNext = normalized.LineMode == DesktopLyricLineMode.DoubleLine && nextIndex >= 0;

        return new DesktopLyricDisplay
        {
            Visible = normalized.Enabled,
            ClickThrough = normalized.Locked,
            HasLine = true,
            CurrentIndex = displayIndex,
            CurrentText = current.Text,
            CurrentTranslation = current.Translation ?? "",
            NextText = showNext ? lines![nextIndex].Text : "",
            NextTranslation = showNext ? lines![nextIndex].Translation ?? "" : "",
            Progress = double.IsNaN(progress) ? 0 : Math.Clamp(progress, 0, 1),
            LineMode = normalized.LineMode,
            FontSize = normalized.FontSize,
            TextColor = normalized.TextColor,
            HighlightColor = normalized.HighlightColor,
            BackgroundOpacity = normalized.BackgroundOpacity,
        };
    }

    /// <summary>播放位置之后最近的非空行（跳过空行/纯空白行）；没有则 -1。</summary>
    public static int FindNextNonBlankLine(IReadOnlyList<LyricLine> lines, int afterIndex)
    {
        if (lines is null || lines.Count == 0) return -1;
        for (int i = Math.Max(afterIndex, -1) + 1; i < lines.Count; i++)
        {
            if (!string.IsNullOrWhiteSpace(lines[i].Text)) return i;
        }
        return -1;
    }
}
