using CatClawMusic.Core.Lyrics;
using LyricsDocument = CatClawMusic.Core.Lyrics.Lyrics;

namespace CatClawMusic.Data.Lyrics;

/// <summary>
/// 把用户歌词规则套到「文本形态」的歌词上：解析 → <see cref="LyricsRuleEngine.ApplyTo"/> → 按目标格式重新编码。
///
/// 这是**预览与写回必须共用**的那一个函数（Android 修过的坑：预览里干净、写进标签却带制作人员行）。
/// 批量「匹配歌词/格式转换」在拿到 <see cref="LyricsDocument"/> 后同样走
/// <see cref="LyricsRuleEngine.ApplyTo"/>，与这里语义一致；设置页/歌曲工具预览可直接用本函数。
/// </summary>
public static class LyricsRulesText
{
    /// <summary>
    /// 套用规则并编码；以下情况**返回原文本**（避免无意义的重编码/格式漂移）：
    /// <list type="bullet">
    /// <item>设置为 null 或文本为空；</item>
    /// <item>文本解析不出歌词（不是 LRC/纯文本歌词）；</item>
    /// <item>规则全关或无事可做（<c>ApplyTo</c> 返回同一引用）。</item>
    /// </list>
    /// </summary>
    public static string Apply(
        string? lyricsText,
        LyricsSettings? settings,
        LyricsExportFormat format = LyricsExportFormat.Plain)
    {
        string original = lyricsText ?? "";
        if (settings is null || original.Length == 0) return original;

        LyricsDocument? parsed = LyricsEncoding.ParseContent(original);
        if (parsed is null) return original;

        LyricsDocument cleaned = LyricsRuleEngine.ApplyTo(parsed, settings);
        if (ReferenceEquals(cleaned, parsed)) return original;

        string text = LyricsEncoder.Encode(cleaned, format);
        return string.IsNullOrWhiteSpace(text) ? original : text;
    }
}
