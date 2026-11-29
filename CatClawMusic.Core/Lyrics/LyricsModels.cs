using System.Globalization;
using System.Text.RegularExpressions;

namespace CatClawMusic.Core.Lyrics;

public sealed record WordTimestamp(string Word, long StartMs, long DurationMs);

public enum LineAlignment
{
    Left = 0,
    Center = 1,
    Right = 2,
}

/// <summary>
/// 歌词行。字段对齐 Android <c>core/lyrics/LyricsModels.kt</c>；时间统一毫秒。
/// 可变是刻意的：翻译/罗马音/对唱合并都是解析后的就地补写。
/// </summary>
public sealed class LyricLine
{
    public long StartMs { get; set; }
    public string Text { get; set; } = "";
    public string? Translation { get; set; }
    public string? Roma { get; set; }
    public IReadOnlyList<WordTimestamp>? WordTimestamps { get; set; }
    public int Alignment { get; set; } = (int)LineAlignment.Center;
    public string? SecondaryText { get; set; }
    public int SecondaryAlignment { get; set; } = (int)LineAlignment.Center;
    public bool IsBackingVocal { get; set; }
    public string? Role { get; set; }
    public string? SingerName { get; set; }
}

public sealed class LyricsMetadata
{
    public string? Title { get; set; }
    public string? Artist { get; set; }
    public string? Album { get; set; }
    public string? Author { get; set; }
    public string? Maker { get; set; }
    public string? Version { get; set; }
}

public sealed class Lyrics
{
    public LyricsMetadata Metadata { get; set; } = new();
    public List<LyricLine> Lines { get; set; } = new();
    public IReadOnlyList<LyricLine>? RomaLines { get; set; }
    public IReadOnlyList<LyricLine>? TranslationLines { get; set; }
    public bool HasPerLineAlignment { get; set; }
}

/// <summary>当前行 + 逐字填充进度，播放页/全屏页/桌面歌词共用。</summary>
public sealed record LyricPresentation(
    int Index,
    LyricLine Line,
    double FillProgress,
    LyricLine? NextLine);

/// <summary>逐字填充进度计算，对齐 Android <c>LyricFillCalculator</c>。</summary>
public static class LyricFillCalculator
{
    public static double ComputeFillProgress(
        LyricLine line,
        int lineIndex,
        IReadOnlyList<LyricLine> allLines,
        long positionMs,
        bool lineMode = false)
    {
        if (lineMode) return 1.0;

        long lineStart = line.StartMs;
        long lineEnd = lineIndex + 1 < allLines.Count
            ? allLines[lineIndex + 1].StartMs
            : lineStart + 5_000;

        if (positionMs <= lineStart) return 0.0;
        if (positionMs >= lineEnd) return 1.0;

        if (line.WordTimestamps is { Count: > 0 } words)
            return CalculateSyllableProgress(words, positionMs);

        double totalMs = lineEnd - lineStart;
        double elapsedMs = positionMs - lineStart;
        return totalMs > 0 ? Math.Clamp(elapsedMs / totalMs, 0.0, 1.0) : 1.0;
    }

    public static double CalculateSyllableProgress(IReadOnlyList<WordTimestamp> syllables, long positionMs)
    {
        double totalChars = syllables.Sum(s => s.Word.Length);
        if (totalChars == 0) return 0.0;

        double filled = 0;
        foreach (var syl in syllables)
        {
            if (syl.Word.Length == 0) continue;
            int len = syl.Word.Length;
            long start = syl.StartMs;
            long duration = syl.DurationMs <= 0 ? 300 : syl.DurationMs;
            long end = start + duration;

            if (positionMs >= end)
            {
                filled += len;
            }
            else if (positionMs > start)
            {
                double charDurMs = (double)duration / len;
                if (charDurMs <= 0)
                {
                    filled += len;
                }
                else
                {
                    double charFrac = (positionMs - start) / charDurMs;
                    filled += Math.Min(charFrac, len);
                }
            }
        }
        return Math.Clamp(filled / totalChars, 0.0, 1.0);
    }
}

/// <summary>书写系统判定，用于「同时间戳两行是否构成原文+译文对」。</summary>
public static class TextScripts
{
    public static readonly IReadOnlyList<string> MetadataPrefixes = new[]
    {
        "作词", "作詞", "作曲", "编曲", "編曲", "填词", "填詞", "谱曲", "譜曲",
        "出品", "发行", "發行", "制作", "製作", "混音", "母带", "母帶",
        "监制", "監制", "统筹", "統籌", "和声", "和聲", "吉他", "贝斯", "貝斯",
        "OP", "SP", "OP:", "SP:", "Lyrics", "Composer", "Arranger", "Producer",
    };

    private static readonly HashSet<UnicodeCategory> PunctuationOrSymbol = new()
    {
        UnicodeCategory.DashPunctuation,
        UnicodeCategory.OpenPunctuation,
        UnicodeCategory.ClosePunctuation,
        UnicodeCategory.ConnectorPunctuation,
        UnicodeCategory.OtherPunctuation,
        UnicodeCategory.InitialQuotePunctuation,
        UnicodeCategory.FinalQuotePunctuation,
        UnicodeCategory.MathSymbol,
        UnicodeCategory.CurrencySymbol,
        UnicodeCategory.ModifierSymbol,
        UnicodeCategory.OtherSymbol,
    };

    private static bool IsIgnorable(char ch) =>
        char.IsWhiteSpace(ch) || char.IsDigit(ch) ||
        PunctuationOrSymbol.Contains(CharUnicodeInfo.GetUnicodeCategory(ch));

    public static HashSet<string> Of(string? text)
    {
        var set = new HashSet<string>();
        if (string.IsNullOrWhiteSpace(text)) return set;
        foreach (char ch in text)
        {
            if (IsIgnorable(ch)) continue;
            int code = ch;
            if (code is >= 0xAC00 and <= 0xD7AF or >= 0x1100 and <= 0x11FF or >= 0x3130 and <= 0x318F)
                set.Add("Hangul");
            else if (code is >= 0x3040 and <= 0x30FF or >= 0x31F0 and <= 0x31FF)
                set.Add("Kana");
            else if (code is >= 0x4E00 and <= 0x9FFF or >= 0x3400 and <= 0x4DBF or >= 0xF900 and <= 0xFAFF)
                set.Add("Han");
            else if (code is >= 0x0400 and <= 0x04FF)
                set.Add("Cyrillic");
            else if (code is >= 0x0041 and <= 0x007A or >= 0x00C0 and <= 0x024F)
                set.Add("Latin");
            else
                set.Add("Other");
        }
        return set;
    }
}

/// <summary>署名/元数据行（作词/作曲/OP…）；缩写要求后跟冒号或空格，避免误伤以 Op 开头的外文正文。</summary>
public static class LyricsTextRules
{
    private static readonly HashSet<string> PrefixesRequiringSeparator = new(StringComparer.OrdinalIgnoreCase)
    {
        "OP", "SP", "Lyrics", "Composer", "Arranger", "Producer",
    };

    public static bool IsMetadataLine(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        string t = text.TrimStart();
        foreach (string prefix in TextScripts.MetadataPrefixes)
        {
            if (!t.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            if (PrefixesRequiringSeparator.Contains(prefix))
            {
                string rest = t[prefix.Length..];
                if (rest.Length > 0 &&
                    !rest.StartsWith(':') && !rest.StartsWith('：') &&
                    !rest.StartsWith(' ') && !rest.StartsWith('　'))
                {
                    continue;
                }
            }
            return true;
        }
        return false;
    }

    /// <summary>
    /// 候选行必须引入主行没有的书写系统才算译文；纯中文↔纯中文的同刻两行是快歌堆叠的连续句。
    /// 例外：主行含假名（日语混排）时，纯汉字候选行视为中文译文。
    /// </summary>
    public static bool IsTranslationPair(string main, string candidate)
    {
        var ms = TextScripts.Of(main);
        if (ms.Count == 0) return false;
        var cs = TextScripts.Of(candidate);
        if (cs.Count == 0) return false;
        if (!ms.IsSupersetOf(cs)) return true;
        if (ms.Contains("Kana"))
        {
            var candNoHan = new HashSet<string>(cs);
            candNoHan.Remove("Han");
            if (candNoHan.Count == 0) return true;
        }
        return false;
    }
}
