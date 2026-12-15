using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using CatClawMusic.Core.Models;
using CatClawMusic.WinUI.Converters;
using CatClawMusic.WinUI.ViewModels;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Effects;
using Microsoft.Graphics.Canvas.UI;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Navigation;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Streams;
using Windows.System;
using Windows.UI;
using WinRT.Interop;

namespace CatClawMusic.WinUI.Views;

public sealed partial class NowPlayingPage : Page
{
    private const double LyricScrollDurationMs = 300.0;
    private const double BackdropFadeSeconds = 0.9;
    private const float BackdropWidth = 800f;
    private const float BackdropHeight = 500f;

    private bool _isSeeking;
    private bool _isUpdatingSeekBar;
    private LyricRow? _lastCenteredLyric;
    private ScrollViewer? _lyricsScrollViewer;
    private readonly Stopwatch _lyricScrollClock = new();
    private double _lyricScrollFrom;
    private double _lyricScrollTo;
    private bool _lyricScrollAnimating;
    private bool _lyricScrollFrameHooked;

    private readonly PathToImageSourceConverter _coverConverter = new();
    private string? _coverShownPath;
    private bool _coverInitialized;
    private int _sleepMinutes = 30;
    private QueueRow? _queueDragRow;
    private uint _queueDragPointerId;

    private readonly Stopwatch _backdropClock = new();
    private readonly object _backdropGate = new();
    private CanvasRenderTarget? _backdropCurrent;
    private CanvasRenderTarget? _backdropPrevious;
    private CanvasDevice? _backdropDevice;
    private double _backdropFadeStart = -1;
    private string? _backdropCoverPath;
    private int _backdropLoadVersion;
    private bool _pageLoaded;

    public NowPlayingViewModel ViewModel { get; }

    /// <summary>Android QueueScreen 与播放页共用同一个播放状态；队列弹层直接读这个单例。</summary>
    public IQueueViewModel Queue => ViewModel.Queue;

    public NowPlayingPage()
    {
        ViewModel = App.GetService<NowPlayingViewModel>();
        InitializeComponent();

        ViewModel.PropertyChanged += OnViewModelPropertyChanged;
        Queue.PropertyChanged += OnQueueViewModelPropertyChanged;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        SizeChanged += (_, _) => ScheduleLyricScroll(force: true);
        LyricsList.SizeChanged += (_, _) => ScheduleLyricScroll(force: true);
        BackdropArtwork.TargetElapsedTime = TimeSpan.FromMilliseconds(33);
        SyncSeekBar();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        SyncSeekBar();
        _ = ViewModel.RefreshFavoriteAsync();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _pageLoaded = true;
        ViewModel.SetSurfaceVisible(true);
        _lyricsScrollViewer = FindScrollViewer(LyricsList);
        ScheduleLyricScroll(force: true);
        SyncCoverArt(force: true);
        _ = ViewModel.RefreshFavoriteAsync();
        SyncSleepUi();
        SyncMoreMenu();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _pageLoaded = false;
        ViewModel.SetSurfaceVisible(false);
        BackdropArtwork.Paused = true;
        StopLyricScrollAnimation();

        _backdropLoadVersion++;
        lock (_backdropGate)
        {
            _backdropPrevious?.Dispose();
            _backdropCurrent?.Dispose();
            _backdropPrevious = null;
            _backdropCurrent = null;
            _backdropFadeStart = -1;
        }
        _backdropCoverPath = null;
    }

    private void OnCoverColumnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        double side = Math.Min(460, Math.Min(CoverColumn.ActualWidth, CoverColumn.ActualHeight));
        if (side <= 1) return;
        CoverBorder.Width = side;
        CoverBorder.Height = side;
    }

    private void SyncCoverArt(bool force = false)
    {
        if (CoverFront is null || CoverBack is null || CoverPlaceholder is null) return;
        string? path = ViewModel.State.CoverPath;
        if (!force && string.Equals(path, _coverShownPath, StringComparison.OrdinalIgnoreCase)) return;
        _coverShownPath = path;

        var source = _coverConverter.Convert(path, typeof(ImageSource), null, string.Empty) as ImageSource;
        string title = ViewModel.State.Title;
        CoverPlaceholder.Label = string.IsNullOrEmpty(title) ? "" : title[..1];
        CoverPlaceholder.Visibility = source is null ? Visibility.Visible : Visibility.Collapsed;

        var front = ElementCompositionPreview.GetElementVisual(CoverFront);
        var back = ElementCompositionPreview.GetElementVisual(CoverBack);
        front.StopAnimation("Opacity");
        back.StopAnimation("Opacity");

        if (!_coverInitialized || CoverFront.Source is null)
        {
            CoverFront.Source = source;
            CoverBack.Source = null;
            front.Opacity = 1f;
            back.Opacity = 0f;
            _coverInitialized = true;
            return;
        }

        if (source is null)
        {
            CoverFront.Source = null;
            CoverBack.Source = null;
            front.Opacity = 0f;
            back.Opacity = 0f;
            return;
        }

        // 对应 Android 的 Crossfade(350ms)：旧图垫底，新图从透明淡入。
        CoverBack.Source = CoverFront.Source;
        CoverFront.Source = source;
        back.Opacity = 1f;
        front.Opacity = 0f;

        var compositor = front.Compositor;
        var fadeOut = compositor.CreateScalarKeyFrameAnimation();
        fadeOut.InsertKeyFrame(1f, 0f);
        fadeOut.Duration = TimeSpan.FromMilliseconds(350);
        back.StartAnimation("Opacity", fadeOut);

        var fadeIn = compositor.CreateScalarKeyFrameAnimation();
        fadeIn.InsertKeyFrame(1f, 1f);
        fadeIn.Duration = TimeSpan.FromMilliseconds(350);
        front.StartAnimation("Opacity", fadeIn);
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is null || e.PropertyName == nameof(NowPlayingViewModel.State))
        {
            SyncSeekBar();
            ScheduleLyricScroll();
            SyncCoverArt();
            SyncBackdropCover();
            SyncSleepUi();
            SyncMoreMenu();
        }
    }

    private void SyncBackdropCover()
    {
        // Android 横屏不铺整屏封面底，动态雾面已停用；保留空方法避免改播放快照订阅。
    }

    /// <summary>把当前封面裁成 16:10、模糊成可平铺的雾面底图；换歌时与上一张做叠化。</summary>
    private void OnBackdropCreateResources(ICanvasAnimatedControl sender, CanvasCreateResourcesEventArgs args)
    {
        _backdropDevice = sender.Device;
        if (_pageLoaded && !string.IsNullOrWhiteSpace(_backdropCoverPath))
            _ = LoadBackdropAsync(_backdropCoverPath);
    }

    private async Task LoadBackdropAsync(string? path)
    {
        int version = ++_backdropLoadVersion;
        if (!_pageLoaded || _backdropDevice is null) return;

        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            lock (_backdropGate)
            {
                _backdropPrevious?.Dispose();
                _backdropCurrent?.Dispose();
                _backdropPrevious = null;
                _backdropCurrent = null;
                _backdropFadeStart = -1;
            }
            return;
        }

        CanvasBitmap? bitmap = null;
        CanvasRenderTarget? target = null;
        try
        {
            bitmap = await CanvasBitmap.LoadAsync(_backdropDevice, path);
            if (version != _backdropLoadVersion || !_pageLoaded)
            {
                bitmap.Dispose();
                return;
            }

            target = BuildBlurredBackdrop(_backdropDevice, bitmap);
        }
        catch (Exception ex)
        {
            App.Trace($"Backdrop load failed: {ex.Message}");
        }
        finally
        {
            bitmap?.Dispose();
        }

        if (target is null || version != _backdropLoadVersion || !_pageLoaded)
        {
            target?.Dispose();
            return;
        }

        lock (_backdropGate)
        {
            _backdropPrevious?.Dispose();
            _backdropPrevious = _backdropCurrent;
            _backdropCurrent = target;
            _backdropFadeStart = _backdropClock.Elapsed.TotalSeconds;
        }
    }

    private static CanvasRenderTarget BuildBlurredBackdrop(CanvasDevice device, CanvasBitmap bitmap)
    {
        var target = new CanvasRenderTarget(device, BackdropWidth, BackdropHeight, 96f);

        float coverWidth = (float)bitmap.Size.Width;
        float coverHeight = (float)bitmap.Size.Height;
        if (coverWidth <= 0 || coverHeight <= 0)
        {
            target.Dispose();
            throw new InvalidOperationException("封面尺寸无效");
        }

        // AspectFill 到 16:10：横屏背景只保留封面中间一段，顺带把很多封面自带的上下白边裁掉。
        float scale = Math.Max(BackdropWidth / coverWidth, BackdropHeight / coverHeight);
        float width = coverWidth * scale;
        float height = coverHeight * scale;
        var destination = new Rect(
            (BackdropWidth - width) * 0.5f,
            (BackdropHeight - height) * 0.5f,
            width,
            height);

        using (var session = target.CreateDrawingSession())
        {
            session.Clear(Color.FromArgb(255, 10, 12, 18));
            using var blur = new GaussianBlurEffect
            {
                Source = bitmap,
                BlurAmount = 30f,
                BorderMode = EffectBorderMode.Hard,
            };
            session.DrawImage(
                blur,
                destination,
                new Rect(0, 0, coverWidth, coverHeight),
                1f,
                CanvasImageInterpolation.Linear);
        }

        return target;
    }

    private void OnBackdropDraw(ICanvasAnimatedControl sender, CanvasAnimatedDrawEventArgs args)
    {
        var viewport = sender.Size;
        if (viewport.Width <= 1 || viewport.Height <= 1) return;

        lock (_backdropGate)
        {
            if (_backdropCurrent is null && _backdropPrevious is null) return;

            double now = _backdropClock.Elapsed.TotalSeconds;
            double fade = _backdropFadeStart < 0
                ? 1
                : Math.Clamp((now - _backdropFadeStart) / BackdropFadeSeconds, 0, 1);
            fade = 1 - Math.Pow(1 - fade, 3);

            if (_backdropPrevious is { } previous)
            {
                DrawBackdropLayer(args.DrawingSession, previous, viewport, 1f, now);
            }

            if (_backdropCurrent is { } current)
            {
                DrawBackdropLayer(args.DrawingSession, current, viewport, (float)fade, now);
            }

            if (fade >= 1 && _backdropPrevious is not null)
            {
                _backdropPrevious.Dispose();
                _backdropPrevious = null;
            }
        }
    }

    private static void DrawBackdropLayer(
        CanvasDrawingSession session,
        CanvasRenderTarget texture,
        Size viewport,
        float opacity,
        double time)
    {
        float baseScale = (float)Math.Max(viewport.Width / BackdropWidth, viewport.Height / BackdropHeight);
        float breathe = 1.055f + (float)(0.035 * Math.Sin(time * 0.15));
        float width = BackdropWidth * baseScale * breathe;
        float height = BackdropHeight * baseScale * breathe;
        float driftX = (float)(Math.Cos(time * 0.08) * viewport.Width * 0.008);
        float driftY = (float)(Math.Sin(time * 0.055 + 1.1) * viewport.Height * 0.008);

        var destination = new Rect(
            (viewport.Width - width) * 0.5f + driftX,
            (viewport.Height - height) * 0.5f + driftY,
            width,
            height);
        session.DrawImage(
            texture,
            destination,
            new Rect(0, 0, BackdropWidth, BackdropHeight),
            opacity,
            CanvasImageInterpolation.Linear);
    }

    /// <summary>播放快照每 33ms 刷新一次；拖动期间不能让绑定值把滑块拽回去。</summary>
    private void SyncSeekBar()
    {
        if (_isSeeking)
        {
            UpdateSeekVisuals();
            return;
        }

        var state = ViewModel.State;
        double maximum = Math.Max(state.DurationSeconds, 0.01);
        double position = Math.Clamp(state.PositionSeconds, 0, maximum);

        _isUpdatingSeekBar = true;
        try
        {
            SeekBar.IsEnabled = state.HasSong;
            if (Math.Abs(SeekBar.Maximum - maximum) > 0.001) SeekBar.Maximum = maximum;
            if (Math.Abs(SeekBar.Value - position) > 0.001) SeekBar.Value = position;
        }
        finally
        {
            _isUpdatingSeekBar = false;
        }
        UpdateSeekVisuals();
    }

    private void UpdateSeekVisuals()
    {
        if (SeekTrackArea is null || SeekFill is null || SeekThumb is null || SeekThumbTransform is null) return;
        double width = SeekTrackArea.ActualWidth;
        if (width <= 0) return;

        double range = SeekBar.Maximum - SeekBar.Minimum;
        double fraction = range > 0 ? (SeekBar.Value - SeekBar.Minimum) / range : 0;
        fraction = Math.Clamp(fraction, 0, 1);

        SeekFill.Width = width * fraction;
        // Android 的圆点允许在两端各溢出半径，进度条才真正「走满」。
        SeekThumbTransform.X = width * fraction - SeekThumb.Width / 2;
    }

    private void OnSeekTrackSizeChanged(object sender, SizeChangedEventArgs e) => UpdateSeekVisuals();

    private void OnSeekPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        _isSeeking = true;
        SeekOverlay.CapturePointer(e.Pointer);
        ScrubToPointer(e);
        e.Handled = true;
    }

    private void OnSeekPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_isSeeking) return;
        ScrubToPointer(e);
        e.Handled = true;
    }

    /// <summary>指针 x 换算成时间，直接驱动滑块；不依赖 Thumb 自己的拖动状态。</summary>
    private void ScrubToPointer(PointerRoutedEventArgs e)
    {
        double width = SeekOverlay.ActualWidth;
        if (width <= 0 || SeekBar.Maximum <= SeekBar.Minimum) return;

        double x = e.GetCurrentPoint(SeekOverlay).Position.X;
        double fraction = Math.Clamp(x / width, 0.0, 1.0);
        double value = SeekBar.Minimum + fraction * (SeekBar.Maximum - SeekBar.Minimum);
        _isUpdatingSeekBar = true;
        try
        {
            SeekBar.Value = value;
        }
        finally
        {
            _isUpdatingSeekBar = false;
        }
    }

    private void OnSeekPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        SeekOverlay.ReleasePointerCaptures();
        CommitSeek();
    }

    private void OnSeekPointerCaptureLost(object sender, PointerRoutedEventArgs e)
        => CommitSeek();

    private void OnSeekValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        UpdateSeekVisuals();
        if (_isUpdatingSeekBar || _isSeeking) return;
        if (ViewModel.State.HasSong) ViewModel.SeekTo(e.NewValue);
    }

    /// <summary>当前句变化时把该行滚到视口约 1/3 处；播放进度 tick 不重复滚动。</summary>
    private void ScheduleLyricScroll(bool force = false)
    {
        var active = ViewModel.State.Lyrics.FirstOrDefault(row => row.IsActive);
        if (active is null)
        {
            _lastCenteredLyric = null;
            return;
        }
        if (!force && ReferenceEquals(active, _lastCenteredLyric)) return;

        _lastCenteredLyric = active;
        DispatcherQueue.TryEnqueue(() => CenterActiveLyric(active));
    }

    private void CenterActiveLyric(LyricRow active, int attempt = 0)
    {
        if (!ReferenceEquals(active, _lastCenteredLyric)) return;
        if (LyricsList.Visibility != Visibility.Visible) return;
        _lyricsScrollViewer ??= FindScrollViewer(LyricsList);
        if (_lyricsScrollViewer is null || _lyricsScrollViewer.ViewportHeight <= 0)
        {
            if (attempt < 2) DispatcherQueue.TryEnqueue(() => CenterActiveLyric(active, attempt + 1));
            return;
        }

        // 列表已关闭虚拟化，容器一定在；自己驱动滚动动画，保证每句都真的向上滑。
        if (LyricsList.ContainerFromItem(active) is not FrameworkElement container)
        {
            if (attempt < 2) DispatcherQueue.TryEnqueue(() => CenterActiveLyric(active, attempt + 1));
            return;
        }

        var point = container.TransformToVisual(_lyricsScrollViewer!).TransformPoint(new Point(0, 0));
        double target = Math.Clamp(
            _lyricsScrollViewer!.VerticalOffset + point.Y - _lyricsScrollViewer.ViewportHeight * 0.32,
            0,
            Math.Max(0, _lyricsScrollViewer.ScrollableHeight));
        AnimateLyricsScroll(target);
    }

    /// <summary>
    /// CompositionTarget.Rendering 驱动逐帧滚动；ScrollViewer 自带的 ChangeView 动画在列表里会直接跳，
    /// 这里用 ease-out 自己插值，避免换句时“啪”一下瞬移。
    /// </summary>
    private void AnimateLyricsScroll(double target)
    {
        var scrollViewer = _lyricsScrollViewer;
        if (scrollViewer is null) return;

        double current = scrollViewer.VerticalOffset;
        if (Math.Abs(target - current) < 0.5)
        {
            StopLyricScrollAnimation();
            scrollViewer.ChangeView(null, target, null, true);
            return;
        }

        _lyricScrollFrom = current;
        _lyricScrollTo = target;
        _lyricScrollClock.Restart();
        _lyricScrollAnimating = true;
        if (!_lyricScrollFrameHooked)
        {
            CompositionTarget.Rendering += OnLyricScrollFrame;
            _lyricScrollFrameHooked = true;
        }
    }

    private void OnLyricScrollFrame(object? sender, object e)
    {
        var scrollViewer = _lyricsScrollViewer;
        if (!_lyricScrollAnimating || scrollViewer is null)
        {
            StopLyricScrollAnimation();
            return;
        }

        double t = Math.Clamp(_lyricScrollClock.Elapsed.TotalMilliseconds / LyricScrollDurationMs, 0, 1);
        double eased = 1 - Math.Pow(1 - t, 3);
        double offset = _lyricScrollFrom + (_lyricScrollTo - _lyricScrollFrom) * eased;
        scrollViewer.ChangeView(null, offset, null, true);

        if (t >= 1)
        {
            double finalOffset = Math.Clamp(_lyricScrollTo, 0, Math.Max(0, scrollViewer.ScrollableHeight));
            scrollViewer.ChangeView(null, finalOffset, null, true);
            StopLyricScrollAnimation();
        }
    }

    private void StopLyricScrollAnimation()
    {
        _lyricScrollAnimating = false;
        _lyricScrollClock.Stop();
        if (_lyricScrollFrameHooked)
        {
            CompositionTarget.Rendering -= OnLyricScrollFrame;
            _lyricScrollFrameHooked = false;
        }
    }

    private void OnLyricClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is LyricRow row) ViewModel.SeekTo(row.StartMs / 1000.0);
    }

    private void OnOpenFullLyricsMenu(object sender, RoutedEventArgs e)
    {
        CloseMoreMenu();
        ViewModel.OpenFullLyricsCommand.Execute(null);
    }

    private void OnOpenQueueSheet(object sender, RoutedEventArgs e)
    {
        CloseMoreMenu();
        CloseSleepOverlay();
        OpenQueueSheet();
    }

    private void OpenQueueSheet()
    {
        ShowQueueSheetTab(history: false);
        QueueOverlay.Visibility = Visibility.Visible;
    }

    private void CloseQueueSheet() => QueueOverlay.Visibility = Visibility.Collapsed;

    private void OnCloseQueueSheet(object sender, RoutedEventArgs e) => CloseQueueSheet();

    private void OnQueueViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (QueueOverlay is null || QueueOverlay.Visibility != Visibility.Visible) return;
        ShowQueueSheetTab(QueueSheetHistoryList.Visibility == Visibility.Visible);
    }

    private void OnQueuePanelTapped(object sender, TappedRoutedEventArgs e) => e.Handled = true;

    private void OnQueueBackdropTapped(object sender, TappedRoutedEventArgs e)
    {
        if (ReferenceEquals(sender, QueueOverlay)) CloseQueueSheet();
    }

    private void OnQueueSheetTabClick(object sender, RoutedEventArgs e)
        => ShowQueueSheetTab(history: false);

    private void OnQueueSheetHistoryTabClick(object sender, RoutedEventArgs e)
        => ShowQueueSheetTab(history: true);

    private void ShowQueueSheetTab(bool history)
    {
        QueueSheetList.Visibility = history ? Visibility.Collapsed : Visibility.Visible;
        QueueSheetHistoryList.Visibility = history ? Visibility.Visible : Visibility.Collapsed;
        QueueSheetEmpty.Visibility = !history && Queue.State.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        QueueSheetHistoryEmpty.Visibility = history && Queue.State.HistoryCount == 0 ? Visibility.Visible : Visibility.Collapsed;
        QueueSheetClearButton.Visibility = history ? Visibility.Collapsed : Visibility.Visible;
        QueueSheetCountText.Visibility = !history && Queue.State.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        QueueSheetModeButton.Visibility = !history && Queue.State.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        QueueSheetTabText.Foreground = history
            ? (Brush)Application.Current.Resources["AppTextSecondaryBrush"]
            : (Brush)Application.Current.Resources["AppTextPrimaryBrush"];
        QueueSheetHistoryText.Foreground = history
            ? (Brush)Application.Current.Resources["AppTextPrimaryBrush"]
            : (Brush)Application.Current.Resources["AppTextSecondaryBrush"];
        QueueSheetTabText.FontSize = history ? 17 : 22;
        QueueSheetTabText.FontWeight = history ? Microsoft.UI.Text.FontWeights.Medium : Microsoft.UI.Text.FontWeights.Bold;
        QueueSheetTabText.Opacity = history ? 0.72 : 1.0;
        QueueSheetHistoryText.FontSize = history ? 22 : 17;
        QueueSheetHistoryText.FontWeight = history ? Microsoft.UI.Text.FontWeights.Bold : Microsoft.UI.Text.FontWeights.Medium;
        QueueSheetHistoryText.Opacity = history ? 1.0 : 0.72;
    }

    private void OnQueueSheetRowClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not QueueRow row) return;
        Queue.PlayAt(row.Index);
        CloseQueueSheet();
    }

    private async void OnQueueSheetHistoryClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not QueueRow row) return;
        CloseQueueSheet();
        await Queue.PlayHistoryAtAsync(row.Index);
    }

    private void OnQueueSheetRemoveClick(object sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.Tag is QueueRow row) Queue.Remove(row.Id);
    }

    private void OnQueueOverlaySizeChanged(object sender, SizeChangedEventArgs e)
    {
        // Android 横屏面板 cap 为可用高度的 88%，高度随窗口变化而不是固定 760。
        if (QueuePanel is not null)
            QueuePanel.MaxHeight = Math.Max(360, e.NewSize.Height * 0.88);
    }

    private void OnMoreOverlaySizeChanged(object sender, SizeChangedEventArgs e)
    {
        // SongActionMenu：panelCap = maxHeight - 20dp，面板不能高过窗口。
        if (MorePanel is not null)
            MorePanel.MaxHeight = Math.Max(320, e.NewSize.Height - 20);
    }

    private void OnQueueDragHandlePressed(object sender, PointerRoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not QueueRow row || Queue.State.Count <= 1) return;
        _queueDragRow = row;
        _queueDragPointerId = e.Pointer.PointerId;
        (sender as UIElement)?.CapturePointer(e.Pointer);
        e.Handled = true;
    }

    private void OnQueueDragHandleMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_queueDragRow is null || e.Pointer.PointerId != _queueDragPointerId) return;
        // 拖动过程中只跟踪指针，松手时一次性重排，避免移动行本身导致 pointer capture 丢失。
        e.Handled = true;
    }

    private void OnQueueDragHandleReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_queueDragRow is null || e.Pointer.PointerId != _queueDragPointerId) return;
        var row = _queueDragRow;
        int target = QueueIndexAt(e.GetCurrentPoint(QueueSheetList).Position.Y);
        (sender as UIElement)?.ReleasePointerCapture(e.Pointer);
        ResetQueueDrag();
        if (target != row.Index) Queue.MoveTo(row, target);
        e.Handled = true;
    }

    private void OnQueueDragHandleCanceled(object sender, PointerRoutedEventArgs e)
    {
        if (e.Pointer.PointerId != _queueDragPointerId) return;
        (sender as UIElement)?.ReleasePointerCapture(e.Pointer);
        ResetQueueDrag();
    }

    private int QueueIndexAt(double pointerY)
    {
        var scroll = FindScrollViewer(QueueSheetList);
        double contentY = pointerY + (scroll?.VerticalOffset ?? 0);
        int index = (int)Math.Floor(contentY / 64.0);
        return Math.Clamp(index, 0, Queue.State.Count - 1);
    }

    private void ResetQueueDrag()
    {
        _queueDragRow = null;
        _queueDragPointerId = 0;
    }

    private void OnQueueSheetModeClick(object sender, RoutedEventArgs e) => Queue.CycleMode();

    private async void OnClearQueueSheetClick(object sender, RoutedEventArgs e)
    {
        var dialog = new ContentDialog
        {
            Title = "清空播放队列？",
            Content = $"队列里的 {Queue.State.Count} 首歌会全部移出，当前播放也会停止。",
            PrimaryButtonText = "清空",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close,
            RequestedTheme = ElementTheme.Dark,
            XamlRoot = XamlRoot,
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            Queue.ClearQueue();
            ShowQueueSheetTab(history: false);
        }
    }

    private void OnOpenSoundEffectsFromMenu(object sender, RoutedEventArgs e)
    {
        CloseMoreMenu();
        ViewModel.OpenSoundEffectsCommand.Execute(null);
    }

    private void OnOpenSleepTimer(object sender, RoutedEventArgs e)
    {
        CloseQueueSheet();
        CloseMoreMenu();
        SleepOverlay.Visibility = Visibility.Visible;
        SyncSleepUi();
    }

    private void OnOpenSleepTimerFromMenu(object sender, RoutedEventArgs e)
    {
        CloseMoreMenu();
        OnOpenSleepTimer(sender, e);
    }

    private void OnCloseSleepOverlay(object sender, RoutedEventArgs e)
        => SleepOverlay.Visibility = Visibility.Collapsed;

    private void OnModalBackdropTapped(object sender, TappedRoutedEventArgs e)
    {
        if (ReferenceEquals(sender, SleepOverlay)) SleepOverlay.Visibility = Visibility.Collapsed;
        else if (ReferenceEquals(sender, MoreOverlay)) MoreOverlay.Visibility = Visibility.Collapsed;
    }

    private void OnModalPanelTapped(object sender, TappedRoutedEventArgs e) => e.Handled = true;

    private void OnSleepPresetClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || !int.TryParse(button.Tag?.ToString(), out int minutes)) return;
        _sleepMinutes = minutes;
        SleepMinutesSlider.Value = minutes;
        HighlightSleepPreset(minutes);
    }

    private void OnSleepMinutesChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (SleepMinutesValue is null) return;
        int minutes = Math.Clamp((int)Math.Round(e.NewValue / 5.0) * 5, 5, 180);
        _sleepMinutes = minutes;
        SleepMinutesValue.Text = $"{minutes} 分钟";
        HighlightSleepPreset(minutes is 15 or 30 or 45 or 60 or 90 ? minutes : 0);
    }

    private void HighlightSleepPreset(int minutes)
    {
        var buttons = new[] { SleepPreset15, SleepPreset30, SleepPreset45, SleepPreset60, SleepPreset90 };
        var accent = (Brush)Application.Current.Resources["AppAccentStrongBrush"];
        var ink = new SolidColorBrush(Color.FromArgb(0xFF, 0x11, 0x14, 0x1D));
        var normal = new SolidColorBrush(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF));
        var border = new SolidColorBrush(Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF));
        var secondary = (Brush)Application.Current.Resources["AppTextSecondaryBrush"];
        foreach (var button in buttons)
        {
            if (button is null) continue;
            bool selected = int.TryParse(button.Tag?.ToString(), out int value) && value == minutes;
            button.Background = selected ? accent : normal;
            button.Foreground = selected ? ink : secondary;
            button.BorderThickness = selected ? new Thickness(0) : new Thickness(1);
            button.BorderBrush = border;
        }
    }

    private void OnStartSleepTimer(object sender, RoutedEventArgs e)
    {
        int minutes = Math.Clamp((int)Math.Round(SleepMinutesSlider.Value / 5.0) * 5, 5, 180);
        ViewModel.StartSleepTimer(minutes, SleepStopAfterSongSwitch.IsOn, SleepFadeOutSwitch.IsOn);
        SleepOverlay.Visibility = Visibility.Collapsed;
        SyncSleepUi();
    }

    private void OnCancelSleepTimer(object sender, RoutedEventArgs e)
    {
        ViewModel.CancelSleepTimer();
        SleepOverlay.Visibility = Visibility.Collapsed;
        SyncSleepUi();
    }

    private void SyncSleepUi()
    {
        if (SleepTimerButton is null || SleepRunningText is null || SleepSetupPanel is null) return;

        var sleep = ViewModel.State.SleepTimer;
        bool running = sleep.Running;
        SleepTimerButton.Foreground = running
            ? (Brush)Application.Current.Resources["AppAccentStrongBrush"]
            : (Brush)Application.Current.Resources["AppTextPrimaryBrush"];
        ToolTipService.SetToolTip(SleepTimerButton,
            running
                ? sleep.WaitingForSongEnd
                    ? "睡眠定时 · 等待当前歌曲结束"
                    : $"睡眠定时 · 剩余 {FormatCountdown(sleep.RemainingSeconds)}"
                : "睡眠定时");

        SleepSetupPanel.Visibility = running ? Visibility.Collapsed : Visibility.Visible;
        SleepRunningText.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        SleepOptionsEcho.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        SleepCancelButton.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        SleepStartButton.Visibility = running ? Visibility.Collapsed : Visibility.Visible;
        SleepCloseButton.Visibility = running ? Visibility.Visible : Visibility.Collapsed;

        if (!running)
        {
            SleepMinutesSlider.IsEnabled = true;
            return;
        }

        SleepRunningText.Text = sleep.WaitingForSongEnd
            ? "等待当前歌曲播放结束…"
            : $"剩余 {FormatCountdown(sleep.RemainingSeconds)}";
        SleepOptionsEcho.Text =
            $"{sleep.TotalSeconds / 60} 分钟 · 播完当前曲：{(sleep.StopAfterSong ? "开" : "关")} · 淡出：{(sleep.FadeOut ? "开" : "关")}";
    }

    private static string FormatCountdown(int totalSeconds)
    {
        int h = totalSeconds / 3600;
        int m = totalSeconds % 3600 / 60;
        int s = totalSeconds % 60;
        return h > 0 ? $"{h}:{m:00}:{s:00}" : $"{m}:{s:00}";
    }

    private void OnOpenMoreMenu(object sender, RoutedEventArgs e)
    {
        if (!ViewModel.State.HasSong) return;
        CloseQueueSheet();
        CloseSleepOverlay();
        SyncMoreMenu();
        MoreOverlay.Visibility = Visibility.Visible;
        _ = SyncPlaylistCountAsync();
    }

    private async Task SyncPlaylistCountAsync()
    {
        int count = await ViewModel.GetPlaylistCountAsync();
        if (MorePlaylistCountText is not null)
            MorePlaylistCountText.Text = count > 0 ? count.ToString() : "";
    }

    private void OnCloseMoreMenu(object sender, RoutedEventArgs e) => CloseMoreMenu();

    private void CloseMoreMenu() => MoreOverlay.Visibility = Visibility.Collapsed;

    private void CloseSleepOverlay() => SleepOverlay.Visibility = Visibility.Collapsed;

    private void SyncMoreMenu()
    {
        if (MoreOverlay is null || MoreFavoriteText is null) return;
        var state = ViewModel.State;
        bool online = state.IsOnlineSong;

        MoreFavoriteText.Text = state.IsFavorite ? "取消收藏" : "收藏";
        MoreFavoriteIcon.Icon = state.IsFavorite ? "favorite" : "favorite_border";
        MoreQuickFavorite.Background = state.IsFavorite
            ? (Brush)Application.Current.Resources["AppAccentWeakBrush"]
            : (Brush)Application.Current.Resources["AppSurfaceSunkenBrush"];

        MoreAddPlaylistButton.Visibility = online || state.SongId <= 0 ? Visibility.Collapsed : Visibility.Visible;
        bool hasArtist = state.ArtistId > 0;
        bool hasAlbum = state.AlbumId > 0;
        MoreArtistButton.Visibility = hasArtist ? Visibility.Visible : Visibility.Collapsed;
        MoreAlbumButton.Visibility = hasAlbum ? Visibility.Visible : Visibility.Collapsed;
        MoreAboutHeader.Visibility = hasArtist || hasAlbum ? Visibility.Visible : Visibility.Collapsed;

        var sleep = state.SleepTimer;
        MoreSleepValueText.Text = sleep.Running
            ? sleep.WaitingForSongEnd ? "等待曲末" : FormatCountdown(sleep.RemainingSeconds)
            : "";
        MoreDesktopLyricValueText.Text = state.DesktopLyricsVisible ? "开启" : "关闭";
    }

    private async void OnToggleFavoriteFromMenu(object sender, RoutedEventArgs e)
    {
        await ViewModel.ToggleFavoriteCommand.ExecuteAsync(null);
        SyncMoreMenu();
    }

    private void OnToggleDesktopLyricsFromMenu(object sender, RoutedEventArgs e)
    {
        ViewModel.ToggleDesktopLyrics();
        SyncMoreMenu();
    }

    private void OnOpenSongDetailFromMenu(object sender, RoutedEventArgs e)
    {
        CloseMoreMenu();
        ViewModel.OpenSongDetail();
    }
    private void OnOpenArtistFromMenu(object sender, RoutedEventArgs e)
    {
        CloseMoreMenu();
        ViewModel.OpenArtist();
    }

    private void OnOpenAlbumFromMenu(object sender, RoutedEventArgs e)
    {
        CloseMoreMenu();
        ViewModel.OpenAlbum();
    }

    private async void OnAddToPlaylistFromMenu(object sender, RoutedEventArgs e)
    {
        var playlists = await ViewModel.GetPlaylistsAsync();
        var list = new ListView
        {
            ItemsSource = playlists,
            DisplayMemberPath = "Name",
            SelectionMode = ListViewSelectionMode.Single,
            MinHeight = 180,
            MaxHeight = 380,
        };

        var dialog = new ContentDialog
        {
            Title = "添加到歌单",
            PrimaryButtonText = playlists.Count > 0 ? "添加" : "知道了",
            CloseButtonText = playlists.Count > 0 ? "取消" : null,
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot,
            RequestedTheme = ElementTheme.Dark,
            Content = playlists.Count > 0
                ? list
                : new TextBlock
                {
                    Text = "还没有歌单，先去「歌单」页新建一个。",
                    TextWrapping = TextWrapping.Wrap,
                },
        };

        var result = await dialog.ShowAsync();
        if (result != ContentDialogResult.Primary || list.SelectedItem is not Playlist selected) return;
        if (await ViewModel.AddToPlaylistAsync(selected.Id))
        {
            CloseMoreMenu();
        }
    }

    private void OnShareSong(object sender, RoutedEventArgs e)
    {
        var state = ViewModel.State;
        if (!state.HasSong) return;
        CloseMoreMenu();
        var lines = state.Lyrics.Where(l => !string.IsNullOrWhiteSpace(l.Text)).ToList();
        int active = lines.FindIndex(l => l.IsActive);
        if (active < 0) active = 0;
        string line1 = lines.Count == 0 ? "还没有歌词" : lines[Math.Min(active, lines.Count - 1)].Text;
        string line2 = lines.Count == 0 || active + 1 >= lines.Count ? "" : lines[active + 1].Text;
        SharePosterLyric1.Text = line1;
        SharePosterLyric2.Text = line2;
        SharePosterTitle.Text = state.Title;
        SharePosterArtist.Text = string.IsNullOrWhiteSpace(state.Artist) ? state.Album : state.Artist;
        SharePosterCover.Source = _coverConverter.Convert(state.CoverPath, typeof(ImageSource), null, "") as ImageSource;
        ShareSubtitle.Text = string.IsNullOrWhiteSpace(state.Artist)
            ? state.Title
            : $"{state.Title} · {state.Artist}";
        ShareStatus.Text = "";
        ShareOverlay.Visibility = Visibility.Visible;
    }

    private void OnCloseShare(object sender, RoutedEventArgs e) => ShareOverlay.Visibility = Visibility.Collapsed;

    private void OnShareBackdropTapped(object sender, TappedRoutedEventArgs e)
        => ShareOverlay.Visibility = Visibility.Collapsed;

    private void OnSharePanelTapped(object sender, TappedRoutedEventArgs e) => e.Handled = true;

    private async void OnShareImage(object sender, RoutedEventArgs e)
    {
        try
        {
            ShareStatus.Text = "正在生成 1080 × 1240 图片…";
            var bitmap = new RenderTargetBitmap();
            await bitmap.RenderAsync(SharePoster, 1080, 1240);
            var pixels = await bitmap.GetPixelsAsync();
            byte[] data = pixels.ToArray();

            string dir = Path.Combine(Path.GetTempPath(), "CatClawMusic");
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, $"share-{DateTime.Now:yyyyMMdd-HHmmss}.png");
            using var stream = new InMemoryRandomAccessStream();
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
            encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
                (uint)bitmap.PixelWidth, (uint)bitmap.PixelHeight, 96, 96, data);
            await encoder.FlushAsync();
            stream.Seek(0);
            using var reader = new DataReader(stream.GetInputStreamAt(0));
            await reader.LoadAsync((uint)stream.Size);
            var bytes = new byte[stream.Size];
            reader.ReadBytes(bytes);
            await File.WriteAllBytesAsync(path, bytes);

            ShareStatus.Text = $"已生成 {bitmap.PixelWidth} × {bitmap.PixelHeight} 海报：{path}";
            var file = await StorageFile.GetFileFromPathAsync(path);
            await Launcher.LaunchFileAsync(file);
        }
        catch (Exception ex)
        {
            ShareStatus.Text = "导出失败：" + ex.Message;
        }
    }

    private void OnShareVideo(object sender, RoutedEventArgs e)
        => ShareStatus.Text = "Windows 端不内置 MediaCodec：请用系统分享或录屏导出 9:16 歌词视频。";

    private async void OnShareSystem(object sender, RoutedEventArgs e)
    {
        var state = ViewModel.State;
        if (!state.HasSong) return;
        var text = string.IsNullOrWhiteSpace(state.Artist)
            ? state.Title
            : $"{state.Title} — {state.Artist}";
        // 本地歌曲带上文件，远程曲只发文本（与歌曲工具页分享行为一致）。
        await ShareViaSystemAsync(state.Title, text, ViewModel.CurrentSong?.FilePath);
    }

    private async Task ShareViaSystemAsync(string title, string text, string? filePath = null)
    {
        StorageFile? file = await TryGetShareFileAsync(filePath);

        var package = new DataPackage();
        package.SetText(text);
        try
        {
            Clipboard.SetContent(package);
            Clipboard.Flush();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Clipboard share fallback failed: {ex.Message}");
        }

        try
        {
            var hwnd = WindowNative.GetWindowHandle(App.MainWindow!);
            var interop = DataTransferManager.As<IDataTransferManagerInterop>();
            var iid = new Guid("A5CAEE9B-8708-49D1-8D36-67D25A8DA00C");
            interop.GetForWindow(hwnd, ref iid, out var abi);
            var manager = DataTransferManager.FromAbi(abi);
            manager.DataRequested += (_, args) =>
            {
                args.Request.Data.Properties.Title = title;
                args.Request.Data.Properties.Description = text;
                args.Request.Data.SetText(text);
                if (file is not null)
                {
                    string extension = Path.GetExtension(file.Name);
                    if (!string.IsNullOrWhiteSpace(extension)) args.Request.Data.Properties.FileTypes.Add(extension);
                    args.Request.Data.SetStorageItems(new List<IStorageItem> { file });
                }
            };
            interop.ShowShareUIForWindow(hwnd);
            ShareOverlay.Visibility = Visibility.Collapsed;
            return;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Windows share sheet unavailable: {ex.Message}");
        }

        ShareOverlay.Visibility = Visibility.Collapsed;
        _ = ShowShareFallbackAsync(text);
    }

    /// <summary>本地文件 → StorageFile；远程曲/文件缺失返回 null（只分享文本）。</summary>
    private static async Task<StorageFile?> TryGetShareFileAsync(string? filePath)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath)) return null;
            return await StorageFile.GetFileFromPathAsync(filePath);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Share file unavailable: {ex.Message}");
            return null;
        }
    }

    private async Task ShowShareFallbackAsync(string text)
    {
        var dialog = new ContentDialog
        {
            Title = "分享",
            Content = $"当前系统分享面板不可用，歌曲信息已复制到剪贴板：\n\n{text}",
            CloseButtonText = "知道了",
            XamlRoot = XamlRoot,
            RequestedTheme = ElementTheme.Dark,
        };
        await dialog.ShowAsync();
    }

    private async void OnShowSongInfo(object sender, RoutedEventArgs e)
    {
        var song = ViewModel.CurrentSong;
        if (song is null) return;

        var panel = new StackPanel { Spacing = 7, MinWidth = 360 };
        AddInfoRow(panel, "歌名", song.Title);
        AddInfoRow(panel, "歌手", song.Artist);
        AddInfoRow(panel, "专辑", song.Album);
        AddInfoRow(panel, "时长", SongDetailFormat.Duration(song.DurationSeconds));
        AddInfoRow(panel, "年份", SongDetailFormat.Year(song.Year));
        AddInfoRow(panel, "曲序", SongDetailFormat.Track(song.TrackNumber));
        AddInfoRow(panel, "音质", SongDetailFormat.Bitrate(song.BitrateKbps));
        AddInfoRow(panel, "格式", SongDetailFormat.FileFormat(song.FilePath));
        AddInfoRow(panel, "文件大小", SongDetailFormat.Bytes(song.FileSizeBytes));
        AddInfoRow(panel, "来源", song.RemoteId?.StartsWith("netease:", StringComparison.Ordinal) == true
            ? "网易云在线"
            : song.Source switch
            {
                SongSource.Local => "本地曲库",
                SongSource.WebDAV => "WebDAV",
                SongSource.SMB => "SMB",
                _ => "缓存",
            });
        AddInfoRow(panel, "文件", song.FilePath);

        var dialog = new ContentDialog
        {
            Title = "歌曲信息",
            CloseButtonText = "关闭",
            XamlRoot = XamlRoot,
            RequestedTheme = ElementTheme.Dark,
            Content = new ScrollViewer { Content = panel, MaxHeight = 480 },
        };
        await dialog.ShowAsync();
    }

    private static void AddInfoRow(StackPanel panel, string label, string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return;
        var row = new Grid { ColumnSpacing = 12 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(88) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var key = new TextBlock
        {
            Text = label,
            FontSize = 12,
            Foreground = (Brush)Application.Current.Resources["AppTextSecondaryBrush"],
        };
        var text = new TextBlock
        {
            Text = value,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)Application.Current.Resources["AppTextPrimaryBrush"],
        };
        Grid.SetColumn(text, 1);
        row.Children.Add(key);
        row.Children.Add(text);
        panel.Children.Add(row);
    }

    private static ScrollViewer? FindScrollViewer(DependencyObject root)
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is ScrollViewer scrollViewer) return scrollViewer;
            var nested = FindScrollViewer(child);
            if (nested is not null) return nested;
        }
        return null;
    }

    private void CommitSeek()
    {
        if (!_isSeeking) return;
        _isSeeking = false;
        if (ViewModel.State.HasSong) ViewModel.SeekTo(SeekBar.Value);
    }

    /// <summary>
    /// WinUI 3 桌面窗口的 DataTransferManager 需要经过 IDataTransferManagerInterop；
    /// 直接 GetForCurrentView 在桌面宿主没有 CoreWindow 会失败。
    /// </summary>
    [ComImport]
    [Guid("3A3DCD6C-3EAB-43DC-BCDE-45671CE800C8")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDataTransferManagerInterop
    {
        void GetForWindow(IntPtr appWindow, ref Guid riid, out IntPtr dataTransferManager);
        void ShowShareUIForWindow(IntPtr appWindow);
    }
}
