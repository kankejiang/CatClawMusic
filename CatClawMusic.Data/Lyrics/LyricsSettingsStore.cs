using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Lyrics;
using CatClawMusic.Core.Settings;

namespace CatClawMusic.Data.Lyrics;

/// <summary>
/// 用应用设置 JSON（<see cref="ISettingsStore"/> → settings.json）持久化歌词规则设置。
///
/// 对齐 Android <c>lyrico/settings/LyricoSettingsStore.kt</c>：
///   - 内存缓存一份，批量处理几百首歌时不重复读盘；
///   - 保存后立即生效（无 StateFlow，用 <see cref="ILyricsSettingsStore.Changed"/> 通知）；
///   - 解析失败退回默认值（设置坏了不该让批量/写词整条链路不可用）；
///   - 写入时先读当前 AppSettings 再整份落盘，保证其它设置字段不被覆盖。
/// </summary>
public sealed class LyricsSettingsStore : ILyricsSettingsStore
{
    private readonly ISettingsStore _settings;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private LyricsSettings? _cached;

    public LyricsSettingsStore(ISettingsStore settings)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
    }

    public event EventHandler<LyricsSettings>? Changed;

    public async Task<LyricsSettings> GetAsync(CancellationToken ct = default)
    {
        if (Volatile.Read(ref _cached) is { } cached) return cached;

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_cached is { } loaded) return loaded;
            AppSettings app;
            try
            {
                app = await _settings.LoadAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                // JSON 损坏/IO 失败：本次用默认值，不写入缓存，下次再试读盘。
                return new LyricsSettings();
            }
            loaded = Normalize(app.Lyrics);
            Volatile.Write(ref _cached, loaded);
            return loaded;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SaveAsync(LyricsSettings settings, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        LyricsSettings normalized = Normalize(settings);

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            AppSettings current = await _settings.LoadAsync(ct).ConfigureAwait(false);
            await _settings.SaveAsync(current with { Lyrics = normalized }, ct).ConfigureAwait(false);
            Volatile.Write(ref _cached, normalized);
        }
        finally
        {
            _gate.Release();
        }

        // 事件在锁外触发：订阅方同步回调里再 SaveAsync 不会死锁。
        Changed?.Invoke(this, normalized);
    }

    public Task ResetAsync(CancellationToken ct = default) => SaveAsync(new LyricsSettings(), ct);

    /// <summary>
    /// 把反序列化可能出现的 null 子对象/非法值收敛成可安全使用的默认值
    /// （JSON 里显式写 <c>"Lyrics": null</c> 或子节点 null 都能兜住）。
    /// </summary>
    public static LyricsSettings Normalize(LyricsSettings? settings)
    {
        if (settings is null) return new LyricsSettings();
        var defaults = new LyricsSettings();
        ArtistSplitConfig artistSplit = settings.ArtistSplit ?? defaults.ArtistSplit;
        if (artistSplit.Separators is null) artistSplit = artistSplit with { Separators = ArtistSplitConfig.DefaultSeparators };
        CharacterMapping mapping = settings.CharacterMapping ?? defaults.CharacterMapping;
        if (mapping.Pairs is null) mapping = mapping with { Pairs = CharacterMapping.EmptyPairs };
        return new LyricsSettings
        {
            EditFields = settings.EditFields ?? defaults.EditFields,
            Cleanup = settings.Cleanup ?? defaults.Cleanup,
            ArtistSplit = artistSplit,
            CharacterMapping = mapping,
            // 未知/空格式 key 统一收敛成 PLAIN（与 Android 解码行为一致，且保证 UI 选项能选中）。
            DefaultLyricsFormat = LyricsFormatCatalog.Key(LyricsFormatCatalog.ParseOrDefault(settings.DefaultLyricsFormat)),
            DefaultOverwrite = settings.DefaultOverwrite,
        };
    }
}
