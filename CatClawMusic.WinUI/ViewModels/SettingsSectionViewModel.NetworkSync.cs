using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using CatClawMusic.Core.Network;

namespace CatClawMusic.WinUI.ViewModels;

/// <summary>网络同步分节的「自动同步」设置（对齐 Android NetworkSyncScheduler 的间隔选择）。</summary>
public sealed partial class SettingsSectionViewModel
{
    private int _autoSyncIndex;

    public IReadOnlyList<string> AutoSyncOptions => NetworkSyncRules.IntervalLabels;

    public int AutoSyncIndex
    {
        get => _autoSyncIndex;
        private set
        {
            if (_autoSyncIndex == value) return;
            _autoSyncIndex = value;
            OnPropertyChanged();
        }
    }

    public string LastSyncText => NetworkSyncRules.LastSyncText(_settings.CatClawLastSyncUnixMs);

    internal void OnNetworkSyncSettingsLoaded()
    {
        _autoSyncIndex = NetworkSyncRules.IndexOf(_settings.CatClawAutoSyncMinutes);
        OnPropertyChanged(nameof(AutoSyncIndex));
        OnPropertyChanged(nameof(LastSyncText));
    }

    /// <summary>手动「立即同步」成功后也更新「上次同步」时间，避免自动调度马上又跑一次。</summary>
    internal async Task RecordManualSyncTimeAsync()
    {
        try
        {
            _settings = _settings with { CatClawLastSyncUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() };
            await _settingsStore.SaveAsync(_settings).ConfigureAwait(true);
            OnPropertyChanged(nameof(LastSyncText));
        }
        catch
        {
            // 记录失败不影响同步结果展示。
        }
    }

    /// <summary>页面下拉框变化时调用：立即落盘（当前进程内的调度器下一轮就会读到新间隔）。</summary>
    public async Task SaveAutoSyncAsync(int index)
    {
        if (index < 0 || index >= NetworkSyncRules.IntervalMinutes.Count) return;
        int minutes = NetworkSyncRules.Normalize(NetworkSyncRules.IntervalMinutes[index]);
        int normalized = NetworkSyncRules.IndexOf(minutes);
        AutoSyncIndex = normalized;
        try
        {
            _settings = _settings with { CatClawAutoSyncMinutes = minutes };
            await _settingsStore.SaveAsync(_settings).ConfigureAwait(true);
            CatClawStatusText = minutes == 0
                ? "已关闭自动同步。"
                : $"自动同步已设为{NetworkSyncRules.IntervalLabels[normalized]}。";
        }
        catch (Exception ex)
        {
            CatClawStatusText = "保存自动同步设置失败：" + ex.Message;
        }
    }
}
