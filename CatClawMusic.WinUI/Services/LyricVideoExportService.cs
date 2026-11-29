using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Lyrics;
using CatClawMusic.Core.Models;
using CatClawMusic.Core.VideoExport;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Brushes;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.Graphics.Canvas.Text;
using Windows.Foundation;
using Windows.UI;
using LyricsDocument = CatClawMusic.Core.Lyrics.Lyrics;

namespace CatClawMusic.WinUI.Services;

// ══════════════════ 对外契约 ══════════════════

/// <summary>一次导出的参数（MVP 入口固定竖屏 9:16，服务层支持三预设）。</summary>
public sealed record LyricVideoExportOptions(
    string OutputPath,
    LyricVideoAspect Aspect = LyricVideoAspect.Portrait9x16,
    long StartMs = 0,
    long MaxDurationMs = LyricVideoRules.DefaultMaxDurationMs);

/// <summary>导出计划：给 UI 展示时长/体积，也作为导出输入；<see cref="Error"/> 非空表示不可导出。</summary>
public sealed record LyricVideoExportPlan(
    LyricVideoTimeline Timeline,
    LyricVideoEncoding Encoding,
    long EstimatedBytes,
    int FrameCount,
    string FileName,
    string? Error = null)
{
    public bool CanExport => Error is null;
}

/// <summary>导出进度：帧号/总帧 + 可读状态。</summary>
public sealed record LyricVideoExportProgress(int Frame, int TotalFrames, string Status)
{
    public double Fraction => LyricVideoRules.ProgressFraction(Frame, TotalFrames);
}

/// <summary>导出结果。<see cref="Silent"/> = 音频解码失败，已按静音分支产出纯视频。</summary>
public sealed record LyricVideoExportResult(
    bool Success,
    string? Path,
    string? Error,
    bool Silent,
    long DurationMs,
    int FrameCount,
    long ElapsedMs)
{
    public static LyricVideoExportResult Fail(string error, long elapsedMs = 0) =>
        new(false, null, error, false, 0, 0, elapsedMs);
}

public interface ILyricVideoExportService
{
    /// <summary>读歌词 + 建时间轴 + 算体积；不写文件、不发网络请求。</summary>
    Task<LyricVideoExportPlan> CreatePlanAsync(
        Song song,
        LyricVideoAspect aspect = LyricVideoAspect.Portrait9x16,
        long startMs = 0,
        long maxDurationMs = LyricVideoRules.DefaultMaxDurationMs,
        CancellationToken ct = default);

    /// <summary>后台线程逐帧渲染 + SinkWriter 编码；失败返回 Error，不向 UI 抛。</summary>
    Task<LyricVideoExportResult> ExportAsync(
        Song song,
        LyricVideoExportPlan plan,
        string outputPath,
        IProgress<LyricVideoExportProgress>? progress = null,
        CancellationToken ct = default);
}

// ══════════════════ Win2D 逐帧渲染 ══════════════════

/// <summary>
/// 单帧渲染器：静态层（背景/封面/标题/品牌/进度槽）只画一次，之后每帧叠歌词与进度。
/// 只在导出工作线程使用。
/// </summary>
internal sealed class LyricVideoFrameRenderer : IDisposable
{
    private static readonly Color Cream = ParseColor(LyricVideoRules.CreamColor, Color.FromArgb(255, 247, 227, 200));
    private static readonly Color CreamDim = ParseColor(LyricVideoRules.CreamDimColor, Color.FromArgb(140, 247, 227, 200));
    private static readonly Color CreamFaint = ParseColor(LyricVideoRules.CreamFaintColor, Color.FromArgb(87, 247, 227, 200));
    private static readonly Color CreamLine = ParseColor(LyricVideoRules.CreamLineColor, Color.FromArgb(56, 247, 227, 200));
    private static readonly Color ProgressHighlight = ParseColor(LyricVideoRules.ProgressHighlightColor, Color.FromArgb(255, 255, 217, 168));
    private static readonly Color BackgroundTop = ParseColor(LyricVideoRules.BackgroundFallbackTop, Color.FromArgb(255, 42, 30, 21));
    private static readonly Color BackgroundBottom = ParseColor(LyricVideoRules.BackgroundFallbackBottom, Color.FromArgb(255, 20, 15, 11));

    private readonly CanvasDevice _device;
    private readonly CanvasRenderTarget _staticLayer;
    private readonly CanvasRenderTarget _frame;
    private readonly CanvasBitmap? _cover;
    private readonly LyricVideoLayout _layout;
    private readonly Song _song;

    private readonly CanvasTextFormat _lyricFormat;
    private readonly CanvasTextFormat _translationFormat;
    private readonly CanvasTextFormat _titleFormat;
    private readonly CanvasTextFormat _artistFormat;
    private readonly CanvasTextFormat _brandFormat;
    private readonly CanvasTextFormat _noteFormat;

    public LyricVideoFrameRenderer(Song song, LyricVideoLayout layout)
    {
        _song = song;
        _layout = layout;
        _device = CanvasDevice.GetSharedDevice();
        _staticLayer = new CanvasRenderTarget(_device, layout.Canvas.Width, layout.Canvas.Height, 96);
        _frame = new CanvasRenderTarget(_device, layout.Canvas.Width, layout.Canvas.Height, 96);

        _lyricFormat = new CanvasTextFormat
        {
            FontFamily = "Microsoft YaHei UI",
            FontSize = (float)layout.LyricFontSize,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            WordWrapping = CanvasWordWrapping.NoWrap,
            HorizontalAlignment = CanvasHorizontalAlignment.Left,
            VerticalAlignment = CanvasVerticalAlignment.Top,
        };
        _translationFormat = new CanvasTextFormat
        {
            FontFamily = "Microsoft YaHei UI",
            FontSize = (float)Math.Max(14, layout.LyricFontSize * 0.46),
            FontWeight = Microsoft.UI.Text.FontWeights.Normal,
            WordWrapping = CanvasWordWrapping.NoWrap,
            HorizontalAlignment = CanvasHorizontalAlignment.Left,
            VerticalAlignment = CanvasVerticalAlignment.Top,
        };
        _titleFormat = new CanvasTextFormat
        {
            FontFamily = "Microsoft YaHei UI",
            FontSize = (float)layout.TitleFontSize,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            WordWrapping = CanvasWordWrapping.NoWrap,
            VerticalAlignment = CanvasVerticalAlignment.Center,
        };
        _artistFormat = new CanvasTextFormat
        {
            FontFamily = "Microsoft YaHei UI",
            FontSize = (float)layout.ArtistFontSize,
            FontWeight = Microsoft.UI.Text.FontWeights.Normal,
            WordWrapping = CanvasWordWrapping.NoWrap,
            VerticalAlignment = CanvasVerticalAlignment.Center,
        };
        _brandFormat = new CanvasTextFormat
        {
            FontFamily = "Microsoft YaHei UI",
            FontSize = (float)layout.BrandFontSize,
            FontWeight = Microsoft.UI.Text.FontWeights.Normal,
            WordWrapping = CanvasWordWrapping.NoWrap,
            HorizontalAlignment = CanvasHorizontalAlignment.Center,
            VerticalAlignment = CanvasVerticalAlignment.Bottom,
        };
        _noteFormat = new CanvasTextFormat
        {
            FontFamily = "Segoe Fluent Icons",
            FontSize = (float)(layout.Cover.Height * 0.42),
            HorizontalAlignment = CanvasHorizontalAlignment.Center,
            VerticalAlignment = CanvasVerticalAlignment.Center,
        };

        _cover = TryLoadCover(song.CoverArtPath);
        DrawStaticLayer();
    }

    /// <summary>渲染一帧，返回 BGRA8 像素（顶行在前）。</summary>
    public byte[] RenderFrame(long timeMs, LyricVideoTimeline timeline)
    {
        using (CanvasDrawingSession ds = _frame.CreateDrawingSession())
        {
            ds.DrawImage(_staticLayer);
            DrawLyrics(ds, timeMs, timeline);
            DrawProgress(ds, timeMs, timeline);
        }

        return _frame.GetPixelBytes();
    }

    private void DrawStaticLayer()
    {
        using CanvasDrawingSession ds = _staticLayer.CreateDrawingSession();
        double w = _layout.Canvas.Width;
        double h = _layout.Canvas.Height;

        using (var background = new CanvasLinearGradientBrush(_device, BackgroundTop, BackgroundBottom))
        {
            background.StartPoint = new System.Numerics.Vector2(0, 0);
            background.EndPoint = new System.Numerics.Vector2(0, (float)h);
            ds.FillRectangle(0, 0, (float)w, (float)h, background);
        }

        // 封面放大铺满 + 暗化：轻量等价于「模糊 + 暗化渐变」。
        if (_cover is not null)
        {
            using (ds.CreateLayer(0.45f))
            {
                DrawCoverFill(ds, _cover, new LayoutRect(0, 0, w, h));
            }

            ds.FillRectangle(0, 0, (float)w, (float)h, Color.FromArgb(120, 12, 9, 7));
        }

        using (var topScrim = new CanvasLinearGradientBrush(_device, Color.FromArgb(215, 18, 14, 11), Color.FromArgb(0, 18, 14, 11)))
        {
            topScrim.StartPoint = new System.Numerics.Vector2(0, 0);
            topScrim.EndPoint = new System.Numerics.Vector2(0, (float)(h * 0.45));
            ds.FillRectangle(0, 0, (float)w, (float)h, topScrim);
        }

        using (var bottomScrim = new CanvasLinearGradientBrush(_device, Color.FromArgb(0, 20, 15, 11), Color.FromArgb(235, 20, 15, 11)))
        {
            bottomScrim.StartPoint = new System.Numerics.Vector2(0, (float)(h * 0.35));
            bottomScrim.EndPoint = new System.Numerics.Vector2(0, (float)h);
            ds.FillRectangle(0, 0, (float)w, (float)h, bottomScrim);
        }

        using (var vignette = new CanvasRadialGradientBrush(
                   _device,
                   new[]
                   {
                       new CanvasGradientStop(0f, Color.FromArgb(0, 0, 0, 0)),
                       new CanvasGradientStop(0.72f, Color.FromArgb(35, 0, 0, 0)),
                       new CanvasGradientStop(1f, Color.FromArgb(150, 0, 0, 0)),
                   })
               {
                   Center = new System.Numerics.Vector2((float)(w / 2), (float)(h / 2)),
                   RadiusX = (float)(w / 2),
                   RadiusY = (float)(h / 2),
               })
        {
            ds.FillRectangle(0, 0, (float)w, (float)h, vignette);
        }

        DrawCover(ds);

        ds.DrawText(_song.Title, ToRect(_layout.Title), Cream, _titleFormat);
        ds.DrawText(_song.Artist ?? "", ToRect(_layout.Artist), CreamDim, _artistFormat);

        double brandHeight = _layout.BrandFontSize * 1.5;
        ds.DrawText(
            "CatClaw Music",
            new Rect(0, (float)(h - _layout.BrandBaselineFromBottom - brandHeight), (float)w, (float)brandHeight),
            CreamFaint,
            _brandFormat);

        LayoutRect track = _layout.ProgressTrack;
        ds.FillRoundedRectangle(ToRect(track), (float)(track.Height / 2), (float)(track.Height / 2), CreamLine);
    }

    private void DrawCover(CanvasDrawingSession ds)
    {
        LayoutRect rect = _layout.Cover;
        float radius = (float)(LyricVideoRules.BaseCoverRadius * _layout.Canvas.Width / LyricVideoRules.BaseWidth);
        using CanvasGeometry clip = CanvasGeometry.CreateRoundedRectangle(
            _device, (float)rect.X, (float)rect.Y, (float)rect.Width, (float)rect.Height, radius, radius);

        using (ds.CreateLayer(1f, clip))
        {
            if (_cover is not null)
            {
                DrawCoverFill(ds, _cover, rect);
            }
            else
            {
                ds.FillRectangle(ToRect(rect), Color.FromArgb(255, 58, 44, 32));
                ds.DrawText("\uE8D6", ToRect(rect), CreamDim, _noteFormat);
            }
        }
    }

    /// <summary>center-crop 铺满目标矩形。</summary>
    private static void DrawCoverFill(CanvasDrawingSession ds, CanvasBitmap cover, LayoutRect target)
    {
        double scale = Math.Max(target.Width / cover.SizeInPixels.Width, target.Height / cover.SizeInPixels.Height);
        double srcWidth = target.Width / scale;
        double srcHeight = target.Height / scale;
        double srcX = Math.Max(0, (cover.SizeInPixels.Width - srcWidth) / 2);
        double srcY = Math.Max(0, (cover.SizeInPixels.Height - srcHeight) / 2);

        ds.DrawImage(
            cover,
            new Rect((float)target.X, (float)target.Y, (float)target.Width, (float)target.Height),
            new Rect((float)srcX, (float)srcY, (float)srcWidth, (float)srcHeight),
            1f,
            CanvasImageInterpolation.HighQualityCubic);
    }

    private void DrawLyrics(CanvasDrawingSession ds, long timeMs, LyricVideoTimeline timeline)
    {
        LyricVideoSegment? segment = LyricVideoRules.FindSegment(timeline.Segments, timeMs);
        if (segment is null) return;

        List<string> rows = new List<string>(LyricVideoRules.WrapLine(
            segment.Text, _layout.LyricMaxWidth, _layout.LyricFontSize, maxRows: 3));
        if (rows.Count == 0) return;

        double lineHeight = _layout.LineHeight;
        double totalHeight = rows.Count * lineHeight;
        double top = _layout.LyricViewport.Y + Math.Max(0, (_layout.LyricViewport.Height - totalHeight) / 2);
        double fill = LyricVideoRules.FillProgress(segment, timeMs);

        double totalWidth = 0;
        foreach (string row in rows) totalWidth += LyricVideoRules.EstimateTextWidth(row, _layout.LyricFontSize);
        double fillWidth = totalWidth * Math.Clamp(fill, 0, 1);

        double cumulative = 0;
        for (int i = 0; i < rows.Count; i++)
        {
            double rowWidth = Math.Max(1, LyricVideoRules.EstimateTextWidth(rows[i], _layout.LyricFontSize));
            var rowRect = new Rect((float)_layout.LyricViewport.X, (float)(top + i * lineHeight),
                (float)rowWidth, (float)lineHeight);

            // 先整行暗色，再按填充宽度裁出亮色 → 卡拉OK 逐字高亮。
            ds.DrawText(rows[i], rowRect, CreamDim, _lyricFormat);

            double rowFill = Math.Clamp(fillWidth - cumulative, 0, rowWidth);
            if (rowFill > 0.5)
            {
                using (ds.CreateLayer(1f, new Rect(rowRect.X, rowRect.Y, (float)rowFill, rowRect.Height)))
                {
                    ds.DrawText(rows[i], rowRect, Cream, _lyricFormat);
                }
            }

            cumulative += rowWidth;
        }

        if (!string.IsNullOrWhiteSpace(segment.Translation))
        {
            double translationY = top + totalHeight + _layout.LineGap * 0.5;
            double translationHeight = lineHeight * 0.62;
            if (translationY + translationHeight < _layout.LyricViewport.Bottom)
            {
                ds.DrawText(
                    segment.Translation,
                    new Rect((float)_layout.LyricViewport.X, (float)translationY,
                        (float)_layout.LyricViewport.Width, (float)translationHeight),
                    CreamFaint,
                    _translationFormat);
            }
        }
    }

    private void DrawProgress(CanvasDrawingSession ds, long timeMs, LyricVideoTimeline timeline)
    {
        long span = Math.Max(1, timeline.OutroStartMs - timeline.IntroEndMs);
        double fraction = Math.Clamp((timeMs - timeline.IntroEndMs) / (double)span, 0, 1);
        LayoutRect track = _layout.ProgressTrack;
        double width = track.Width * fraction;
        if (width < 0.5) return;

        ds.FillRoundedRectangle(
            new Rect((float)track.X, (float)track.Y, (float)width, (float)track.Height),
            (float)(track.Height / 2),
            (float)(track.Height / 2),
            ProgressHighlight);
    }

    private CanvasBitmap? TryLoadCover(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try
        {
            return CanvasBitmap.LoadAsync(_device, path).AsTask().GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"LyricVideoExport cover load failed: {ex.Message}");
            return null;
        }
    }

    private static Rect ToRect(LayoutRect rect) =>
        new((float)rect.X, (float)rect.Y, (float)Math.Max(1, rect.Width), (float)Math.Max(1, rect.Height));

    private static Color ParseColor(string hex, Color fallback)
    {
        string value = hex.TrimStart('#');
        if (value.Length == 8 &&
            uint.TryParse(value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint argb))
        {
            return Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb);
        }
        return fallback;
    }

    public void Dispose()
    {
        _cover?.Dispose();
        _frame.Dispose();
        _staticLayer.Dispose();
        _noteFormat.Dispose();
        _brandFormat.Dispose();
        _artistFormat.Dispose();
        _titleFormat.Dispose();
        _translationFormat.Dispose();
        _lyricFormat.Dispose();
    }
}

// ══════════════════ 导出服务 ══════════════════

/// <summary>
/// 歌词视频导出：Core 规则（画布/时间轴/布局/换行/文件名/体积）+ Win2D 渲染 + MF SinkWriter（H.264/AAC → MP4）。
/// 全部工作在后台线程；音频解码失败自动降级为静音视频并在结果里标注。
/// </summary>
public sealed class LyricVideoExportService : ILyricVideoExportService
{
    private readonly ILyricsService _lyricsService;

    public LyricVideoExportService(ILyricsService lyricsService)
    {
        _lyricsService = lyricsService;
    }

    public async Task<LyricVideoExportPlan> CreatePlanAsync(
        Song song,
        LyricVideoAspect aspect = LyricVideoAspect.Portrait9x16,
        long startMs = 0,
        long maxDurationMs = LyricVideoRules.DefaultMaxDurationMs,
        CancellationToken ct = default)
    {
        LyricVideoEncoding encoding = LyricVideoRules.Encoding(aspect);
        string fileName = LyricVideoRules.FileName(song.Artist, song.Title);

        LyricsDocument? lyrics = null;
        try
        {
            lyrics = await _lyricsService.GetLyricsAsync(song, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"LyricVideoExport lyrics load failed: {ex.Message}");
        }

        LyricVideoTimeline timeline = LyricVideoRules.BuildTimeline(
            lyrics?.Lines, song.DurationSeconds * 1000L, startMs, maxDurationMs);

        if (!timeline.HasLyrics)
        {
            return new LyricVideoExportPlan(timeline, encoding, 0, 0, fileName,
                "这首歌没有可用歌词，无法生成歌词视频。");
        }

        int frameCount = LyricVideoRules.FrameCount(timeline.TotalDurationMs);
        long estimatedBytes = LyricVideoRules.EstimateSizeBytes(encoding, timeline.TotalDurationMs);
        return new LyricVideoExportPlan(timeline, encoding, estimatedBytes, frameCount, fileName);
    }

    public Task<LyricVideoExportResult> ExportAsync(
        Song song,
        LyricVideoExportPlan plan,
        string outputPath,
        IProgress<LyricVideoExportProgress>? progress = null,
        CancellationToken ct = default)
    {
        // 渲染/编码全程后台线程；不把 ct 交给 Task.Run，取消要能返回结果并清理临时文件。
        return Task.Run(() => ExportCore(song, plan, outputPath, progress, ct), CancellationToken.None);
    }

    private static LyricVideoExportResult ExportCore(
        Song song,
        LyricVideoExportPlan plan,
        string outputPath,
        IProgress<LyricVideoExportProgress>? progress,
        CancellationToken ct)
    {
        Stopwatch stopwatch = Stopwatch.StartNew();
        bool mfStarted = false;
        try
        {
            ct.ThrowIfCancellationRequested();
            LyricVideoLayout layout = LyricVideoRules.Layout(
                new CanvasSize(plan.Encoding.Width, plan.Encoding.Height));

            // MF 必须先 Startup（SourceReader 解码音频、SinkWriter 编码都在其后）。
            MfInterop.ThrowIfFailed(MfInterop.MFStartup(MfGuids.MfVersion, 0), "初始化 Media Foundation");
            mfStarted = true;

            progress?.Report(new LyricVideoExportProgress(0, plan.FrameCount, "解码音频…"));
            short[]? pcm = TryBuildAudioTrack(song.FilePath, plan.Timeline, ct);
            bool silent = pcm is null;

            using var writer = new MfMp4Writer(outputPath, plan.Encoding, withAudio: !silent);
            using var renderer = new LyricVideoFrameRenderer(song, layout);

            int fps = plan.Encoding.Fps;
            int totalFrames = plan.FrameCount;
            int totalAudioFrames = pcm is null ? 0 : pcm.Length / 2;
            int audioWritten = 0;

            for (int i = 0; i < totalFrames; i++)
            {
                ct.ThrowIfCancellationRequested();

                long timeMs = i * 1000L / fps;
                long time100ns = i * 10_000_000L / fps;
                long next100ns = (i + 1) * 10_000_000L / fps;

                byte[] frame = renderer.RenderFrame(timeMs, plan.Timeline);
                writer.WriteVideo(frame, time100ns, Math.Max(1, next100ns - time100ns));

                if (pcm is not null)
                {
                    long targetFrames = (i + 1) * (long)LyricVideoRules.AudioSampleRateHz / fps + 1;
                    int target = (int)Math.Min(totalAudioFrames, targetFrames);
                    if (target > audioWritten)
                    {
                        writer.WriteAudio(
                            pcm,
                            audioWritten,
                            target - audioWritten,
                            audioWritten * 10_000_000L / LyricVideoRules.AudioSampleRateHz,
                            (target - audioWritten) * 10_000_000L / LyricVideoRules.AudioSampleRateHz);
                        audioWritten = target;
                    }
                }

                if (i % 10 == 0 || i == totalFrames - 1)
                {
                    progress?.Report(new LyricVideoExportProgress(
                        i + 1, totalFrames, $"渲染并编码 {i + 1}/{totalFrames} 帧"));
                }
            }

            if (pcm is not null && audioWritten < totalAudioFrames)
            {
                writer.WriteAudio(
                    pcm,
                    audioWritten,
                    totalAudioFrames - audioWritten,
                    audioWritten * 10_000_000L / LyricVideoRules.AudioSampleRateHz,
                    (totalAudioFrames - audioWritten) * 10_000_000L / LyricVideoRules.AudioSampleRateHz);
            }

            writer.Finish();
            progress?.Report(new LyricVideoExportProgress(totalFrames, totalFrames, "导出完成"));
            return new LyricVideoExportResult(
                true, outputPath, null, silent, plan.Timeline.TotalDurationMs, totalFrames, stopwatch.ElapsedMilliseconds);
        }
        catch (OperationCanceledException)
        {
            TryDelete(outputPath);
            return new LyricVideoExportResult(false, null, "已取消导出。", false, 0, 0, stopwatch.ElapsedMilliseconds);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"LyricVideoExport failed: {ex.Message}");
            TryDelete(outputPath);
            return LyricVideoExportResult.Fail(ex.Message, stopwatch.ElapsedMilliseconds);
        }
        finally
        {
            if (mfStarted)
            {
                try
                {
                    MfInterop.MFShutdown();
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"LyricVideoExport MFShutdown failed: {ex.Message}");
                }
            }
        }
    }

    /// <summary>解码整条 44.1k/16bit/立体声 PCM（片头片尾静音）；失败返回 null → 静音分支。</summary>
    private static short[]? TryBuildAudioTrack(string filePath, LyricVideoTimeline timeline, CancellationToken ct)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath)) return null;

            using MfPcmSource? source = MfPcmSource.TryOpen(filePath);
            if (source is null) return null;

            int totalFrames = (int)Math.Min(
                int.MaxValue / 2,
                Math.Max(0, timeline.TotalDurationMs * LyricVideoRules.AudioSampleRateHz / 1000));
            if (totalFrames <= 0) return null;

            var pcm = new short[totalFrames * 2];
            int introFrames = (int)(timeline.IntroEndMs * LyricVideoRules.AudioSampleRateHz / 1000);
            int contentFrames = (int)((timeline.OutroStartMs - timeline.IntroEndMs)
                                      * LyricVideoRules.AudioSampleRateHz / 1000);
            contentFrames = Math.Clamp(contentFrames, 0, Math.Max(0, totalFrames - introFrames));
            if (contentFrames <= 0) return pcm;

            long sourceStartFrame = timeline.SourceStartMs * source.SourceSampleRate / 1000;
            int read = source.ReadFrames(pcm, introFrames, contentFrames, sourceStartFrame, ct);
            return read > 0 ? pcm : null;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"LyricVideoExport audio track failed: {ex.Message}");
            return null;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"LyricVideoExport cleanup failed: {ex.Message}");
        }
    }
}
