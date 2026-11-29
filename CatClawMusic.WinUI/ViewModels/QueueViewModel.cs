using System.ComponentModel;
using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Models;
using CatClawMusic.Core.Playback;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CatClawMusic.WinUI.ViewModels;

public sealed record QueueUiState
{
    public IReadOnlyList<QueueRow> Rows { get; init; } = Array.Empty<QueueRow>();
    public IReadOnlyList<QueueRow> HistoryRows { get; init; } = Array.Empty<QueueRow>();
    public int Count { get; init; }
    public int HistoryCount { get; init; }
    public int CurrentIndex { get; init; } = -1;
    public PlayMode Mode { get; init; } = PlayMode.ListRepeat;

    public static QueueUiState Empty => new();
}

public interface IQueueViewModel : INotifyPropertyChanged
{
    QueueUiState State { get; }
    void PlayAt(int index);
    Task PlayHistoryAtAsync(int index);
    void Remove(int songId);
    void MoveTo(QueueRow row, int targetIndex);
    void ClearQueue();
    void CycleMode();
}

/// <summary>播放队列页 VM：当前队列（可移出、可上下重排）+ 历史播放（点一行新起队列）。</summary>
public sealed partial class QueueViewModel : ObservableObject, IQueueViewModel
{
    private readonly IPlaybackService _playback;
    private readonly IHistoryRepository _history;
    private readonly IUiDispatcher _ui;

    private QueueUiState _state = QueueUiState.Empty;
    private IReadOnlyList<Song> _historySongs = Array.Empty<Song>();
    private int _lastHistorySongId = -1;
    private string _queueSignature = "";

    public QueueUiState State
    {
        get => _state;
        private set
        {
            _state = value;
            OnPropertyChanged();
        }
    }

    public QueueViewModel(IPlaybackService playback, IHistoryRepository history, IUiDispatcher ui)
    {
        _playback = playback;
        _history = history;
        _ui = ui;
        _playback.Changed += OnPlaybackChanged;
        State = Build(_playback.Snapshot);
        _ = RefreshHistoryAsync();
    }

    private void OnPlaybackChanged(object? sender, PlaybackSnapshot snapshot)
    {
        var currentId = snapshot.CurrentSong?.Id ?? -1;
        bool songChanged = currentId != _lastHistorySongId;
        _lastHistorySongId = currentId;

        // 播放快照每 33ms 来一次；队列页不显示进度，不能每帧重建成百上千行。
        string signature = BuildQueueSignature(snapshot);
        if (signature != _queueSignature)
        {
            _queueSignature = signature;
            _ui.Post(() => State = Build(snapshot));
        }

        if (songChanged) _ = RefreshHistoryAsync();
    }

    private static string BuildQueueSignature(PlaybackSnapshot snapshot)
    {
        var builder = new System.Text.StringBuilder(32 + snapshot.Queue.Count * 8);
        builder.Append(snapshot.Mode).Append('|').Append(snapshot.CurrentIndex).Append('|').Append(snapshot.CurrentSong?.Id ?? -1);
        foreach (var song in snapshot.Queue) builder.Append('|').Append(song.Id);
        return builder.ToString();
    }

    private QueueUiState Build(PlaybackSnapshot snapshot)
    {
        var rows = new List<QueueRow>(snapshot.Queue.Count);
        for (int i = 0; i < snapshot.Queue.Count; i++)
        {
            var song = snapshot.Queue[i];
            rows.Add(new QueueRow(
                i,
                song.Id,
                song.Title,
                song.Artist,
                song.Album,
                song.DurationSeconds,
                song.CoverArtPath ?? song.RemoteCoverPath,
                i == snapshot.CurrentIndex));
        }
        var historyRows = BuildHistoryRows(snapshot.CurrentSong?.Id ?? -1);
        return new QueueUiState
        {
            Rows = rows,
            HistoryRows = historyRows,
            Count = rows.Count,
            HistoryCount = historyRows.Count,
            CurrentIndex = snapshot.CurrentIndex,
            Mode = snapshot.Mode,
        };
    }

    private IReadOnlyList<QueueRow> BuildHistoryRows(int currentSongId)
    {
        var rows = new List<QueueRow>(_historySongs.Count);
        for (int i = 0; i < _historySongs.Count; i++)
        {
            var song = _historySongs[i];
            rows.Add(new QueueRow(
                i,
                song.Id,
                song.Title,
                song.Artist,
                song.Album,
                song.DurationSeconds,
                song.CoverArtPath ?? song.RemoteCoverPath,
                song.Id == currentSongId,
                CanRemove: false,
                CanReorder: false));
        }
        return rows;
    }

    private async Task RefreshHistoryAsync()
    {
        try
        {
            var songs = await _history.GetRecentAsync(100).ConfigureAwait(true);
            _historySongs = songs;
            State = Build(_playback.Snapshot);
        }
        catch
        {
            // 历史读取失败不影响当前队列
        }
    }

    public void PlayAt(int index) => _playback.PlayAt(index);

    public async Task PlayHistoryAtAsync(int index)
    {
        if (index < 0 || index >= _historySongs.Count) return;
        await _playback.PlayAsync(_historySongs, index).ConfigureAwait(true);
    }

    public void Remove(int songId) => _playback.RemoveFromQueue(songId);

    public void MoveUp(QueueRow row)
    {
        if (row.Index <= 0) return;
        _playback.MoveInQueue(row.Index, row.Index - 1);
    }

    public void MoveDown(QueueRow row)
    {
        if (row.Index < 0 || row.Index >= _state.Count - 1) return;
        _playback.MoveInQueue(row.Index, row.Index + 1);
    }

    /// <summary>Android 长按拖动到目标行：允许跨多行，不只一步。</summary>
    public void MoveTo(QueueRow row, int targetIndex)
    {
        if (row.Index < 0 || targetIndex < 0 || targetIndex >= _state.Count || row.Index == targetIndex) return;
        _playback.MoveInQueue(row.Index, targetIndex);
    }

    public void ClearQueue() => _playback.ClearQueue();

    public void CycleMode() => _playback.CycleMode();
}
