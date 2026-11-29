using CatClawMusic.Core.Lyrics;

namespace CatClawMusic.Core.Abstractions;

/// <summary>
/// 歌词规则设置（清洗 / 字符映射 / 艺人拆分 / 字段可见性 / 默认格式）的读写。
/// 实现放 Data（复用应用设置 JSON）；批量歌词转换、歌曲工具写词、设置页共用同一份值。
/// 实现负责：内存缓存（批量几百次读取不重复 I/O）、坏配置回退默认、保存后立即生效（无需重启）。
/// </summary>
public interface ILyricsSettingsStore
{
    /// <summary>读取当前设置（首次读盘，之后走内存缓存；解析失败回退默认值）。</summary>
    Task<LyricsSettings> GetAsync(CancellationToken ct = default);

    /// <summary>整份替换并落盘；完成后内存缓存立即生效。</summary>
    Task SaveAsync(LyricsSettings settings, CancellationToken ct = default);

    /// <summary>重置为默认设置并落盘（批量/写词随后使用默认规则）。</summary>
    Task ResetAsync(CancellationToken ct = default);

    /// <summary>
    /// 内存缓存已更新后触发（保存/重置都会触发，读盘不会）。
    /// 可能在任意线程触发；需要 UI 线程的订阅方自行切换。
    /// </summary>
    event EventHandler<LyricsSettings>? Changed;
}

/// <summary>
/// 歌词文本规则应用器：解析 LRC/逐字歌词 → 套用 <see cref="LyricsRuleEngine"/> → 按格式编码。
/// 这是「预览」与「实际写入」共用的唯一入口（Android 教训：两边各写一套会不一致）。
/// 规则无变化时返回原文本，避免无意义的格式漂移。
/// </summary>
public interface ILyricsTextRuleApplier
{
    /// <summary>套用规则并编码；<paramref name="format"/> 缺省按 PLAIN LRC。</summary>
    string Apply(string? lyricsText, LyricsSettings? settings, LyricsExportFormat format = LyricsExportFormat.Plain);
}
