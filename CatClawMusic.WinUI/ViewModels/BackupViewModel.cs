using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Backup;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CatClawMusic.WinUI.ViewModels;

public sealed record BackupFileRow(string Path, string Name, string SizeText);

public sealed record BackupUiState
{
    public bool Busy { get; init; }
    public double Percent { get; init; }
    public string Message { get; init; } = "";
    public string? Error { get; init; }
    public string BackupDirectory { get; init; } = "";
    public IReadOnlyList<BackupFileRow> Files { get; init; } = Array.Empty<BackupFileRow>();
    public bool Playlists { get; init; } = true;
    public bool PlayHistory { get; init; } = true;
    public bool Favorites { get; init; } = true;
    public bool Artists { get; init; } = true;
    public bool ArtistCovers { get; init; } = true;

    public bool HasFiles => Files.Count > 0;
    public bool NoneSelected => !Playlists && !PlayHistory && !Favorites && !Artists && !ArtistCovers;
    public bool AllSelected => Playlists && PlayHistory && Favorites && Artists && ArtistCovers;

    public static BackupUiState Empty => new();
}

/// <summary>备份与恢复 VM。服务在 Data 层，页面只看到 `IBackupService` 和进度。</summary>
public sealed partial class BackupViewModel : ObservableObject
{
    private readonly IBackupService _service;
    private readonly IUiDispatcher _ui;
    private readonly INavigationService _navigation;

    private BackupUiState _state = BackupUiState.Empty;

    public BackupUiState State
    {
        get => _state;
        private set
        {
            _state = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(CanCreate));
            OnPropertyChanged(nameof(CanSelectAll));
            OnPropertyChanged(nameof(CanRestore));
        }
    }

    public bool CanCreate => !State.Busy && !State.NoneSelected;
    public bool CanSelectAll => !State.Busy && !State.AllSelected;
    public bool CanRestore => !State.Busy && !State.NoneSelected;

    public BackupViewModel(IBackupService service, IUiDispatcher ui, INavigationService navigation)
    {
        _service = service;
        _ui = ui;
        _navigation = navigation;
    }

    [RelayCommand]
    private void GoBack() => _navigation.GoBack();

    public async Task LoadAsync()
    {
        try
        {
            var files = await _service.ListAsync().ConfigureAwait(true);
            State = new BackupUiState
            {
                BackupDirectory = _service.BackupDirectory,
                Files = files.Select(f => new BackupFileRow(f.Path, f.Name, f.SizeText)).ToList(),
            };
        }
        catch (Exception ex)
        {
            Update(s => s with { Error = ex.Message });
        }
    }

    public void Toggle(BackupItems flag, bool selected)
    {
        Update(s => s with
        {
            Playlists = flag == BackupItems.Playlists ? selected : s.Playlists,
            PlayHistory = flag == BackupItems.PlayHistory ? selected : s.PlayHistory,
            Favorites = flag == BackupItems.Favorites ? selected : s.Favorites,
            Artists = flag == BackupItems.Artists ? selected : s.Artists,
            ArtistCovers = flag == BackupItems.ArtistCovers ? selected : s.ArtistCovers,
        });
    }

    public void SelectAll()
    {
        Update(s => s with
        {
            Playlists = true, PlayHistory = true, Favorites = true, Artists = true, ArtistCovers = true,
        });
    }

    [RelayCommand]
    private async Task CreateBackup()
    {
        var items = SelectedItems();
        if (items == BackupItems.None || State.Busy) return;
        Update(s => s with { Busy = true, Percent = 0, Error = null, Message = "准备备份…" });
        try
        {
            var progress = new Progress<BackupProgress>(p => _ui.Post(() =>
                Update(s => s with { Percent = p.Percent / 100.0, Message = p.Message })));
            var file = await _service.CreateAsync(items, progress).ConfigureAwait(true);
            var files = await _service.ListAsync().ConfigureAwait(true);
            Update(s => s with
            {
                Busy = false,
                Percent = 1,
                Message = $"已生成 {file.Name}（{file.SizeText}）",
                Files = files.Select(f => new BackupFileRow(f.Path, f.Name, f.SizeText)).ToList(),
            });
        }
        catch (Exception ex)
        {
            Update(s => s with { Busy = false, Error = ex.Message, Message = "备份失败" });
        }
    }

    public async Task RestoreAsync(BackupFileRow file)
    {
        var items = SelectedItems();
        if (items == BackupItems.None || State.Busy) return;
        Update(s => s with { Busy = true, Percent = 0, Error = null, Message = $"正在从 {file.Name} 恢复…" });
        try
        {
            var progress = new Progress<BackupProgress>(p => _ui.Post(() =>
                Update(s => s with { Percent = p.Percent / 100.0, Message = p.Message })));
            await _service.RestoreAsync(file.Path, items, progress).ConfigureAwait(true);
            Update(s => s with { Busy = false, Percent = 1, Message = $"已从 {file.Name} 恢复" });
        }
        catch (Exception ex)
        {
            Update(s => s with { Busy = false, Error = ex.Message, Message = "恢复失败" });
        }
    }

    private BackupItems SelectedItems()
    {
        var items = BackupItems.None;
        if (State.Playlists) items |= BackupItems.Playlists;
        if (State.PlayHistory) items |= BackupItems.PlayHistory;
        if (State.Favorites) items |= BackupItems.Favorites;
        if (State.Artists) items |= BackupItems.Artists;
        if (State.ArtistCovers) items |= BackupItems.ArtistCovers;
        return items;
    }

    private void Update(Func<BackupUiState, BackupUiState> change)
    {
        State = change(State);
    }
}
