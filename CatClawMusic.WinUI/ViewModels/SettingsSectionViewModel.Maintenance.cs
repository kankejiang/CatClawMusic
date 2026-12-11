using System;
using System.Threading.Tasks;
using CatClawMusic.Core.Audio;
using CatClawMusic.Core.Settings;
using CommunityToolkit.Mvvm.Input;

namespace CatClawMusic.WinUI.ViewModels;

/// <summary>
/// 通用设置的「维护」部分（对齐 Android SettingsGeneralPage 的 CacheSize / DangerZone）：
/// 远程缓存上限、重置全部设置。
/// </summary>
public sealed partial class SettingsSectionViewModel
{
    private int _cacheLimitMb = AudioCacheRules.DefaultCacheSizeMb;
    private string _resetSettingsStatus = "";

    /// <summary>远程缓存上限（MB）。写盘由页面在拖动结束时调用 <see cref="SaveCacheLimitAsync"/>。</summary>
    public double CacheLimitMb
    {
        get => _cacheLimitMb;
        set
        {
            int clamped = AudioCacheRules.ClampSizeMb((int)Math.Round(value));
            if (_cacheLimitMb == clamped) return;
            _cacheLimitMb = clamped;
            OnPropertyChanged();
            OnPropertyChanged(nameof(CacheLimitText));
        }
    }

    public string CacheLimitText => $"{_cacheLimitMb} MB";

    public string ResetSettingsStatus
    {
        get => _resetSettingsStatus;
        private set
        {
            if (_resetSettingsStatus == value) return;
            _resetSettingsStatus = value;
            OnPropertyChanged();
        }
    }

    /// <summary>LoadAsync 读盘后同步缓存上限滑块的初始值。</summary>
    internal void OnSettingsLoaded()
    {
        _cacheLimitMb = AudioCacheRules.ClampSizeMb(_settings.RemoteCacheLimitMb);
        OnPropertyChanged(nameof(CacheLimitMb));
        OnPropertyChanged(nameof(CacheLimitText));
    }

    public async Task SaveCacheLimitAsync()
    {
        try
        {
            _settings = _settings with { RemoteCacheLimitMb = _cacheLimitMb };
            await _settingsStore.SaveAsync(_settings).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            ResetSettingsStatus = "缓存上限保存失败：" + ex.Message;
        }
    }

    /// <summary>恢复默认设置；曲库、数据库与音频文件不受影响。</summary>
    [RelayCommand]
    private async Task ResetAllSettingsAsync()
    {
        ResetSettingsStatus = "正在恢复默认设置…";
        try
        {
            await _settingsStore.SaveAsync(new AppSettings()).ConfigureAwait(true);
            _settings = await _settingsStore.LoadAsync().ConfigureAwait(true);
            OnSettingsLoaded();
            await Settings.LoadAsync().ConfigureAwait(true);
            ResetSettingsStatus = "已恢复默认设置。曲库与文件未受影响；建议重启应用，让主题/桌面歌词等完全生效。";
        }
        catch (Exception ex)
        {
            ResetSettingsStatus = "重置失败：" + ex.Message;
        }
    }
}
