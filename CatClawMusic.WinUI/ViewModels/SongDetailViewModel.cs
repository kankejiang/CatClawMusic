using System.Collections.ObjectModel;
using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Lyrics;
using CatClawMusic.Core.Models;
using CommunityToolkit.Mvvm.ComponentModel;
using LyricsDocument = CatClawMusic.Core.Lyrics.Lyrics;

namespace CatClawMusic.WinUI.ViewModels;

public sealed record SongDetailUiState
{
    public bool IsLoading { get; init; }
    public string Title { get; init; } = "正在读取…";
    public string Artist { get; init; } = "";
    public string Album { get; init; } = "—";
    public string Genre { get; init; } = "—";
    public string Year { get; init; } = "—";
    public string Track { get; init; } = "—";
    public string Duration { get; init; } = "—";
    public string Bitrate { get; init; } = "—";
    public string Format { get; init; } = "—";
    public string Size { get; init; } = "—";
    public string Source { get; init; } = "—";
    public string PlayCount { get; init; } = "—";
    public string DateAdded { get; init; } = "—";
    public string FilePath { get; init; } = "";
    public string? CoverPath { get; init; }
    public bool IsFavorite { get; init; }
    public bool CanEditTags { get; init; }
    public bool HasSong { get; init; }
    public string? Error { get; init; }

    public static SongDetailUiState Empty => new();
}

/// <summary>
/// Android SongDetailScreen 的桌面移植：三栏并置（封面 / 歌词 / 歌曲信息），
/// 字段格式全部走 Core 的 SongDetailFormat，保证与 Android 一致。
/// </summary>
public sealed partial class SongDetailViewModel : ObservableObject
{
    private readonly ILibraryRepository _library;
    private readonly ILyricsService _lyrics;
    private readonly IFavoriteRepository _favorites;
    private readonly IPlaybackService _playback;
    private readonly INavigationService _navigation;
    private readonly ILyricsSettingsStore _lyricsSettingsStore;
    private readonly IUiDispatcher _ui;

    private Song? _song;

    /// <summary>原始歌词（未过滤），设置变更时据此重投影。</summary>
    private LyricsDocument? _lyricsDocument;

    /// <summary>是否对歌词去空行（来自设置，默认开）。</summary>
    private bool _removeEmptyLines = true;

    private SongDetailUiState _state = SongDetailUiState.Empty;

    public SongDetailViewModel(
        ILibraryRepository library,
        ILyricsService lyrics,
        IFavoriteRepository favorites,
        IPlaybackService playback,
        INavigationService navigation,
        ILyricsSettingsStore lyricsSettingsStore,
        IUiDispatcher ui)
    {
        _library = library;
        _lyrics = lyrics;
        _favorites = favorites;
        _playback = playback;
        _navigation = navigation;
        _lyricsSettingsStore = lyricsSettingsStore;
        _ui = ui;
        _lyricsSettingsStore.Changed += OnLyricsSettingsChanged;
        _ = LoadLyricsFilterAsync();
    }

    // ---- 歌词空行过滤（设置页「歌词规则 → 去掉空行」，默认开）----
    // 以前这里内联 if (!IsNullOrWhiteSpace(line.Text))，与播放页/全屏歌词三套做法不一致；
    // 现在统一走 Core 的 LyricsFilter，并在加载/设置变更时投影一次。

    private async Task LoadLyricsFilterAsync()
    {
        try
        {
            LyricsSettings settings = await _lyricsSettingsStore.GetAsync().ConfigureAwait(true);
            ApplyLyricsFilter(settings);
        }
        catch
        {
            // 读不到设置就按默认（去空行）显示。
        }
    }

    private void OnLyricsSettingsChanged(object? sender, LyricsSettings settings)
        => _ui.Post(() => ApplyLyricsFilter(settings));

    private void ApplyLyricsFilter(LyricsSettings settings)
    {
        bool remove = settings.Cleanup.RemoveEmptyLines;
        if (remove == _removeEmptyLines && _lyricsDocument is not null) return;
        _removeEmptyLines = remove;
        ApplyLyricsDocument(_lyricsDocument);
    }

    /// <summary>把（过滤后的）歌词行投影到 <see cref="Lyrics"/>；空行开关关闭时保留空行。</summary>
    private void ApplyLyricsDocument(LyricsDocument? document)
    {
        Lyrics.Clear();
        if (document is not null)
        {
            LyricsDocument display = _removeEmptyLines ? LyricsFilter.WithoutEmptyLines(document) : document;
            foreach (LyricLine line in display.Lines) Lyrics.Add(line.Text);
        }

        OnPropertyChanged(nameof(LyricCountText));
        OnPropertyChanged(nameof(HasLyrics));
    }

    public SongDetailUiState State
    {
        get => _state;
        private set
        {
            _state = value;
            OnPropertyChanged();
        }
    }

    public ObservableCollection<string> Lyrics { get; } = new();

    public string LyricCountText => Lyrics.Count.ToString();
    public bool HasLyrics => Lyrics.Count > 0;

    public async Task LoadAsync(int songId)
    {
        if (songId <= 0) return;
        State = SongDetailUiState.Empty with { IsLoading = true };
        _lyricsDocument = null;   // 防上一首的歌词在设置变更重投影时串台
        Lyrics.Clear();
        OnPropertyChanged(nameof(LyricCountText));
        OnPropertyChanged(nameof(HasLyrics));
        try
        {
            Song? song = await _library.GetSongAsync(songId).ConfigureAwait(true);
            if (song is null)
            {
                State = SongDetailUiState.Empty with { IsLoading = false, Error = "歌曲不存在" };
                return;
            }

            _song = song;
            var favoriteIds = await _favorites.GetFavoriteIdsAsync().ConfigureAwait(true);
            State = new SongDetailUiState
            {
                IsLoading = false,
                HasSong = true,
                Title = song.Title,
                Artist = song.Artist,
                Album = Dash(song.Album),
                Genre = Dash(song.Genre),
                Year = Dash(SongDetailFormat.Year(song.Year)),
                Track = Dash(SongDetailFormat.Track(song.TrackNumber)),
                Duration = Dash(SongDetailFormat.Duration(song.DurationSeconds)),
                Bitrate = Dash(SongDetailFormat.Bitrate(song.BitrateKbps)),
                Format = Dash(SongDetailFormat.FileFormat(song.FilePath)),
                Size = Dash(SongDetailFormat.Bytes(song.FileSizeBytes)),
                Source = SourceLabel(song.Source),
                PlayCount = "—",
                DateAdded = Dash(SongDetailFormat.Date(song.DateAdded)),
                FilePath = song.FilePath,
                CoverPath = song.CoverArtPath ?? song.RemoteCoverPath,
                IsFavorite = favoriteIds.Contains(song.Id),
                CanEditTags = CanEditTags(song.FilePath),
            };

            try
            {
                _lyricsDocument = await _lyrics.GetLyricsAsync(song).ConfigureAwait(true);
                ApplyLyricsDocument(_lyricsDocument);
            }
            catch
            {
                // 没有歌词不影响详情页；与 Android 的空列表一致。
            }
        }
        catch (Exception ex)
        {
            State = SongDetailUiState.Empty with { IsLoading = false, Error = ex.Message };
        }
    }

    public async Task PlayAsync()
    {
        if (_song is null) return;
        Song song = _song;
        var queue = await _library.GetSongsAsync().ConfigureAwait(true);
        int index = queue.ToList().FindIndex(item => item.Id == song.Id);
        if (index < 0)
        {
            queue = new[] { song };
            index = 0;
        }
        await _playback.PlayAsync(queue, index).ConfigureAwait(true);
    }

    public async Task ToggleFavoriteAsync()
    {
        if (_song is null) return;
        await _favorites.ToggleAsync(_song.Id).ConfigureAwait(true);
        var ids = await _favorites.GetFavoriteIdsAsync().ConfigureAwait(true);
        State = State with { IsFavorite = ids.Contains(_song.Id) };
    }

    public void OpenBatch() => _navigation.Navigate(AppRoute.Batch);
    public void OpenTools(SongToolsMode mode)
    {
        if (_song is not null)
            _navigation.Navigate(AppRoute.SongTools, new SongToolsTarget(_song.Id, mode));
    }
    public void GoBack() => _navigation.GoBack();

    private static string Dash(string? value)
        => string.IsNullOrWhiteSpace(value) ? "—" : value;

    private static string SourceLabel(SongSource source) => source switch
    {
        SongSource.Local => "本地",
        SongSource.WebDAV => "WebDAV",
        SongSource.SMB => "SMB",
        SongSource.Cache => "缓存",
        _ => "在线",
    };

    private static bool CanEditTags(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        string lower = path.ToLowerInvariant();
        return !(lower.StartsWith("http://") || lower.StartsWith("https://")
                 || lower.StartsWith("smb://") || lower.StartsWith("outer/"));
    }
}
