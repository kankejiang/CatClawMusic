using System.Collections.ObjectModel;
using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Download;
using CatClawMusic.Core.Settings;
using CommunityToolkit.Mvvm.ComponentModel;

namespace CatClawMusic.WinUI.ViewModels;

public sealed record DownloadFileRow(string Name, string Path, string SizeText, long SizeBytes);

/// <summary>
/// Android DownloadsScreen 的桌面版：下载目录清单 + 限速/并发档位（Android 侧在设置里，
/// 桌面端放在本页，档位直接写进 IDownloadManager 并持久化到 settings.json）。
/// </summary>
public sealed partial class DownloadsViewModel : ObservableObject
{
    private readonly IDownloadCatalog _catalog;
    private readonly IDownloadManager _manager;
    private readonly ISettingsStore _settingsStore;
    private readonly INavigationService _navigation;
    private string _status = "";
    private string _totalBytesText = "0 B";
    private int _taskCount;
    private int _speedKbps;
    private int _concurrency = 2;
    private AppSettings _settings = new();

    public DownloadsViewModel(
        IDownloadCatalog catalog,
        IDownloadManager manager,
        ISettingsStore settingsStore,
        INavigationService navigation)
    {
        _catalog = catalog;
        _manager = manager;
        _settingsStore = settingsStore;
        _navigation = navigation;
    }

    public string DirectoryPath => _catalog.Directory;
    public ObservableCollection<DownloadFileRow> Files { get; } = new();

    public int TaskCount
    {
        get => _taskCount;
        private set
        {
            _taskCount = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(RunningCount));
            OnPropertyChanged(nameof(DoneCount));
        }
    }

    public int RunningCount => _manager.ActiveDownloads.Count;
    public int DoneCount => _taskCount;
    public string TotalBytesText
    {
        get => _totalBytesText;
        private set
        {
            _totalBytesText = value;
            OnPropertyChanged();
        }
    }

    public string SpeedLimitText => _speedKbps <= 0 ? "不限速" : $"{_speedKbps} KB/s";
    public string ConcurrentText => $"{_concurrency} · 并发下载 · 点按切换";

    public string Status
    {
        get => _status;
        private set
        {
            _status = value;
            OnPropertyChanged();
        }
    }

    /// <summary>从设置恢复档位并应用到下载服务（页面进入时调用一次）。</summary>
    public async Task InitializeAsync()
    {
        _settings = await _settingsStore.LoadAsync().ConfigureAwait(true);
        _speedKbps = DownloadLimits.NormalizeSpeedKbps(_settings.DownloadSpeedKbps);
        _concurrency = Math.Clamp(_settings.DownloadConcurrency, 1, 5);
        _manager.SetSpeedLimitKbps(_speedKbps);
        _manager.SetConcurrentLimit(_concurrency);
        OnPropertyChanged(nameof(SpeedLimitText));
        OnPropertyChanged(nameof(ConcurrentText));
    }

    public async Task CycleSpeedLimitAsync()
    {
        _speedKbps = DownloadLimits.NextSpeedKbps(_speedKbps);
        _manager.SetSpeedLimitKbps(_speedKbps);
        OnPropertyChanged(nameof(SpeedLimitText));
        await PersistAsync().ConfigureAwait(true);
        Status = $"下载限速：{SpeedLimitText}";
    }

    public async Task CycleConcurrencyAsync()
    {
        _concurrency = _concurrency >= 5 ? 1 : _concurrency + 1;
        _manager.SetConcurrentLimit(_concurrency);
        OnPropertyChanged(nameof(ConcurrentText));
        await PersistAsync().ConfigureAwait(true);
        Status = $"并发上限：{_concurrency}";
    }

    private async Task PersistAsync()
    {
        _settings = _settings with { DownloadSpeedKbps = _speedKbps, DownloadConcurrency = _concurrency };
        await _settingsStore.SaveAsync(_settings).ConfigureAwait(true);
    }

    public async Task RefreshAsync()
    {
        Files.Clear();
        var items = await _catalog.ListAsync().ConfigureAwait(true);
        foreach (DownloadFileItem item in items)
        {
            Files.Add(new DownloadFileRow(
                item.Name,
                item.Path,
                FormatSize(item.SizeBytes),
                item.SizeBytes));
        }
        TaskCount = Files.Count;
        long total = await _catalog.TotalBytesAsync().ConfigureAwait(true);
        TotalBytesText = FormatSize(total);
        OnPropertyChanged(nameof(RunningCount));
        Status = Files.Count == 0 ? "还没有下载文件" : $"{Files.Count} 个文件 · {TotalBytesText}";
    }

    public async Task DeleteAsync(DownloadFileRow row)
    {
        bool ok = await _catalog.DeleteAsync(row.Path).ConfigureAwait(true);
        if (!ok) Status = "删除失败";
        await RefreshAsync();
    }

    public void GoBack() => _navigation.GoBack();

    private static string FormatSize(long bytes) => bytes switch
    {
        >= 1024L * 1024 * 1024 => $"{bytes / (1024.0 * 1024 * 1024):0.0} GB",
        >= 1024L * 1024 => $"{bytes / (1024.0 * 1024):0.0} MB",
        >= 1024 => $"{bytes / 1024.0:0} KB",
        _ => $"{bytes} B",
    };
}
