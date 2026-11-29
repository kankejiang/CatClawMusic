using System.Collections.ObjectModel;
using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Lyrics;
using CatClawMusic.Core.Models;
using CatClawMusic.WinUI.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CatClawMusic.WinUI.ViewModels;

public sealed class BatchChoice : ObservableObject
{
    private bool _isSelected;
    public BatchChoice(string key, string label, bool selected = false)
    {
        Key = key;
        Label = label;
        _isSelected = selected;
    }
    public string Key { get; }
    public string Label { get; }
    public bool IsSelected { get => _isSelected; set { _isSelected = value; OnPropertyChanged(); } }
}

public sealed record BatchSongPickRow(int Id, string Title, string Subtitle, bool IsRemote)
{
    public bool IsSelected { get; init; }
}

public sealed class BatchItemRow
{
    public BatchItemRow(string songTitle, string status, string message, bool ok)
    {
        SongTitle = songTitle;
        Status = status;
        Message = message;
        IsOk = ok;
    }

    public string SongTitle { get; }
    public string Status { get; }
    public string Message { get; }
    public bool IsOk { get; }
}

public sealed class BatchTaskRow : ObservableObject
{
    private string _status = "等待中";
    private int _total;
    private int _done;
    private int _succeeded;
    private int _skipped;
    private int _failed;
    private bool _isFinished;

    public BatchTaskRow(string operationLabel) => OperationLabel = operationLabel;

    public string OperationLabel { get; }
    public string Status { get => _status; set { _status = value; OnPropertyChanged(); } }
    public int Total { get => _total; set { _total = value; OnPropertyChanged(); OnPropertyChanged(nameof(Progress)); } }
    public int Done { get => _done; set { _done = value; OnPropertyChanged(); OnPropertyChanged(nameof(Progress)); } }
    public int Succeeded { get => _succeeded; set { _succeeded = value; OnPropertyChanged(); OnPropertyChanged(nameof(CountText)); } }
    public int Skipped { get => _skipped; set { _skipped = value; OnPropertyChanged(); OnPropertyChanged(nameof(CountText)); } }
    public int Failed { get => _failed; set { _failed = value; OnPropertyChanged(); OnPropertyChanged(nameof(CountText)); } }
    public bool IsFinished { get => _isFinished; set { _isFinished = value; OnPropertyChanged(); } }
    public ObservableCollection<BatchItemRow> Items { get; } = new();
    public double Progress => Total <= 0 ? 0 : Math.Clamp((double)Done / Total, 0, 1);
    public string CountText => $"成功 {Succeeded} · 跳过 {Skipped} · 失败 {Failed}";
}

/// <summary>Android BatchScreen + BatchTasksScreen 的桌面移植；处理器在 Data（BatchFileService）。</summary>
public sealed partial class BatchViewModel : ObservableObject
{
    private readonly ILibraryRepository _library;
    private readonly IBatchFileService _batchFiles;
    private readonly IMusicLibraryRefreshService _refreshBus;
    private readonly INavigationService _navigation;
    private readonly List<BatchSongPickRow> _all = new();
    private readonly HashSet<int> _selected = new();
    private string _query = "";
    private string _renamePattern = "{artist} - {title}";
    private string _setFieldsText = "";
    private string _clearFieldsText = "";
    private string _message = "";
    private BatchChoice _operation;
    private BatchChoice _lyricsFormat;
    private bool _busy;
    private bool _showTasks;
    private bool _overwrite;

    public BatchViewModel(
        ILibraryRepository library,
        IBatchFileService batchFiles,
        INavigationService navigation,
        IMusicLibraryRefreshService refreshBus)
    {
        _library = library;
        _batchFiles = batchFiles;
        _navigation = navigation;
        _refreshBus = refreshBus;
        Operations = new ObservableCollection<BatchChoice>(new[]
        {
            new BatchChoice("matchLyrics", "匹配歌词"),
            new BatchChoice("matchCover", "匹配封面"),
            new BatchChoice("matchMetadata", "匹配元数据"),
            new BatchChoice("editTags", "批量改标签"),
            new BatchChoice("lyricsFormat", "歌词格式转换"),
            new BatchChoice("renameFiles", "重命名文件", true),
            new BatchChoice("replayGain", "ReplayGain"),
        });
        LyricsFormats = new ObservableCollection<BatchChoice>(new[]
        {
            new BatchChoice("PLAIN", "普通 LRC", true),
            new BatchChoice("ENHANCED", "增强 LRC"),
            new BatchChoice("VERBATIM", "逐词 LRC"),
            new BatchChoice("TTML", "TTML"),
        });
        _operation = Operations.First(x => x.Key == "renameFiles");
        _lyricsFormat = LyricsFormats[0];
    }

    public ObservableCollection<BatchSongPickRow> VisibleSongs { get; } = new();
    public ObservableCollection<BatchTaskRow> Tasks { get; } = new();
    public ObservableCollection<BatchItemRow> ActiveTaskItems { get; } = new();

    public ObservableCollection<BatchChoice> Operations { get; }
    public ObservableCollection<BatchChoice> LyricsFormats { get; }

    public string Query
    {
        get => _query;
        set
        {
            if (!SetProperty(ref _query, value)) return;
            ApplyFilter();
        }
    }

    public string RenamePattern
    {
        get => _renamePattern;
        set => SetProperty(ref _renamePattern, value);
    }

    /// <summary>批量改标签：每行「字段=值」，值支持 {artist}/{title}/{album}/{track}/{year} 占位符。</summary>
    public string SetFieldsText
    {
        get => _setFieldsText;
        set => SetProperty(ref _setFieldsText, value);
    }

    /// <summary>批量改标签：要清空的字段，逗号/分号/换行分隔（如 GENRE,COMMENT）。</summary>
    public string ClearFieldsText
    {
        get => _clearFieldsText;
        set => SetProperty(ref _clearFieldsText, value);
    }

    public string Message
    {
        get => _message;
        private set => SetProperty(ref _message, value);
    }

    public BatchChoice Operation
    {
        get => _operation;
        private set
        {
            if (SetProperty(ref _operation, value))
            {
                OnPropertyChanged(nameof(IsRename));
                OnPropertyChanged(nameof(IsLyricsFormat));
                OnPropertyChanged(nameof(IsEditTags));
            }
        }
    }

    public BatchChoice LyricsFormat
    {
        get => _lyricsFormat;
        private set => SetProperty(ref _lyricsFormat, value);
    }

    public bool Busy
    {
        get => _busy;
        private set => SetProperty(ref _busy, value);
    }

    public bool ShowTasks
    {
        get => _showTasks;
        set => SetProperty(ref _showTasks, value);
    }

    public bool Overwrite
    {
        get => _overwrite;
        private set => SetProperty(ref _overwrite, value);
    }

    public bool IsRename => Operation.Key == "renameFiles";
    public bool IsLyricsFormat => Operation.Key is "matchLyrics" or "lyricsFormat";
    public bool IsEditTags => Operation.Key == "editTags";
    public int SelectedCount => _selected.Count;
    public string SelectedText => $"已选 {_selected.Count} 首";
    public bool HasTasks => Tasks.Count > 0;

    public async Task LoadAsync()
    {
        _all.Clear();
        var songs = await _library.GetSongsAsync().ConfigureAwait(true);
        foreach (Song song in songs)
        {
            string sub = string.Join(" · ", new[]
            {
                song.Artist, song.Album,
            }.Where(x => !string.IsNullOrWhiteSpace(x)));
            _all.Add(new BatchSongPickRow(song.Id, song.Title, sub, song.IsRemote));
        }
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        string q = Query.Trim();
        VisibleSongs.Clear();
        foreach (BatchSongPickRow row in _all)
        {
            if (q.Length > 0 &&
                !row.Title.Contains(q, StringComparison.OrdinalIgnoreCase) &&
                !row.Subtitle.Contains(q, StringComparison.OrdinalIgnoreCase))
                continue;
            VisibleSongs.Add(row with { IsSelected = _selected.Contains(row.Id) });
        }
    }

    [RelayCommand]
    private void Toggle(BatchSongPickRow? row)
    {
        if (row is null) return;
        if (!_selected.Remove(row.Id)) _selected.Add(row.Id);
        Replace(row);
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(SelectedText));
    }

    private void Replace(BatchSongPickRow row)
    {
        int index = VisibleSongs.IndexOf(row);
        if (index >= 0) VisibleSongs[index] = row with { IsSelected = _selected.Contains(row.Id) };
    }

    [RelayCommand]
    private void SelectAllVisible()
    {
        foreach (BatchSongPickRow row in VisibleSongs) _selected.Add(row.Id);
        ApplyFilter();
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(SelectedText));
    }

    [RelayCommand]
    private void ClearSelection()
    {
        _selected.Clear();
        ApplyFilter();
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(SelectedText));
    }

    [RelayCommand]
    private void ChooseOperation(string? key)
    {
        BatchChoice? option = Operations.FirstOrDefault(x => x.Key == key);
        if (option is null) return;
        foreach (BatchChoice choice in Operations) choice.IsSelected = ReferenceEquals(choice, option);
        Operation = option;
    }

    [RelayCommand]
    private void ChooseLyricsFormat(string? key)
    {
        BatchChoice? option = LyricsFormats.FirstOrDefault(x => x.Key == key);
        if (option is null) return;
        foreach (BatchChoice choice in LyricsFormats) choice.IsSelected = ReferenceEquals(choice, option);
        LyricsFormat = option;
    }

    [RelayCommand]
    private void ToggleOverwrite() => Overwrite = !Overwrite;

    [RelayCommand]
    private void ToggleTasks() => ShowTasks = !ShowTasks;

    [RelayCommand]
    private void OpenTask(BatchTaskRow? task)
    {
        if (task is null) return;
        ActiveTaskItems.Clear();
        foreach (BatchItemRow item in task.Items) ActiveTaskItems.Add(item);
        ShowTasks = true;
    }

    [RelayCommand]
    private async Task StartAsync()
    {
        if (Busy || _selected.Count == 0) return;
        if (!BatchOperations.TryParse(Operation.Key, out BatchOperationKind operation)) return;

        var task = new BatchTaskRow(Operation.Label);
        Tasks.Insert(0, task);
        OnPropertyChanged(nameof(HasTasks));
        ActiveTaskItems.Clear();
        var requests = new List<BatchItemRequest>();

        foreach (int id in _selected)
        {
            Song? song = await _library.GetSongAsync(id).ConfigureAwait(true);
            if (song is null) continue;
            requests.Add(new BatchItemRequest(song.Id, song.Title, song.Artist, song.Album,
                song.TrackNumber, song.Year, song.FilePath, song.DurationSeconds));
        }
        task.Total = requests.Count;
        if (requests.Count == 0)
        {
            task.Status = "没有可处理的本地歌曲";
            task.IsFinished = true;
            return;
        }

        Busy = true;
        task.Status = "执行中";
        try
        {
            BatchOptions options = BuildOptions();
            var progress = new Progress<BatchProgress>(p =>
            {
                task.Status = $"执行中 {p.Done}/{p.Total}";
                Message = p.CurrentTitle;
                Notify(task);
            });
            var results = await _batchFiles
                .RunAsync(operation, requests, options, progress)
                .ConfigureAwait(true);
            foreach (BatchItemResult result in results)
            {
                switch (result.Outcome)
                {
                    case BatchItemOutcome.Success:
                        task.Succeeded++;
                        AddItem(task, result.SongTitle, "成功", result.Message, true);
                        break;
                    case BatchItemOutcome.Skipped:
                        task.Skipped++;
                        AddItem(task, result.SongTitle, "跳过", result.Message, false);
                        break;
                    default:
                        task.Failed++;
                        AddItem(task, result.SongTitle, "失败", result.Message, false);
                        break;
                }
                task.Done++;
                Notify(task);
            }
            task.Status = task.Succeeded == 0 && task.Failed == 0 ? "已跳过" : "已完成";
            task.IsFinished = true;
            Notify(task);
            Message = task.Failed > 0
                ? $"批量任务完成：{task.CountText}（{FirstFailure(task)}）"
                : $"批量任务完成：{task.CountText}";
            // 批量改的是曲库整体：通知各页面刷新（总线会按「当前曲目」补发一次单曲通知）。
            if (task.Succeeded > 0 || task.Skipped > 0)
                _refreshBus.NotifyLibraryChanged("批量任务完成");
        }
        catch (Exception ex)
        {
            task.Status = "失败";
            task.IsFinished = true;
            Message = ex.Message;
            // 中断前可能已写回若干首，同样广播一次，避免界面停留在旧数据。
            _refreshBus.NotifyLibraryChanged("批量任务中断");
        }
        finally
        {
            Busy = false;
        }
    }

    private BatchOptions BuildOptions() => new()
    {
        Overwrite = Overwrite,
        LyricsFormat = LyricsFormatCatalog.ParseOrDefault(LyricsFormat.Key),
        RenamePattern = RenamePattern,
        SetFields = ParseSetFields(SetFieldsText),
        ClearFields = ParseClearFields(ClearFieldsText),
        // “覆盖已有”关掉时，改标签只补空字段（与 Android BatchOptions.onlyFillMissing 默认一致）。
        OnlyFillMissing = !Overwrite,
    };

    private static Dictionary<string, string> ParseSetFields(string text)
    {
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string line in text.Replace("\r\n", "\n").Split('\n'))
        {
            string trimmed = line.Trim();
            if (trimmed.Length == 0) continue;
            int separator = trimmed.IndexOf('=');
            if (separator <= 0) continue;
            string key = trimmed[..separator].Trim();
            string value = trimmed[(separator + 1)..].Trim();
            if (key.Length > 0) fields[key] = value;
        }
        return fields;
    }

    private static List<string> ParseClearFields(string text)
    {
        var fields = new List<string>();
        foreach (string raw in text.Split(new[] { ',', '，', ';', '；', '\n', '\r' }))
        {
            string key = raw.Trim();
            if (key.Length > 0) fields.Add(key);
        }
        return fields;
    }

    private static string FirstFailure(BatchTaskRow task)
        => task.Items.FirstOrDefault(x => x.Status == "失败")?.Message ?? "";

    private void AddItem(BatchTaskRow task, string title, string status, string message, bool ok)
    {
        var item = new BatchItemRow(title, status, message, ok);
        task.Items.Add(item);
        ActiveTaskItems.Add(item);
    }

    private void Notify(BatchTaskRow task)
    {
        OnPropertyChanged(nameof(Tasks));
        OnPropertyChanged(nameof(HasTasks));
    }

    [RelayCommand]
    private void ClearFinished()
    {
        foreach (BatchTaskRow task in Tasks.Where(t => t.IsFinished).ToList())
            Tasks.Remove(task);
        OnPropertyChanged(nameof(HasTasks));
    }

    [RelayCommand]
    private void DeleteTask(BatchTaskRow? task)
    {
        if (task is not null) Tasks.Remove(task);
        OnPropertyChanged(nameof(HasTasks));
    }

    [RelayCommand]
    private void GoBack() => _navigation.GoBack();
}
