using CatClawMusic.WinUI.Audio;
using CatClawMusic.WinUI.Effects;
using CatClawMusic.WinUI.Interop;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Brushes;
using Microsoft.Graphics.Canvas.UI;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.UI;
using CanvasColor = Windows.UI.Color;

namespace CatClawMusic.WinUI;

public sealed partial class MainWindow : Window
{
    /// <summary>卡片圆角（DIP）。与 XAML 里玻璃层的尺寸一起决定形状。</summary>
    private const float CardCornerRadius = 28f;
    private const float CardBlurRadius = 26f;

    /// <summary>
    /// 仓库里的真实 FLAC 样本。从输出目录逐级向上找，不手数 ..\ 层数
    /// （手数过一次，少两级，直接把验证流程带崩）。
    /// </summary>
    private static readonly string? SampleFlacPath = LocateSampleFlac();

    private static string? LocateSampleFlac()
    {
        const string relative = @"CatClawMusic.Android\lyrico-audiotag\src\androidTest\assets\sample.flac";
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (int i = 0; i < 10 && dir is not null; i++, dir = dir.Parent)
        {
            string candidate = Path.Combine(dir.FullName, relative);
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    private readonly LiquidGlassScene _scene = new();
    private readonly PlaybackEngine _engine = new();
    private readonly float[] _bands = new float[DemoSignal.BandCount];
    private readonly DispatcherTimer _timer;
    private readonly IntPtr _hwnd;
    private bool _wasPlaying;

    public MainWindow()
    {
        InitializeComponent();

        Title = "CatClaw Music";
        _hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        ConfigureWindow();

        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
        _timer.Tick += (_, _) => OnTick();
        CompositionTarget.Rendering += OnRendering;

        // 验证开关：--autoplay 启动即播放；--mute 会话音量置 0（管线照跑，不出声）；--flac 改用 FLAC 样本
        string[] cli = Environment.GetCommandLineArgs();
        if (cli.Contains("--autoplay"))
        {
            bool flac = cli.Contains("--flac");
            bool mute = cli.Contains("--mute");
            // 回调留在 UI 线程（后面要动计时器与控件），但把 async 部分包进兜底，异常不许逃出去
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
                _ = RunSafely("自动播放", async () =>
                {
                    if (mute) _engine.MuteRequested = true;
                    if (flac) await LoadFlacAsync(); else await LoadDemoAsync();
                }));
        }

        Closed += (_, _) =>
        {
            CompositionTarget.Rendering -= OnRendering;
            _timer.Stop();
            _engine.Dispose();
            _scene.Dispose();
        };
    }

    /// <summary>回调留在 UI 线程，但异常在这里被兜住：验证骨架不允许任何回调把进程带走。</summary>
    private async Task RunSafely(string stage, Func<Task> action)
    {
        try { await action(); }
        catch (Exception ex)
        {
            _renderError = $"{stage} 失败：{ex.GetType().Name}: {ex.Message}";
            App.Trace(_renderError);
        }
    }

    /// <summary>XAML 每帧渲染前触发，与显示器垂直同步。这里只负责让背景层重画。</summary>
    private void OnRendering(object? sender, object e)
    {
        if (_resourcesCreated) Backdrop.Invalidate();
    }

    // ───────────── 窗口外观 ─────────────

    private void ConfigureWindow()
    {
        var windowId = Win32Interop.GetWindowIdFromWindow(_hwnd);
        var appWindow = AppWindow.GetFromWindowId(windowId);
        appWindow.Resize(new Windows.Graphics.SizeInt32(1500, 940));

        // 留边框（保住 Win11 圆角 / 阴影 / 缩放 / 贴边），去标题栏（连同 caption 按钮一起消失）
        if (appWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.SetBorderAndTitleBar(hasBorder: true, hasTitleBar: false);
            presenter.IsResizable = true;
            presenter.IsMaximizable = true;
        }

        // 官方 Mica；标题栏那一条透出它，内容区被 Win2D 流光盖住
        if (MicaController.IsSupported())
            SystemBackdrop = new MicaBackdrop { Kind = MicaKind.BaseAlt };

        DwmEffects.UseDarkMode(_hwnd, dark: true);
        DwmEffects.RoundCorners(_hwnd);
        DwmEffects.NoBorder(_hwnd);
    }

    private void OnTitleBarPointerPressed(object sender, PointerRoutedEventArgs e)
        => WindowDrag.Begin(_hwnd, e);

    private void OnMinimize(object sender, RoutedEventArgs e)
        => (AppWindow.Presenter as OverlappedPresenter)?.Minimize();

    private void OnClose(object sender, RoutedEventArgs e) => Close();

    // ───────────── 背景流光层 ─────────────

    // 验证骨架的原则：回调里出任何异常都不能让进程消失，而是把错误显示在界面上并停止重绘
    private string? _renderError;
    private bool _glassReady;

    private bool Guard(string stage, Action action)
    {
        if (_renderError is not null) return false;
        try
        {
            action();
            return true;
        }
        catch (Exception ex)
        {
            _renderError = $"{stage} 失败：{ex.GetType().Name}: {ex.Message}";
            DiagnosticsText.Text = _renderError;
            // 同步落盘，方便在进程外面看（验证骨架不允许错误只存在于屏幕上一瞬）
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(App.CrashLogPath)!);
                File.WriteAllText(Path.Combine(Path.GetDirectoryName(App.CrashLogPath)!, "render-error.log"),
                    $"{DateTime.Now:HH:mm:ss.fff} [{stage}]\n{ex}");
            }
            catch { /* 日志写不进去也不能再抛 */ }
            return false;
        }
    }

    private void OnBackdropCreateResources(CanvasControl sender, CanvasCreateResourcesEventArgs args)
    {
        App.Trace("CreateResources: begin");
        try
        {
            // 设备身份自检：两个控件与「共享设备」到底是不是同一个实例
            App.Trace($"devices: backdrop==shared {ReferenceEquals(Backdrop.Device, CanvasDevice.GetSharedDevice())} " +
                      $"glass==shared {ReferenceEquals(Glass.Device, CanvasDevice.GetSharedDevice())} " +
                      $"glass==backdrop {ReferenceEquals(Glass.Device, Backdrop.Device)}");
        }
        catch (Exception ex) { App.Trace("devices: " + ex.Message); }

        _glassReady = Guard("编译 HLSL", () => _scene.EnsureGlass());
        App.Trace($"CreateResources: EnsureGlass ok={_glassReady}");
        _resourcesCreated = true;
        Guard("创建背景纹理", RebuildBackdrop);
        App.Trace($"CreateResources: backdrop={_scene.Backdrop?.SizeInPixels.Width}x{_scene.Backdrop?.SizeInPixels.Height} err={_renderError}");
    }

    private void OnBackdropSizeChanged(object sender, SizeChangedEventArgs e)
    {
        App.Trace($"BackdropSizeChanged: {e.NewSize.Width}x{e.NewSize.Height}");
        Guard("重建背景纹理", RebuildBackdrop);
    }

    // 只有拿到控件的设备之后才能建纹理；SizeChanged 可能先于 CreateResources 到达，那时直接跳过
    private bool _resourcesCreated;

    private void RebuildBackdrop()
    {
        if (!_resourcesCreated) return;
        _scene.EnsureBackdrop(Backdrop, (float)Backdrop.ActualWidth, (float)Backdrop.ActualHeight, Backdrop.Dpi);
        App.Trace($"RebuildBackdrop: {_scene.Backdrop?.SizeInPixels.Width}x{_scene.Backdrop?.SizeInPixels.Height}");
    }

    private bool _tracedFirstBackdropFrame;

    private void OnBackdropDraw(CanvasControl sender, CanvasDrawEventArgs args)
    {
        if (_renderError is not null) return;
        var rt = _scene.Backdrop;
        if (rt is null) return;

        if (!_tracedFirstBackdropFrame) App.Trace("BackdropDraw: first frame begin");

        Guard("绘制背景", () =>
        {
            using var ds = rt.CreateDrawingSession();
            if (!_tracedFirstBackdropFrame) App.Trace("BackdropDraw: session opened");
            _scene.DrawBackdrop(ds, (float)sender.ActualWidth, (float)sender.ActualHeight);
            if (!_tracedFirstBackdropFrame) App.Trace("BackdropDraw: scene drawn");
            args.DrawingSession.DrawImage(rt);
        });
        if (!_tracedFirstBackdropFrame) { _tracedFirstBackdropFrame = true; App.Trace("BackdropDraw: first frame end"); }

        // 背景每帧都变，玻璃必须跟着重采样
        if (_glassReady) Glass.Invalidate();
    }

    private bool _tracedFirstGlassFrame;

    // ───────────── 玻璃采样层 + 频谱 ─────────────

    private void OnGlassDraw(CanvasControl sender, CanvasDrawEventArgs args)
    {
        if (_renderError is not null) return;
        var ds = args.DrawingSession;
        ds.Clear(CanvasColor.FromArgb(0, 0, 0, 0));

        if (!_tracedFirstGlassFrame) App.Trace("GlassDraw: first frame begin");

        Guard("绘制玻璃", () =>
        {
            float scale = sender.Dpi / 96f;
            var origin = CardHost.TransformToVisual(Backdrop).TransformPoint(new Point(0, 0));
            _card = new Rect(origin.X, origin.Y, CardHost.ActualWidth, CardHost.ActualHeight);
            if (!_tracedFirstGlassFrame) App.Trace($"GlassDraw: card={origin.X},{origin.Y} {_card.Width}x{_card.Height} scale={scale}");
            _scene.DrawGlass(ds, _card, scale, CardCornerRadius * scale, CardBlurRadius * scale);
            if (!_tracedFirstGlassFrame) App.Trace("GlassDraw: scene drawn");
        });
        if (!_tracedFirstGlassFrame) { _tracedFirstGlassFrame = true; App.Trace("GlassDraw: first frame end"); }

        Guard("绘制频谱", () => DrawSpectrum(ds));
    }

    /// <summary>卡片在背景层里的 DIP 矩形；每帧由 CardHost 的实际布局刷新。</summary>
    private Rect _card;

    private void DrawSpectrum(CanvasDrawingSession ds)
    {
        var spectrum = _engine.Spectrum;
        if (spectrum is null) return;

        spectrum.CopyBands(_bands);

        const float left = 28f, right = 28f, bottom = 150f, maxH = 96f, gap = 4f;
        int n = _bands.Length;
        float width = (float)_card.Width - left - right;
        float barWidth = (width - gap * (n - 1)) / n;
        float floorY = (float)(_card.Y + _card.Height - bottom);

        using var brush = new CanvasSolidColorBrush(ds, CanvasColor.FromArgb(255, 255, 255, 255));
        for (int i = 0; i < n; i++)
        {
            float v = _bands[i];
            float barHeight = 3f + v * maxH;
            float x = (float)_card.X + left + i * (barWidth + gap);
            brush.Color = CanvasColor.FromArgb((byte)(90 + v * 165), 255, 255, 255);
            ds.FillRoundedRectangle(x, floorY - barHeight, barWidth, barHeight, 2f, 2f, brush);
        }
    }

    // ───────────── 音频 ─────────────

    private async void OnPlayClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_engine.Spectrum is null) await LoadDemoAsync();
            if (_engine.IsPlaying) _engine.Pause(); else _engine.Play();
        }
        catch (Exception ex)
        {
            _renderError = "输出链路失败：" + ex.Message;
        }
    }

    /// <summary>首次播放：合成 24 秒演示音频（后台线程），再建输出链路。</summary>
    private async Task LoadDemoAsync()
    {
        string path = await Task.Run(DemoSignal.EnsureWav);
        await Task.Run(() => _engine.Load(path));
        _engine.Play();
        _timer.Start();
    }

    private async void OnFlacClick(object sender, RoutedEventArgs e)
    {
        try { await LoadFlacAsync(); }
        catch (Exception ex) { _renderError = "FLAC 解码失败：" + ex.Message; }
    }

    /// <summary>用仓库里的真实 FLAC 样本验证「系统解码器 → WASAPI」整条链路。</summary>
    private async Task LoadFlacAsync()
    {
        if (SampleFlacPath is null)
            throw new FileNotFoundException("在仓库里找不到 FLAC 样本");

        string path = SampleFlacPath;
        await Task.Run(() => _engine.Load(path));
        _engine.Play();
        _timer.Start();
    }

    private void OnProgressTapped(object sender, TappedRoutedEventArgs e)
    {
        double ratio = e.GetPosition(ProgressIndicator).X / Math.Max(1, ProgressIndicator.ActualWidth);
        _engine.Seek(ratio);
    }

    private void OnTick()
    {
        bool playing = _engine.IsPlaying;
        if (playing || _wasPlaying || _engine.Spectrum is not null)
            Glass.Invalidate();
        _wasPlaying = playing;

        double pos = _engine.PositionSeconds, total = _engine.DurationSeconds;
        ProgressIndicator.Value = total > 0 ? pos / total * 100 : 0;
        ProgressText.Text = $"{TimeSpan.FromSeconds(pos):mm\\:ss} / {TimeSpan.FromSeconds(total):mm\\:ss}";

        PlayGlyph.Glyph = playing ? "\uE769" : "\uE768";
        PlayLabel.Text = playing ? "暂停" : "播放";

        // 渲染错误优先于音频自检信息，否则会被这里每帧覆盖掉
        DiagnosticsText.Text = _renderError
            ?? (_engine.Spectrum is null
                ? DiagnosticsText.Text
                : _engine.Diagnostics + $"\n实际缓冲 {_engine.LatencyText} · 播放状态 {(_engine.IsPlaying ? "播放中" : "已暂停")}");
    }
}
