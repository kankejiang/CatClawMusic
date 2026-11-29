using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Lyrics;
using CatClawMusic.Core.Settings;

namespace CatClawMusic.Data.Lyrics;

/// <summary>
/// 桌面歌词设置的持久化：复用应用设置 JSON（<see cref="ISettingsStore"/>），
/// 把 AppSettings 的 DesktopLyrics* 字段映射成 <see cref="DesktopLyricSettings"/> 强类型快照。
///
/// 读取口径（与 Android 一致）：
///   - 一律先 <see cref="DesktopLyricSettings.Normalize"/>：字号 14..32、黑底透明度 0..1、
///     纵向比例 0.1..0.95、颜色非法回退默认、未知行模式回退双行；
///   - 旧 <c>DesktopLyricsFontSize</c> 默认 30 在合法范围内 → 保持 30（不是越界值）；
///     新装默认也沿用 30，升级前后观感不变；
///   - 旧 <c>DesktopLyricsOpacity</c> 表示窗口整体不透明度（0.92），语义与新增的
///     <see cref="DesktopLyricSettings.BackgroundOpacity"/>（黑底 alpha，默认 0.3）不同：读取/保存都不碰旧字段。
///
/// 与 <c>LyricsSettingsStore</c> 同样的并发约定：内存缓存 + 保存后立即生效 + 坏配置回退默认。
/// </summary>
public sealed class DesktopLyricSettingsStore : IDesktopLyricSettingsStore
{
    private readonly ISettingsStore _settings;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private DesktopLyricSettings? _cached;

    public DesktopLyricSettingsStore(ISettingsStore settings)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
    }

    public event EventHandler<DesktopLyricSettings>? Changed;

    public async Task<DesktopLyricSettings> GetAsync(CancellationToken ct = default)
    {
        if (Volatile.Read(ref _cached) is { } cached) return cached;

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_cached is { } loaded) return loaded;
            DesktopLyricSettings settings;
            try
            {
                AppSettings app = await _settings.LoadAsync(ct).ConfigureAwait(false);
                settings = ToSettings(app);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                // JSON 损坏/IO 失败：本次用 Core 默认值，不写缓存，下次再试读盘。
                return new DesktopLyricSettings();
            }
            Volatile.Write(ref _cached, settings);
            return settings;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SaveAsync(DesktopLyricSettings settings, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        DesktopLyricSettings normalized = settings.Normalize();

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            AppSettings current = await _settings.LoadAsync(ct).ConfigureAwait(false);
            await _settings.SaveAsync(ToAppSettings(current, normalized), ct).ConfigureAwait(false);
            Volatile.Write(ref _cached, normalized);
        }
        finally
        {
            _gate.Release();
        }

        // 事件在锁外触发：订阅方同步回调里再 SaveAsync 不会死锁。
        Changed?.Invoke(this, normalized);
    }

    /// <summary>恢复为 AppSettings 的桌面歌词默认值（字号沿用旧默认 30，其它同 Core 默认）。</summary>
    public Task ResetAsync(CancellationToken ct = default)
        => SaveAsync(ToSettings(new AppSettings()), ct);

    /// <summary>AppSettings → 强类型快照（已 Normalize）：老 JSON 缺失/非法值在这层收敛。</summary>
    public static DesktopLyricSettings ToSettings(AppSettings app)
    {
        ArgumentNullException.ThrowIfNull(app);
        var settings = new DesktopLyricSettings
        {
            Enabled = app.DesktopLyricsEnabled,
            Topmost = app.DesktopLyricsTopmost,
            FontSize = app.DesktopLyricsFontSize,
            TextColor = app.DesktopLyricsTextColor ?? DesktopLyricSettings.DefaultTextColor,
            HighlightColor = app.DesktopLyricsHighlightColor ?? DesktopLyricSettings.DefaultHighlightColor,
            BackgroundOpacity = app.DesktopLyricsBackgroundOpacity,
            PosYRatio = app.DesktopLyricsPosYRatio,
            Locked = app.DesktopLyricsLocked,
            LineMode = (DesktopLyricLineMode)app.DesktopLyricsLineMode,
        };
        return settings.Normalize();
    }

    /// <summary>强类型快照 → AppSettings（只覆盖桌面歌词字段，其它字段原样带过去；不动旧 DesktopLyricsOpacity）。</summary>
    public static AppSettings ToAppSettings(AppSettings current, DesktopLyricSettings settings)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(settings);
        DesktopLyricSettings normalized = settings.Normalize();
        return current with
        {
            DesktopLyricsEnabled = normalized.Enabled,
            DesktopLyricsTopmost = normalized.Topmost,
            DesktopLyricsFontSize = normalized.FontSize,
            DesktopLyricsTextColor = normalized.TextColor,
            DesktopLyricsHighlightColor = normalized.HighlightColor,
            DesktopLyricsBackgroundOpacity = normalized.BackgroundOpacity,
            DesktopLyricsPosYRatio = normalized.PosYRatio,
            DesktopLyricsLocked = normalized.Locked,
            DesktopLyricsLineMode = (int)normalized.LineMode,
        };
    }
}
