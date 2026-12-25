using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Playback;
using CatClawMusic.Core.Settings;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CatClawMusic.WinUI.ViewModels;

public sealed record ShellUiState
{
    public bool HasSong { get; init; }
    public string Title { get; init; } = "未在播放";
    public string Artist { get; init; } = "选择一首歌开始";
    public string? CoverPath { get; init; }
    public bool IsPlaying { get; init; }
    public double PositionSeconds { get; init; }
    public double DurationSeconds { get; init; }
    public PlayMode Mode { get; init; } = PlayMode.ListRepeat;
    public int QueueCount { get; init; }
    public float Volume { get; init; } = 0.8f;

    public static ShellUiState Empty => new();
}

/// <summary>外壳 VM：底部播放条 + 导航栏状态。所有命令只调 Core 接口。</summary>
public sealed partial class ShellViewModel : ObservableObject
{
    private readonly IPlaybackService _playback;
    private readonly INavigationService _navigation;
    private readonly IUiDispatcher _ui;
    private readonly IWindowStateStore _windowState;

    private ShellUiState _state = ShellUiState.Empty;

    public ShellUiState State
    {
        get => _state;
        private set
        {
            _state = value;
            OnPropertyChanged();
        }
    }

    public ShellViewModel(
        IPlaybackService playback,
        INavigationService navigation,
        IUiDispatcher ui,
        IWindowStateStore windowState)
    {
        _playback = playback;
        _navigation = navigation;
        _ui = ui;
        _windowState = windowState;
        _playback.Changed += OnPlaybackChanged;
    }

    /// <summary>上次关闭主窗口时记下的尺寸；首次启动还没有记录时为 null。</summary>
    public WindowPlacement? LoadWindowPlacement() => _windowState.Load();

    /// <summary>关闭主窗口前记下当前尺寸，下次启动按它恢复。</summary>
    public void SaveWindowPlacement(WindowPlacement placement) => _windowState.Save(placement);

    public void Start()
    {
        State = Build(_playback.Snapshot);
        // 有歌时直接进「正在播放」；没歌时进「发现」，第一时间看到液态玻璃主框架。
        _navigation.Navigate(State.IsPlaying ? AppRoute.NowPlaying : AppRoute.Discover);
    }

    private void OnPlaybackChanged(object? sender, PlaybackSnapshot snapshot)
        => _ui.Post(() => State = Build(snapshot));

    private static ShellUiState Build(PlaybackSnapshot snapshot)
    {
        var song = snapshot.CurrentSong;
        return new ShellUiState
        {
            HasSong = song is not null,
            Title = song?.Title ?? "未在播放",
            Artist = song?.Artist ?? "选择一首歌开始",
            CoverPath = song?.CoverArtPath ?? song?.RemoteCoverPath,
            IsPlaying = snapshot.IsPlaying,
            PositionSeconds = snapshot.PositionSeconds,
            DurationSeconds = snapshot.DurationSeconds > 0
                ? snapshot.DurationSeconds
                : song?.DurationSeconds ?? 0,
            Mode = snapshot.Mode,
            QueueCount = snapshot.Queue.Count,
            Volume = snapshot.Volume,
        };
    }

    [RelayCommand]
    private void OpenDiscover() => _navigation.Navigate(AppRoute.Discover);

    [RelayCommand]
    private void OpenLibrary() => _navigation.Navigate(AppRoute.Library);

    [RelayCommand]
    private void OpenPlaylists() => _navigation.Navigate(AppRoute.Playlists);

    [RelayCommand]
    private void OpenNowPlaying() => _navigation.Navigate(AppRoute.NowPlaying);

    [RelayCommand]
    private void OpenQueue() => _navigation.Navigate(AppRoute.Queue);

    [RelayCommand]
    private void OpenSettings() => _navigation.Navigate(AppRoute.Settings);

    [RelayCommand]
    private void OpenStatistics() => _navigation.Navigate(AppRoute.Statistics);

    [RelayCommand]
    private void OpenRemote() => _navigation.Navigate(AppRoute.Remote);

    [RelayCommand]
    private void OpenOnline() => _navigation.Navigate(AppRoute.Online);

    [RelayCommand]
    private void OpenFullLyrics() => _navigation.Navigate(AppRoute.FullLyrics);

    [RelayCommand]
    private void OpenDownloads() => _navigation.Navigate(AppRoute.Downloads);

    [RelayCommand]
    private void OpenBatch() => _navigation.Navigate(AppRoute.Batch);

    [RelayCommand]
    private void OpenSongTools() => _navigation.Navigate(AppRoute.SongTools);

    [RelayCommand]
    private void OpenAssistant() => _navigation.Navigate(AppRoute.Assistant);

    public void SeekTo(double seconds) => _playback.SeekTo(seconds);

    [RelayCommand]
    private void TogglePlayback() => _playback.TogglePlayPause();

    [RelayCommand]
    private void Next() => _playback.Next();

    [RelayCommand]
    private void Previous() => _playback.Previous();

    [RelayCommand]
    private void CycleMode() => _playback.CycleMode();
}
