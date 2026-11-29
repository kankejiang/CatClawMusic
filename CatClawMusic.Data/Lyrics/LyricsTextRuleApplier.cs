using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Lyrics;

namespace CatClawMusic.Data.Lyrics;

/// <summary>
/// <see cref="ILyricsTextRuleApplier"/> 的生产实现：直接转发到
/// <see cref="LyricsRulesText.Apply"/>（预览/写回共用的唯一函数）。
/// WinUI 的歌曲工具预览只依赖 Core 契约，不引用 Data 静态类。
/// </summary>
public sealed class LyricsTextRuleApplier : ILyricsTextRuleApplier
{
    public string Apply(
        string? lyricsText,
        LyricsSettings? settings,
        LyricsExportFormat format = LyricsExportFormat.Plain)
        => LyricsRulesText.Apply(lyricsText, settings, format);
}
