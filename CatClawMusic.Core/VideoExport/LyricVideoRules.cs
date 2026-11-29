using CatClawMusic.Core.Download;
using CatClawMusic.Core.Lyrics;

namespace CatClawMusic.Core.VideoExport;

/// <summary>歌词视频画布比例。</summary>
public enum LyricVideoAspect
{
    /// <summary>竖屏 9:16（1080×1920，Android 分享面板的默认）。</summary>
    Portrait9x16 = 0,

    /// <summary>方形 1:1（1080×1080）。</summary>
    Square1x1 = 1,

    /// <summary>横屏 16:9（1920×1080）。</summary>
    Landscape16x9 = 2,
}

/// <summary>文本对齐方式（Android 布局里歌词/标题左对齐、品牌居中）。</summary>
public enum LyricVideoTextAlign
{
    Left = 0,
    Center = 1,
}

/// <summary>画布像素尺寸。</summary>
public readonly record struct CanvasSize(int Width, int Height);

/// <summary>矩形（左上角 + 宽高，单位像素；渲染侧直接映射到 Win2D 矩形）。</summary>
public readonly record struct LayoutRect(double X, double Y, double Width, double Height)
{
    public double Right => X + Width;

    public double Bottom => Y + Height;

    public double CenterX => X + Width / 2;

    public double CenterY => Y + Height / 2;
}

/// <summary>一行歌词在成片里的可见区间（时间已是成片坐标，含片头偏移）。</summary>
public sealed record LyricVideoSegment(
    int LineIndex,
    long StartMs,
    long EndMs,
    string Text,
    string Translation,
    string NextText)
{
    public long DurationMs => Math.Max(0, EndMs - StartMs);
}

/// <summary>时间轴：总时长 + 片头/片尾边界 + 逐行区间。渲染侧按帧查 <see cref="LyricVideoTimeline.Segments"/>。</summary>
public sealed record LyricVideoTimeline(
    long TotalDurationMs,
    long IntroEndMs,
    long OutroStartMs,
    long SourceStartMs,
    IReadOnlyList<LyricVideoSegment> Segments,
    bool HasLyrics);

/// <summary>布局：封面/标题/艺术家/歌词视口/进度条矩形 + 字号与行距（已按画布缩放）。</summary>
public sealed record LyricVideoLayout(
    CanvasSize Canvas,
    LayoutRect Cover,
    LayoutRect Title,
    LayoutRect Artist,
    LayoutRect LyricViewport,
    LayoutRect ProgressTrack,
    double LyricFontSize,
    double TitleFontSize,
    double ArtistFontSize,
    double BrandFontSize,
    double LineGap,
    double LineHeight,
    double LyricMaxWidth,
    double BrandBaselineFromBottom,
    LyricVideoTextAlign LyricAlign,
    LyricVideoTextAlign TitleAlign,
    LyricVideoTextAlign BrandAlign);

/// <summary>H.264 + AAC 编码参数（渲染侧交给 Media Foundation SinkWriter / MFT）。</summary>
public sealed record LyricVideoEncoding(
    int Width,
    int Height,
    int Fps,
    int H264BitrateKbps,
    int AudioBitrateKbps,
    int AudioSampleRateHz,
    int AudioChannels)
{
    public string VideoCodec => "H.264";
    public string AudioCodec => "AAC-LC";
}

/// <summary>
/// 歌词视频导出的**纯规则**（画布/时间轴/布局/换行/文件名/编码参数/进度）。
/// 口径来自 Android <c>ui/share/LyricVideoExporter.kt</c>（1080×1920 / 30fps / 12 Mbps / AAC 192kbps，
/// 歌词字号 69.1、左右留白 79.9、歌词视口 230..1650、进度条 y=1691），桌面端额外补了方形/横屏预设与
/// 「片头/片尾余量、单行最长 10s、总时长上限 180s」——Android 由分享面板限制 5..30s 且只做竖屏。
/// 全部无 IO、无 Win2D 引用，供 WinUI 渲染层（Win2D + MediaFoundation SinkWriter）直接消费。
/// </summary>
public static class LyricVideoRules
{
    /// <summary>帧率（与 Android 一致）。</summary>
    public const int Fps = 30;

    /// <summary>成片最短时长（Android 分享面板下限 5s）。</summary>
    public const long MinDurationMs = 5_000;

    /// <summary>成片默认最长时长（Windows 规则：超过就裁；Android 面板只有 30s 选项）。</summary>
    public const long DefaultMaxDurationMs = 180_000;

    /// <summary>片头封面/标题展示时长。</summary>
    public const long IntroMs = 1_200;

    /// <summary>片尾余量（最后一行唱完后留白，避免瞬间黑屏）。</summary>
    public const long OutroMs = 1_200;

    /// <summary>单行歌词最长展示时长（空档很大时不让一句歌词挂几分钟）。</summary>
    public const long MaxLineDurationMs = 10_000;

    /// <summary>视频码率（kbps）：竖屏沿用 Android 的 12 Mbps；方形/横屏按像素量下调。</summary>
    public const int PortraitBitrateKbps = 12_000;
    public const int SquareBitrateKbps = 8_000;
    public const int LandscapeBitrateKbps = 10_000;

    /// <summary>音频 AAC 参数（与 Android 一致：192kbps；桌面固定 44.1kHz 双声道，Android 跟随源采样率）。</summary>
    public const int AudioBitrateKbps = 192;
    public const int AudioSampleRateHz = 44_100;
    public const int AudioChannels = 2;

    // ── 设计基准（1080×1920，取自 Android LyricVideoExporter 的常量）──
    public const double BaseWidth = 1080;
    public const double BaseHeight = 1920;
    public const double BaseSidePad = 79.9;
    public const double BaseCoverTop = 77.8;
    public const double BaseCoverSize = 103.7;
    public const double BaseCoverRadius = 14;
    public const double BaseTitleFontSize = 38.9;
    public const double BaseArtistFontSize = 29.2;
    public const double BaseLyricFontSize = 69.1;
    public const double BaseLyricX = 79.9;
    public const double BaseLyricMaxWidth = 920;
    public const double BaseLineGap = 26;
    public const double BaseViewportTop = 230;
    public const double BaseViewportHeight = 1_420;
    public const double BaseProgressY = 1_691;
    public const double BaseProgressHeight = 5.4;
    public const double BaseBrandFontSize = 44;
    public const double BaseBrandBottomMargin = 54;
    public const double BaseLineSpacingMultiplier = 1.42;

    /// <summary>配色（Android <c>ShareArt.kt</c> 的米白系；渲染侧直接解析 #AARRGGBB）。</summary>
    public const string CreamColor = "#FFF7E3C8";
    public const string CreamDimColor = "#8CF7E3C8";
    public const string CreamFaintColor = "#57F7E3C8";
    public const string CreamLineColor = "#38F7E3C8";
    public const string ProgressHighlightColor = "#FFFFD9A8";
    public const string BackgroundFallbackTop = "#FF2A1E15";
    public const string BackgroundFallbackBottom = "#FF140F0B";

    // ────────────────────────── 画布 / 编码 ──────────────────────────

    /// <summary>预设画布尺寸（全部偶数，H.264 编码要求宽高为偶数）。</summary>
    public static CanvasSize Canvas(LyricVideoAspect aspect) => aspect switch
    {
        LyricVideoAspect.Square1x1 => new CanvasSize(1080, 1080),
        LyricVideoAspect.Landscape16x9 => new CanvasSize(1920, 1080),
        _ => new CanvasSize(1080, 1920),
    };

    /// <summary>自定义尺寸的偶数对齐（向下取偶，最小 2）。</summary>
    public static CanvasSize EnsureEven(CanvasSize size) =>
        new(Math.Max(2, size.Width & ~1), Math.Max(2, size.Height & ~1));

    /// <summary>编码参数：分辨率 + 30fps + H.264 码率 + AAC 192kbps。</summary>
    public static LyricVideoEncoding Encoding(LyricVideoAspect aspect)
    {
        CanvasSize canvas = Canvas(aspect);
        int bitrate = aspect switch
        {
            LyricVideoAspect.Square1x1 => SquareBitrateKbps,
            LyricVideoAspect.Landscape16x9 => LandscapeBitrateKbps,
            _ => PortraitBitrateKbps,
        };
        return new LyricVideoEncoding(
            canvas.Width,
            canvas.Height,
            Fps,
            bitrate,
            AudioBitrateKbps,
            AudioSampleRateHz,
            AudioChannels);
    }

    /// <summary>粗估成片体积：<c>(视频+音频 kbps) × 125 × 时长秒 × 1.02</c>（2% 容器开销）。</summary>
    public static long EstimateSizeBytes(LyricVideoEncoding encoding, long durationMs)
    {
        if (durationMs <= 0) return 0;
        double bytes = (encoding.H264BitrateKbps + encoding.AudioBitrateKbps) * 125.0 * (durationMs / 1000.0);
        return (long)Math.Round(bytes * 1.02);
    }

    /// <summary>总帧数（向上取整；至少 1 帧）。</summary>
    public static int FrameCount(long durationMs) =>
        durationMs <= 0 ? 1 : Math.Max(1, (int)Math.Ceiling(durationMs / 1000.0 * Fps));

    /// <summary>编码进度（0..1）；总帧数非正返回 0。</summary>
    public static double ProgressFraction(int encodedFrames, int totalFrames)
    {
        if (totalFrames <= 0) return 0;
        return Math.Clamp(encodedFrames / (double)totalFrames, 0, 1);
    }

    // ────────────────────────── 时间轴 ──────────────────────────

    /// <summary>
    /// 构建时间轴。
    /// </summary>
    /// <param name="lines">完整歌词（按时间排序；空行自动跳过）。</param>
    /// <param name="songDurationMs">歌曲时长；&lt;=0 时按最后一行 + <see cref="MinDurationMs"/> 估算。</param>
    /// <param name="requestedStartMs">期望起点（会吸附到该位置所在行/前一行行的起点，与 Android <c>resolveStart</c> 一致）。</param>
    /// <param name="maxDurationMs">时长上限（默认 <see cref="DefaultMaxDurationMs"/>）。</param>
    public static LyricVideoTimeline BuildTimeline(
        IReadOnlyList<LyricLine>? lines,
        long songDurationMs,
        long requestedStartMs = 0,
        long maxDurationMs = DefaultMaxDurationMs)
    {
        long maxDuration = maxDurationMs >= MinDurationMs ? maxDurationMs : DefaultMaxDurationMs;

        // 1) 过滤空行（保留原始下标用于进度计算）
        var visible = new List<(int Index, LyricLine Line)>();
        if (lines is not null)
        {
            for (int i = 0; i < lines.Count; i++)
            {
                if (!string.IsNullOrWhiteSpace(lines[i].Text)) visible.Add((i, lines[i]));
            }
        }

        if (visible.Count == 0)
        {
            long idle = Math.Min(maxDuration, Math.Max(MinDurationMs, songDurationMs));
            return new LyricVideoTimeline(idle, Math.Min(IntroMs, idle), Math.Max(0, idle - OutroMs), 0,
                Array.Empty<LyricVideoSegment>(), HasLyrics: false);
        }

        // 2) 起点吸附：不晚于期望位置的最后一行起点；早于首行则从首行开始
        long firstStart = Math.Max(0, visible[0].Line.StartMs);
        long requested = Math.Max(0, requestedStartMs);
        long sourceStart = firstStart;
        if (requested > firstStart)
        {
            foreach ((int _, LyricLine line) in visible)
            {
                long start = Math.Max(0, line.StartMs);
                if (start <= requested) sourceStart = start;
                else break;
            }
        }

        // 3) 内容跨度：优先用歌曲时长，缺失时用最后一行 + 最短时长
        long lastLineStart = Math.Max(0, visible[^1].Line.StartMs);
        long songEnd = songDurationMs > 0
            ? Math.Max(songDurationMs, lastLineStart + MinDurationMs)
            : lastLineStart + MinDurationMs;
        long contentSpan = Math.Clamp(songEnd - sourceStart, 0, maxDuration - IntroMs - OutroMs);
        if (contentSpan < MinDurationMs) contentSpan = Math.Min(MinDurationMs, maxDuration);

        long total = Math.Clamp(IntroMs + contentSpan + OutroMs, MinDurationMs, maxDuration);
        long introEnd = Math.Min(IntroMs, total);
        long outroStart = Math.Max(introEnd, total - OutroMs);

        // 4) 逐行区间：起点在 [sourceStart, sourceStart+contentSpan) 内的行才进成片
        var segments = new List<LyricVideoSegment>();
        long contentEndSong = sourceStart + contentSpan;
        for (int i = 0; i < visible.Count; i++)
        {
            (int lineIndex, LyricLine line) = visible[i];
            long lineStart = Math.Max(0, line.StartMs);
            if (lineStart < sourceStart || lineStart >= contentEndSong) continue;

            long nextStart = i + 1 < visible.Count
                ? Math.Max(0, visible[i + 1].Line.StartMs)
                : contentEndSong;
            long lineEnd = Math.Min(
                Math.Min(nextStart, lineStart + MaxLineDurationMs),
                contentEndSong);

            long videoStart = introEnd + (lineStart - sourceStart);
            long videoEnd = Math.Min(outroStart, introEnd + (lineEnd - sourceStart));
            if (videoEnd <= videoStart) continue;

            string nextText = i + 1 < visible.Count ? visible[i + 1].Line.Text : "";
            segments.Add(new LyricVideoSegment(
                lineIndex,
                videoStart,
                videoEnd,
                line.Text,
                line.Translation ?? "",
                nextText));
        }

        // 起点吸附到的行可能被上限裁掉（极端情况：起点在最后一行之后），此时保留空时间轴
        if (segments.Count == 0)
        {
            return new LyricVideoTimeline(total, introEnd, outroStart, sourceStart,
                Array.Empty<LyricVideoSegment>(), HasLyrics: false);
        }

        return new LyricVideoTimeline(total, introEnd, outroStart, sourceStart, segments, HasLyrics: true);
    }

    /// <summary>按帧时间找当前行（要求 segments 按 StartMs 升序，BuildTimeline 的输出即满足）；片头/片尾/行间空档返回 null（渲染侧保留上一帧文本）。</summary>
    public static LyricVideoSegment? FindSegment(IReadOnlyList<LyricVideoSegment>? segments, long timeMs)
    {
        if (segments is null || segments.Count == 0) return null;

        int low = 0;
        int high = segments.Count - 1;
        while (low <= high)
        {
            int mid = (low + high) >>> 1;
            LyricVideoSegment segment = segments[mid];
            if (timeMs < segment.StartMs)
            {
                high = mid - 1;
            }
            else if (timeMs >= segment.EndMs)
            {
                low = mid + 1;
            }
            else
            {
                return segment;
            }
        }
        return null;
    }

    /// <summary>某行在 <paramref name="timeMs"/> 的逐字填充进度（0..1，按该行可见区间线性）。</summary>
    public static double FillProgress(LyricVideoSegment segment, long timeMs)
    {
        if (segment.EndMs <= segment.StartMs) return 1;
        return Math.Clamp((timeMs - segment.StartMs) / (double)segment.DurationMs, 0, 1);
    }

    // ────────────────────────── 布局 ──────────────────────────

    /// <summary>按预设画布计算布局（基准 1080×1920 等比缩放）。</summary>
    public static LyricVideoLayout Layout(LyricVideoAspect aspect) => Layout(Canvas(aspect));

    /// <summary>
    /// 按任意画布计算布局：
    /// 水平/垂直方向各自按基准比例缩放矩形，字号取两方向较小的缩放比（保证方形/横屏不爆字），
    /// 所有矩形都落在画布内。
    /// </summary>
    public static LyricVideoLayout Layout(CanvasSize canvas)
    {
        CanvasSize size = EnsureEven(canvas);
        double h = size.Width / BaseWidth;
        double v = size.Height / BaseHeight;
        double scale = Math.Min(h, v);

        double sidePad = BaseSidePad * h;
        double coverTop = BaseCoverTop * v;
        double coverSize = BaseCoverSize * scale;
        var cover = new LayoutRect(sidePad, coverTop, coverSize, coverSize);

        double titleFont = BaseTitleFontSize * scale;
        double artistFont = BaseArtistFontSize * scale;
        double textX = Math.Min(size.Width - sidePad, cover.Right + 30 * h);
        double textWidth = Math.Max(1, size.Width - sidePad - textX);
        double titleHeight = titleFont * 1.25;
        double artistHeight = artistFont * 1.25;
        double blockHeight = titleHeight + 5 * v + artistHeight;
        double blockTop = cover.Y + Math.Max(0, (cover.Height - blockHeight) / 2);
        var title = new LayoutRect(textX, blockTop, textWidth, titleHeight);
        var artist = new LayoutRect(textX, blockTop + titleHeight + 5 * v, textWidth, artistHeight);

        double lyricFont = BaseLyricFontSize * scale;
        double lineGap = BaseLineGap * scale;
        double viewportTop = BaseViewportTop * v;
        double viewportHeight = Math.Max(1, Math.Min(size.Height - viewportTop, BaseViewportHeight * v));
        double lyricX = Math.Min(BaseLyricX * h, size.Width / 2);
        double lyricWidth = Math.Min(BaseLyricMaxWidth * h, size.Width - 2 * sidePad);
        var viewport = new LayoutRect(Math.Max(0, lyricX), viewportTop, Math.Max(1, lyricWidth), viewportHeight);

        double progressY = Math.Min(size.Height - 1, BaseProgressY * v);
        double progressHeight = Math.Max(1, BaseProgressHeight * scale);
        var progress = new LayoutRect(
            sidePad,
            Math.Max(0, progressY),
            Math.Max(1, size.Width - 2 * sidePad),
            progressHeight);

        return new LyricVideoLayout(
            size,
            cover,
            title,
            artist,
            viewport,
            progress,
            lyricFont,
            titleFont,
            artistFont,
            BaseBrandFontSize * scale,
            lineGap,
            lyricFont * BaseLineSpacingMultiplier,
            Math.Max(1, viewport.Width),
            BaseBrandBottomMargin * v,
            LyricVideoTextAlign.Left,
            LyricVideoTextAlign.Left,
            LyricVideoTextAlign.Center);
    }

    // ────────────────────────── 换行 ──────────────────────────

    /// <summary>
    /// 近似字形宽度（以字号为 1em）：CJK/假名/谚文/全角 = 1.0em，拉丁字母数字 = 0.55em，
    /// 空格/半角标点 = 0.35em，其它（变音符/西里尔等）= 0.6em。
    /// </summary>
    public static double EstimateTextWidth(string? text, double fontSize)
    {
        if (string.IsNullOrEmpty(text) || fontSize <= 0) return 0;
        double em = 0;
        foreach (char c in text)
        {
            if (c == '\n' || c == '\r') continue;
            em += CharWidthEm(c);
        }
        return em * fontSize;
    }

    /// <summary>
    /// 按近似宽度折行（先按显式换行拆段，再逐字符折；优先在空格处断，单词过长时硬断）。
    /// <paramref name="maxRows"/> &gt; 0 时超出部分合并到最后一行并以「…」结尾（渲染侧只画有限行）。
    /// 空文本返回空列表。
    /// </summary>
    public static IReadOnlyList<string> WrapLine(
        string? text,
        double maxWidthPx,
        double fontSizePx,
        int maxRows = 0)
    {
        var rows = new List<string>();
        if (string.IsNullOrWhiteSpace(text) || maxWidthPx <= 0 || fontSizePx <= 0) return rows;

        foreach (string paragraph in text.Replace("\r\n", "\n").Split('\n'))
        {
            var current = new System.Text.StringBuilder();
            double used = 0;
            foreach (char c in paragraph)
            {
                double width = CharWidthEm(c) * fontSizePx;
                if (current.Length > 0 && used + width > maxWidthPx)
                {
                    // 空格处断开：把行尾空格去掉；单个字符就能超宽时也硬断
                    rows.Add(current.ToString().TrimEnd());
                    current.Clear();
                    used = 0;
                }
                if (current.Length == 0 && c == ' ') continue;
                current.Append(c);
                used += width;
            }
            string last = current.ToString().TrimEnd();
            if (last.Length > 0) rows.Add(last);
        }

        if (maxRows > 0 && rows.Count > maxRows)
        {
            var truncated = rows.Take(maxRows).ToList();
            truncated[^1] = truncated[^1] + "…";
            return truncated;
        }
        return rows;
    }

    /// <summary>单个字符的近似宽度（em）。</summary>
    public static double CharWidthEm(char c)
    {
        if (c == ' ' || c == '\t') return 0.35;
        if (IsWideChar(c)) return 1.0;
        if (c <= 0x7F)
        {
            return char.IsLetterOrDigit(c) ? 0.55 : 0.35;
        }
        if (c is >= '\u00C0' and <= '\u024F') return 0.6; // 变音符拉丁
        if (c is >= '\u0400' and <= '\u04FF') return 0.6; // 西里尔
        return 0.6;
    }

    private static bool IsWideChar(char c) =>
        c is >= '\u1100' and <= '\u11FF' ||   // 谚文字母
        c is >= '\u2E80' and <= '\u9FFF' ||   // CJK 部首/汉字
        c is >= '\uAC00' and <= '\uD7AF' ||   // 谚文音节
        c is >= '\uF900' and <= '\uFAFF' ||   // CJK 兼容
        c is >= '\uFE30' and <= '\uFE4F' ||   // CJK 兼容标点
        c is >= '\uFF00' and <= '\uFFEF';     // 全角/半角形式

    // ────────────────────────── 文件名 ──────────────────────────

    /// <summary>成片文件名：<c>{艺术家} - {标题} 歌词视频.mp4</c>（艺术家为空时省略前缀）。</summary>
    public static string FileName(string? artist, string? title)
    {
        string cleanArtist = SanitizePart(artist);
        string cleanTitle = SanitizePart(title);
        if (cleanTitle.Length == 0) cleanTitle = "未命名";
        string stem = cleanArtist.Length > 0
            ? $"{cleanArtist} - {cleanTitle} 歌词视频"
            : $"{cleanTitle} 歌词视频";
        return TrimLength(stem, DownloadFiles.MaxLength - ".mp4".Length) + ".mp4";
    }

    private static string SanitizePart(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        var builder = new System.Text.StringBuilder(raw.Length);
        foreach (char c in raw.Trim())
        {
            // 与 Core/Download/DownloadFiles.Sanitize 同一张非法字符表（路径分隔符/控制字符/Windows 保留符号）
            if (c < ' ' || c == '\u007f' || c is '\\' or '/' or ':' or '*' or '?' or '"' or '<' or '>' or '|')
            {
                builder.Append('_');
            }
            else
            {
                builder.Append(c);
            }
        }
        string value = builder.ToString().TrimStart('.').Trim().TrimEnd('.', ' ');
        return value is "." or ".." ? "" : value;
    }

    private static string TrimLength(string value, int maxLength)
    {
        if (maxLength <= 0) return "";
        if (value.Length <= maxLength) return value;
        int cut = maxLength;
        // 不把 emoji 的代理对劈成两半（文件名会出现替换字符）
        if (char.IsHighSurrogate(value[cut - 1])) cut--;
        return value[..cut].TrimEnd('.', ' ');
    }
}
