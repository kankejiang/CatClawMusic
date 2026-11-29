using CommunityToolkit.Mvvm.ComponentModel;

namespace CatClawMusic.WinUI.ViewModels;

public enum LibraryTab
{
    Songs,
    Albums,
    Artists,
    Favorites,
    Recent,
}

public sealed record SongRow(
    int Id,
    string Title,
    string Artist,
    string Album,
    int DurationSeconds,
    string? CoverPath,
    bool IsFavorite = false);

public sealed record AlbumRow(
    int Id,
    string Title,
    string? Artist,
    int SongCount,
    int Year,
    string? CoverPath);

public sealed record ArtistRow(
    int Id,
    string Name,
    int SongCount,
    string? CoverPath);

public sealed record QueueRow(
    int Index,
    int Id,
    string Title,
    string Artist,
    string Album,
    int DurationSeconds,
    string? CoverPath,
    bool IsCurrent,
    bool CanRemove = true,
    bool CanReorder = true)
{
    /// <summary>Android 队列无封面时显示 1 起的曲目序号。</summary>
    public int DisplayIndex => Index + 1;
}

public sealed record PlaylistRow(
    int Id,
    string Name,
    int SongCount,
    bool IsSystem,
    string Initial,
    long UpdatedAt);

/// <summary>
/// 歌词行视图模型。列表在歌词/窗口变化时整批换新；播放进度只刷新 FillProgress，
/// 避免每帧重建列表导致 ListView 滚动位置抖动。
/// </summary>
public sealed class LyricRow : ObservableObject
{
    public LyricRow(long startMs, string text, string? translation, bool isActive, string? roma = null, int distance = int.MaxValue)
    {
        StartMs = startMs;
        Text = text;
        Translation = translation;
        Roma = roma;
        _isActive = isActive;
        _distance = distance;
    }

    public long StartMs { get; }
    public string Text { get; }
    public string? Translation { get; }
    public string? Roma { get; }

    private int _distance;
    public int Distance
    {
        get => _distance;
        set
        {
            if (_distance == value) return;
            _distance = value;
            OnPropertyChanged(nameof(Distance));
        }
    }

    private bool _isActive;
    public bool IsActive
    {
        get => _isActive;
        set
        {
            if (_isActive == value) return;
            _isActive = value;
            OnPropertyChanged(nameof(IsActive));
        }
    }

    private double _fillProgress;
    public double FillProgress
    {
        get => _fillProgress;
        set
        {
            double clamped = Math.Clamp(value, 0.0, 1.0);
            if (Math.Abs(_fillProgress - clamped) < 0.0001) return;
            _fillProgress = clamped;
            OnPropertyChanged(nameof(FillProgress));
        }
    }
}

public sealed record SpectrumBar(double Height);
