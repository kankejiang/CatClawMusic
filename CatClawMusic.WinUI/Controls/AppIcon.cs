using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.UI;
using Path = Microsoft.UI.Xaml.Shapes.Path;

namespace CatClawMusic.WinUI.Controls;

/// <summary>
/// 直接复用 Android 端 res/drawable/ic_*.xml 的矢量图标。
/// 图标数据由 AppIconData 提供（构建时从 Android 工程生成），
/// 颜色统一跟随控件的 Foreground，支持多路径 + 描边图标。
/// </summary>
public sealed class AppIcon : UserControl
{
    private const double Viewport = 24.0;
    private const string DefaultIcon = "info";

    private readonly Canvas _canvas;
    private readonly Path[] _paths;

    public AppIcon()
    {
        IsTabStop = false;
        IsHitTestVisible = false;
        UseLayoutRounding = true;
        _canvas = new Canvas { Width = Viewport, Height = Viewport };
        Content = new Viewbox
        {
            Stretch = Stretch.Uniform,
            Child = _canvas,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
        };
        _paths = Array.Empty<Path>();

        RegisterPropertyChangedCallback(ForegroundProperty, static (sender, _) =>
            ((AppIcon)sender).ApplyForeground());

        HorizontalAlignment = HorizontalAlignment.Center;
        VerticalAlignment = VerticalAlignment.Center;
        Icon = DefaultIcon;
        ApplyForeground();
    }

    public static readonly DependencyProperty IconProperty = DependencyProperty.Register(
        nameof(Icon), typeof(string), typeof(AppIcon),
        new PropertyMetadata(DefaultIcon, OnIconChanged));

    /// <summary>Android 图标名（去掉 ic_ 前缀），例如 play / search / nav_ai。</summary>
    public string Icon
    {
        get => (string)GetValue(IconProperty);
        set => SetValue(IconProperty, value);
    }

    private static void OnIconChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        => ((AppIcon)d).Rebuild((string?)e.NewValue);

    private void Rebuild(string? icon)
    {
        _canvas.Children.Clear();

        if (string.IsNullOrWhiteSpace(icon) || !AppIconData.Icons.TryGetValue(icon, out var vector) || vector is null)
        {
            return;
        }

        _canvas.Width = vector.ViewportWidth;
        _canvas.Height = vector.ViewportHeight;

        var brush = ResolveBrush();
        foreach (var item in vector.Paths)
        {
            var path = new Path
            {
                Data = ParseGeometry(item.Data),
                Fill = item.Fill ? brush : null,
                Stroke = item.Stroke ? brush : null,
                StrokeThickness = item.Stroke ? item.StrokeWidth : 0,
                StrokeLineJoin = MapJoin(item.LineJoin),
                StrokeStartLineCap = MapCap(item.LineCap),
                StrokeEndLineCap = MapCap(item.LineCap),
            };
            _canvas.Children.Add(path);
        }
    }

    private void ApplyForeground()
    {
        if (_canvas.Children.Count == 0)
        {
            return;
        }

        var brush = ResolveBrush();
        foreach (var child in _canvas.Children)
        {
            if (child is not Path path) continue;
            if (path.Fill is not null) path.Fill = brush;
            if (path.Stroke is not null) path.Stroke = brush;
        }
    }

    private Brush ResolveBrush()
    {
        if (Foreground is Brush foreground) return foreground;
        if (Application.Current?.Resources.TryGetValue("AppTextSecondaryBrush", out var value) == true
            && value is Brush brush)
        {
            return brush;
        }
        return new SolidColorBrush(Color.FromArgb(0xFF, 0x4A, 0x3A, 0x44));
    }

    private static Geometry ParseGeometry(string data)
        => (Geometry)XamlBindingHelper.ConvertValue(typeof(Geometry), data);

    private static PenLineCap MapCap(string? cap) => cap switch
    {
        "round" => PenLineCap.Round,
        "square" => PenLineCap.Square,
        _ => PenLineCap.Flat,
    };

    private static PenLineJoin MapJoin(string? join) => join switch
    {
        "round" => PenLineJoin.Round,
        "bevel" => PenLineJoin.Bevel,
        _ => PenLineJoin.Miter,
    };
}
