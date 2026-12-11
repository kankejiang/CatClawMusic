using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace CatClawMusic.WinUI.Controls;

/// <summary>
/// 无封面时的唱片占位（对应 Android VinylCover / MAUI VinylDrawable）：
/// 代码画一张黑胶唱片，播放时按固定角速度旋转，暂停时停在当前角度。
/// 只接收「文字 + 是否旋转」两个纯数据，不碰播放器。
/// </summary>
public sealed partial class VinylCover : UserControl
{
    public static readonly DependencyProperty LabelProperty = DependencyProperty.Register(
        nameof(Label), typeof(string), typeof(VinylCover), new PropertyMetadata(""));

    public static readonly DependencyProperty IsSpinningProperty = DependencyProperty.Register(
        nameof(IsSpinning), typeof(bool), typeof(VinylCover), new PropertyMetadata(false, OnIsSpinningChanged));

    private readonly DispatcherTimer _timer;
    private long _lastTickTicks;

    public string Label
    {
        get => (string)GetValue(LabelProperty);
        set => SetValue(LabelProperty, value);
    }

    public bool IsSpinning
    {
        get => (bool)GetValue(IsSpinningProperty);
        set => SetValue(IsSpinningProperty, value);
    }

    /// <summary>角速度（度/秒），对齐 Android 唱片 12 秒一圈。</summary>
    public double DegreesPerSecond { get; set; } = 30;

    public VinylCover()
    {
        InitializeComponent();
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        _timer.Tick += OnTick;
        Unloaded += (_, _) => StopTimer();
    }

    private static void OnIsSpinningChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not VinylCover vinyl) return;
        if ((bool)e.NewValue) vinyl.StartTimer();
        else vinyl.StopTimer();
    }

    private void StartTimer()
    {
        _lastTickTicks = Environment.TickCount64;
        if (!_timer.IsEnabled) _timer.Start();
    }

    private void StopTimer()
    {
        if (_timer.IsEnabled) _timer.Stop();
    }

    private void OnTick(object? sender, object e)
    {
        long now = Environment.TickCount64;
        double seconds = Math.Max(0, (now - _lastTickTicks) / 1000.0);
        _lastTickTicks = now;
        if (SpinTransform is null) return;
        double angle = SpinTransform.Angle + DegreesPerSecond * seconds;
        if (angle >= 360) angle -= 360;
        SpinTransform.Angle = angle;
    }
}
