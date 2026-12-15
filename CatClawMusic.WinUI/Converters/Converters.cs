using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.UI;

namespace CatClawMusic.WinUI.Converters;

/// <summary>
/// 封面路径/URL → BitmapImage；本地文件不存在或 URL 无效返回 null，让 XAML 落回占位色。
/// 播放页的 State 每 33ms 重建一次，若每次转换都 new BitmapImage，Image 会反复解码并闪白；
/// 这里按路径（本地文件再加 mtime/size）缓存同一个 BitmapImage，依赖属性值不变就不会重绘。
/// </summary>
public sealed class PathToImageSourceConverter : IValueConverter
{
    private const int MaxCacheEntries = 128;

    private readonly Dictionary<string, CacheEntry> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly LinkedList<string> _lru = new();

    private sealed class CacheEntry
    {
        public required BitmapImage Image { get; init; }
        public required LinkedListNode<string> Node { get; init; }
    }

    public object? Convert(object? value, Type targetType, object? parameter, string language)
    {
        if (value is not string path || path.Length == 0) return null;
        try
        {
            bool http = path.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                        path.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
            string key = path;
            if (!http)
            {
                var info = new FileInfo(path);
                if (!info.Exists) return null;
                key = $"{path}|{info.LastWriteTimeUtc.Ticks}|{info.Length}";
            }

            if (_cache.TryGetValue(key, out var cached))
            {
                _lru.Remove(cached.Node);
                _lru.AddLast(cached.Node);
                return cached.Image;
            }

            var image = new BitmapImage();
            image.UriSource = new Uri(path, UriKind.Absolute);
            var node = _lru.AddLast(key);
            _cache[key] = new CacheEntry { Image = image, Node = node };
            if (_cache.Count > MaxCacheEntries)
            {
                var oldest = _lru.First;
                if (oldest is not null)
                {
                    _lru.RemoveFirst();
                    _cache.Remove(oldest.Value);
                }
            }
            return image;
        }
        catch
        {
            return null;
        }
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, string language)
        => throw new NotSupportedException();
}

public sealed class SecondsToTextConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, string language)
    {
        double seconds = value switch
        {
            double d => d,
            int i => i,
            float f => f,
            _ => 0,
        };
        if (double.IsNaN(seconds) || seconds < 0) seconds = 0;
        var span = TimeSpan.FromSeconds(seconds);
        return span.TotalHours >= 1
            ? string.Format(CultureInfo.InvariantCulture, "{0:0}:{1:00}:{2:00}", (int)span.TotalHours, span.Minutes, span.Seconds)
            : string.Format(CultureInfo.InvariantCulture, "{0:00}:{1:00}", span.Minutes, span.Seconds);
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, string language)
        => throw new NotSupportedException();
}

public sealed class BoolToPlayGlyphConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, string language)
        => value is true ? "pause" : "play";

    public object ConvertBack(object? value, Type targetType, object? parameter, string language)
        => throw new NotSupportedException();
}

public sealed class BoolToFavoriteGlyphConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, string language)
        => value is true ? "favorite" : "favorite_border";

    public object ConvertBack(object? value, Type targetType, object? parameter, string language)
        => throw new NotSupportedException();
}

/// <summary>收藏实心时用主文字色，空心时用次文字色，对齐 Android 的 favorite/ favorite_border。</summary>
public sealed class BoolToFavoriteBrushConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, string language)
        => ThemeBrush(value is true ? "AppAccentStrongBrush" : "AppTextSecondaryBrush", Color.FromArgb(255, 0x4D, 0x58, 0x70));

    public object ConvertBack(object? value, Type targetType, object? parameter, string language)
        => throw new NotSupportedException();

    private static Brush ThemeBrush(string key, Color fallback)
        => Application.Current?.Resources.TryGetValue(key, out object? value) == true && value is Brush brush
            ? brush
            : new SolidColorBrush(fallback);
}

public sealed class PlayModeToGlyphConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, string language) => value switch
    {
        CatClawMusic.Core.Playback.PlayMode.SingleRepeat => "repeat_one",
        CatClawMusic.Core.Playback.PlayMode.Shuffle => "shuffle",
        CatClawMusic.Core.Playback.PlayMode.ListRepeat => "repeat_all",
        _ => "repeat_all",
    };

    public object ConvertBack(object? value, Type targetType, object? parameter, string language)
        => throw new NotSupportedException();
}

public sealed class PlayModeToTextConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, string language) => value switch
    {
        CatClawMusic.Core.Playback.PlayMode.SingleRepeat => "单曲循环",
        CatClawMusic.Core.Playback.PlayMode.Shuffle => "随机播放",
        CatClawMusic.Core.Playback.PlayMode.ListRepeat => "列表循环",
        _ => "顺序播放",
    };

    public object ConvertBack(object? value, Type targetType, object? parameter, string language)
        => throw new NotSupportedException();
}

public sealed class EnumToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, string language)
        => value?.ToString() == parameter?.ToString() ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object? value, Type targetType, object? parameter, string language)
        => throw new NotSupportedException();
}

public sealed class BoolToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, string language)
    {
        bool visible = value is true;
        if (parameter is string s && s.Equals("invert", StringComparison.OrdinalIgnoreCase)) visible = !visible;
        return visible ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, string language)
        => throw new NotSupportedException();
}

/// <summary>筛选/操作胶囊：选中用主色 18% 底，未选 6% 白底。</summary>
public sealed class BoolToChipBrushConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, string language)
        => ThemeBrush(value is true ? "AppAccentWeakBrush" : "AppSurfaceSunkenBrush", Color.FromArgb(0x1F, 0x5B, 0x6C, 0xFF));

    public object ConvertBack(object? value, Type targetType, object? parameter, string language)
        => throw new NotSupportedException();

    private static Brush ThemeBrush(string key, Color fallback)
        => Application.Current?.Resources.TryGetValue(key, out object? value) == true && value is Brush brush
            ? brush
            : new SolidColorBrush(fallback);
}

public sealed class BoolToFontWeightConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, string language)
        => value is true ? Microsoft.UI.Text.FontWeights.Bold : Microsoft.UI.Text.FontWeights.SemiBold;

    public object ConvertBack(object? value, Type targetType, object? parameter, string language)
        => throw new NotSupportedException();
}

/// <summary>队列当前行标题走 Android highlightOnSelectedCard：深色主题下用主色，其余行用正文色。</summary>
public sealed class BoolToQueueTitleBrushConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, string language)
        => ThemeBrush(value is true ? "AppAccentStrongBrush" : "AppTextPrimaryBrush", Color.FromArgb(255, 0x14, 0x1A, 0x26));

    public object ConvertBack(object? value, Type targetType, object? parameter, string language)
        => throw new NotSupportedException();

    private static Brush ThemeBrush(string key, Color fallback)
        => Application.Current?.Resources.TryGetValue(key, out object? value) == true && value is Brush brush
            ? brush
            : new SolidColorBrush(fallback);
}

public sealed class BoolToInverseConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, string language)
        => value is not true;

    public object ConvertBack(object? value, Type targetType, object? parameter, string language)
        => value is not true;
}

public sealed class CountToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, string language)
    {
        int count = value is int i ? i : 0;
        bool empty = count == 0;
        bool showWhenEmpty = parameter is string s && s.Equals("empty", StringComparison.OrdinalIgnoreCase);
        return (showWhenEmpty ? empty : !empty) ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, string language)
        => throw new NotSupportedException();
}

public sealed class BoolToOpacityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, string language)
        => value is true ? 1.0 : 0.42;

    public object ConvertBack(object? value, Type targetType, object? parameter, string language)
        => throw new NotSupportedException();
}

/// <summary>歌词行到当前句的距离 → 字号（当前句 17、相邻 14、其他 13，对齐 Android 播放页）。</summary>
public sealed class LyricDistanceToFontSizeConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, string language)
        => value is int distance ? distance switch { 0 => 17.0, 1 => 14.0, _ => 13.0 } : 13.0;

    public object ConvertBack(object? value, Type targetType, object? parameter, string language)
        => throw new NotSupportedException();
}

public sealed class LyricDistanceToFontWeightConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, string language)
        => value is int distance && distance == 0 ? Microsoft.UI.Text.FontWeights.Bold : Microsoft.UI.Text.FontWeights.Normal;

    public object ConvertBack(object? value, Type targetType, object? parameter, string language)
        => throw new NotSupportedException();
}

/// <summary>歌词行透明度：当前句 1、上下相邻 0.75、其余 0.35。</summary>
public sealed class LyricDistanceToOpacityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, string language)
        => value is int distance ? distance switch { 0 => 1.0, 1 => 0.75, _ => 0.35 } : 0.35;

    public object ConvertBack(object? value, Type targetType, object? parameter, string language)
        => throw new NotSupportedException();
}

/// <summary>当前句用主文字色，其余仍用次文字色；透明度和 Android 的 1/0.75/0.35 叠加。</summary>
public sealed class LyricDistanceToForegroundConverter : IValueConverter
{
    private static readonly SolidColorBrush Primary = new(Color.FromArgb(255, 255, 255, 255));
    private static readonly SolidColorBrush Secondary = new(Color.FromArgb(255, 255, 255, 255));

    public object Convert(object? value, Type targetType, object? parameter, string language)
        => value is int distance && distance == 0 ? Primary : Secondary;

    public object ConvertBack(object? value, Type targetType, object? parameter, string language)
        => throw new NotSupportedException();
}

public sealed class IntToTextConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, string language)
        => value is int i ? i.ToString() : "0";

    public object ConvertBack(object? value, Type targetType, object? parameter, string language)
        => throw new NotSupportedException();
}

public sealed class StringToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, string language)
    {
        bool hasText = value is string s && s.Length > 0;
        if (parameter is string p && p.Equals("invert", StringComparison.OrdinalIgnoreCase)) hasText = !hasText;
        return hasText ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, string language)
        => throw new NotSupportedException();
}

public sealed class RatioToPercentConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, string language)
    {
        double ratio = value is double d ? d : 0.0;
        return Math.Clamp(ratio, 0.0, 1.0) * 100.0;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, string language)
        => throw new NotSupportedException();
}

public sealed class StringConcatConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, string language)
        => (parameter is string prefix ? prefix : "") + (value?.ToString() ?? "");

    public object ConvertBack(object? value, Type targetType, object? parameter, string language)
        => throw new NotSupportedException();
}

public sealed class DbToTextConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, string language)
        => value is double db ? $"{db:+0.0;-0.0;0.0} dB" : "0.0 dB";

    public object ConvertBack(object? value, Type targetType, object? parameter, string language)
        => throw new NotSupportedException();
}
/// <summary>取字符串首个可见字符（用于无封面时的首字占位）。</summary>
public sealed class FirstCharConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, string language)
    {
        string text = value?.ToString() ?? "";
        foreach (char c in text)
        {
            if (char.IsWhiteSpace(c)) continue;
            return char.ToUpperInvariant(c).ToString();
        }
        return "?";
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, string language)
        => throw new NotSupportedException();
}

/// <summary>字符串为空时可见（用于显示无封面占位）。</summary>
public sealed class StringEmptyToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, string language)
        => string.IsNullOrWhiteSpace(value?.ToString())
            ? Visibility.Visible
            : Visibility.Collapsed;

    public object ConvertBack(object? value, Type targetType, object? parameter, string language)
        => throw new NotSupportedException();
}
