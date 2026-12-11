using System;
using System.Threading;
using System.Threading.Tasks;
using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Network;
using CatClawMusic.Core.Settings;

namespace CatClawMusic.WinUI.Services;

/// <summary>
/// CatClaw Server 自动同步调度（对齐 Android <c>NetworkSyncScheduler</c>）：
/// 进程内每分钟检查一次间隔设置，到点且已配置服务器时执行导入，成功后落盘「上次同步」。
/// 失败不更新时间，下一轮继续重试；所有异常静默，不影响播放。
/// </summary>
public sealed class NetworkSyncScheduler : IDisposable
{
    private static readonly TimeSpan FirstCheck = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan CheckInterval = TimeSpan.FromMinutes(1);

    private readonly ICatClawServerSyncService _sync;
    private readonly ISettingsStore _settingsStore;
    private readonly IMusicLibraryRefreshService _libraryRefresh;

    private Timer? _timer;
    private int _ticking;

    public NetworkSyncScheduler(
        ICatClawServerSyncService sync,
        ISettingsStore settingsStore,
        IMusicLibraryRefreshService libraryRefresh)
    {
        _sync = sync;
        _settingsStore = settingsStore;
        _libraryRefresh = libraryRefresh;
    }

    public void Start()
    {
        if (_timer is not null) return;
        _timer = new Timer(_ => _ = TickAsync(), null, FirstCheck, CheckInterval);
    }

    /// <summary>单次检查（测试/手动触发也可用）：到点则同步。</summary>
    internal async Task TickAsync()
    {
        if (Interlocked.Exchange(ref _ticking, 1) == 1) return;
        try
        {
            AppSettings settings = await _settingsStore.LoadAsync().ConfigureAwait(false);
            if (!NetworkSyncRules.ShouldSync(
                    settings.CatClawAutoSyncMinutes,
                    settings.CatClawLastSyncUnixMs,
                    DateTimeOffset.UtcNow))
            {
                return;
            }

            if (!_sync.IsConfigured) return;

            await _sync.SyncAsync().ConfigureAwait(false);
            if (_sync.LastError is not null) return;

            AppSettings latest = await _settingsStore.LoadAsync().ConfigureAwait(false);
            await _settingsStore.SaveAsync(latest with
            {
                CatClawLastSyncUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            }).ConfigureAwait(false);
            _libraryRefresh.NotifyLibraryChanged("CatClaw Server 自动同步完成");
        }
        catch
        {
            // 自动同步失败静默：设置页会显示 LastError，下一轮自动重试。
        }
        finally
        {
            Interlocked.Exchange(ref _ticking, 0);
        }
    }

    public void Dispose()
    {
        _timer?.Dispose();
        _timer = null;
    }
}
