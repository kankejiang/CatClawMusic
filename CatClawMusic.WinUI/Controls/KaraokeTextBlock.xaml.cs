using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace CatClawMusic.WinUI.Controls;

/// <summary>
/// 逐字歌词文本：底层画低透明度全文，顶层用同一份文字按 Progress 水平裁切。
/// 只接收纯数据（文本/进度/字号/对齐），不查歌词、不碰播放器，符合 View 约束。
/// </summary>
public sealed partial class KaraokeTextBlock : UserControl
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text), typeof(string), typeof(KaraokeTextBlock),
        new PropertyMetadata("", OnTextChanged));

    public static readonly DependencyProperty ProgressProperty = DependencyProperty.Register(
        nameof(Progress), typeof(double), typeof(KaraokeTextBlock),
        new PropertyMetadata(0.0, OnProgressChanged));

    public static readonly DependencyProperty TextWrappingProperty = DependencyProperty.Register(
        nameof(TextWrapping), typeof(TextWrapping), typeof(KaraokeTextBlock),
        new PropertyMetadata(TextWrapping.Wrap));

    public static readonly DependencyProperty TextTrimmingProperty = DependencyProperty.Register(
        nameof(TextTrimming), typeof(TextTrimming), typeof(KaraokeTextBlock),
        new PropertyMetadata(TextTrimming.None));

    public static readonly DependencyProperty TextAlignmentProperty = DependencyProperty.Register(
        nameof(TextAlignment), typeof(TextAlignment), typeof(KaraokeTextBlock),
        new PropertyMetadata(TextAlignment.Center, OnTextAlignmentChanged));

    public string Text
    {
        get => (string)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    public double Progress
    {
        get => (double)GetValue(ProgressProperty);
        set => SetValue(ProgressProperty, value);
    }

    public TextWrapping TextWrapping
    {
        get => (TextWrapping)GetValue(TextWrappingProperty);
        set => SetValue(TextWrappingProperty, value);
    }

    public TextTrimming TextTrimming
    {
        get => (TextTrimming)GetValue(TextTrimmingProperty);
        set => SetValue(TextTrimmingProperty, value);
    }

    public TextAlignment TextAlignment
    {
        get => (TextAlignment)GetValue(TextAlignmentProperty);
        set => SetValue(TextAlignmentProperty, value);
    }

    public KaraokeTextBlock()
    {
        InitializeComponent();
        BaseText.SizeChanged += (_, _) => UpdateClip();
        FillText.SizeChanged += (_, _) => UpdateClip();
        Loaded += (_, _) => UpdateClip();
    }

    private static void OnTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is KaraokeTextBlock control)
            control.DispatcherQueue.TryEnqueue(control.UpdateClip);
    }

    private static void OnProgressChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is KaraokeTextBlock control) control.UpdateClip();
    }

    private static void OnTextAlignmentChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not KaraokeTextBlock control) return;
        if (control.BaseText is null || control.FillText is null) return;
        var alignment = control.TextAlignment switch
        {
            TextAlignment.Left => HorizontalAlignment.Left,
            TextAlignment.Right => HorizontalAlignment.Right,
            _ => HorizontalAlignment.Center,
        };
        control.BaseText.HorizontalAlignment = alignment;
        control.FillText.HorizontalAlignment = alignment;
        control.UpdateClip();
    }

    private void UpdateClip()
    {
        if (BaseText is null || FillText is null) return;
        double width = Math.Max(0, BaseText.ActualWidth);
        double height = Math.Max(0, BaseText.ActualHeight);
        double progress = Math.Clamp(Progress, 0.0, 1.0);
        if (FillText.Clip is RectangleGeometry geometry)
        {
            geometry.Rect = new Rect(0, 0, width * progress, height);
        }
        else
        {
            FillText.Clip = new RectangleGeometry { Rect = new Rect(0, 0, width * progress, height) };
        }
    }
}
