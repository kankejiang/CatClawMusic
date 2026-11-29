using System.Text.RegularExpressions;

namespace CatClawMusic.Core.Lyrics;

/// <summary>
/// 标准 LRC 解析，行为逐条对齐 Android <c>LrcParser.kt</c>：
/// 元数据标签 → metadata；多时间戳一行 → 多行；行内夹文本的逐字方括号格式合成一行并写 WordTimestamps；
/// 行内 &lt;mm:ss.xxx&gt; → 逐字时间戳；同时间戳两行按书写系统配对成原文/译文。
/// </summary>
public static class LrcParser
{
    public const string NoLyricsPlaceholder = "还没有歌词";
    private const long MergeToleranceMs = 300;

    private static readonly Regex TimePattern = new(@"\[(\d+):(\d+)(?:\.(\d+))?\]", RegexOptions.Compiled);
    private static readonly Regex WordTimePattern = new(@"<(\d+):(\d+)(?:\.(\d+))?>", RegexOptions.Compiled);
    private static readonly Regex TagPattern = new(@"\[(ti|ar|al|by|re|ve):(.+)\]",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public static Lyrics? Parse(string? content)
    {
        if (string.IsNullOrEmpty(content)) return null;

        var lyrics = new Lyrics();
        string normalized = content.Replace("\r\n", "\n").Replace("\r", "\n");

        foreach (string rawLine in normalized.Split('\n'))
        {
            string line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith("//", StringComparison.Ordinal)) continue;

            var tagMatch = TagPattern.Match(line);
            if (tagMatch.Success && tagMatch.Index == 0)
            {
                string tag = tagMatch.Groups[1].Value.ToLowerInvariant();
                string value = tagMatch.Groups[2].Value.Trim();
                switch (tag)
                {
                    case "ti": lyrics.Metadata.Title = value; break;
                    case "ar": lyrics.Metadata.Artist = value; break;
                    case "al": lyrics.Metadata.Album = value; break;
                    case "by": lyrics.Metadata.Author = value; break;
                    case "re": lyrics.Metadata.Maker = value; break;
                    case "ve": lyrics.Metadata.Version = value; break;
                }
                continue;
            }

            var timeMatches = TimePattern.Matches(line);
            if (timeMatches.Count == 0) continue;

            if (timeMatches.Count >= 2 && HasInterstitialText(line, timeMatches))
            {
                var words = BuildInterstitialWords(line, timeMatches);
                if (words.Count > 0)
                {
                    lyrics.Lines.Add(new LyricLine
                    {
                        StartMs = words[0].StartMs,
                        Text = string.Concat(words.Select(w => w.Word)),
                        WordTimestamps = words,
                    });
                    continue;
                }
            }

            string text = "";
            int lastBracket = line.LastIndexOf(']');
            if (lastBracket >= 0 && lastBracket + 1 < line.Length)
                text = line[(lastBracket + 1)..].Trim();

            if (text.Contains("纯音乐", StringComparison.Ordinal) ||
                text.Contains("暂无歌词", StringComparison.Ordinal) ||
                text.Contains(NoLyricsPlaceholder, StringComparison.Ordinal))
            {
                text = "";
            }

            var inlineWords = ParseWordTimestamps(text);
            string lineText = inlineWords is not null
                ? string.Concat(inlineWords.Select(w => w.Word))
                : text;

            foreach (Match match in timeMatches)
            {
                lyrics.Lines.Add(new LyricLine
                {
                    StartMs = MillisOf(match),
                    Text = lineText,
                    WordTimestamps = inlineWords,
                });
            }
        }

        if (lyrics.Lines.Count == 0) return null;

        lyrics.Lines = lyrics.Lines.OrderBy(l => l.StartMs).ToList();
        LyricMerging.MergeTranslationLines(lyrics);
        return lyrics;
    }

    /// <summary>把译文流/罗马音流按时间戳并入主行（容差 300 ms）。</summary>
    public static void MergeExtendedStreams(Lyrics lyrics)
    {
        if (lyrics.TranslationLines is not null)
        {
            foreach (var t in lyrics.TranslationLines)
            {
                var line = FindLineAt(lyrics, t.StartMs);
                if (line is not null && string.IsNullOrEmpty(line.Translation)) line.Translation = t.Text;
            }
        }
        if (lyrics.RomaLines is not null)
        {
            foreach (var r in lyrics.RomaLines)
            {
                var line = FindLineAt(lyrics, r.StartMs);
                if (line is not null && string.IsNullOrEmpty(line.Roma)) line.Roma = r.Text;
            }
        }
    }

    private static LyricLine? FindLineAt(Lyrics lyrics, long ts) =>
        lyrics.Lines.FirstOrDefault(l => Math.Abs(l.StartMs - ts) < MergeToleranceMs);

    /// <summary>
    /// 行内 &lt;mm:ss.xxx&gt; 逐字标记。保留原始片段（含空格），只跳过空片段——
    /// 与 C# 旧实现每段 Trim 的差异是有意的，否则 "hello world" 会变 "helloworld"。
    /// </summary>
    public static IReadOnlyList<WordTimestamp>? ParseWordTimestamps(string? text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        var matches = WordTimePattern.Matches(text);
        if (matches.Count == 0) return null;

        var result = new List<WordTimestamp>();
        for (int index = 0; index < matches.Count; index++)
        {
            var m = matches[index];
            int wordStart = m.Index + m.Length;
            int nextTagIndex = index + 1 < matches.Count ? matches[index + 1].Index : text.Length;
            string word = text[wordStart..nextTagIndex];
            if (word.Length == 0) continue;

            long start = MillisOf(m);
            long duration = index + 1 < matches.Count ? MillisOf(matches[index + 1]) - start : 500;
            result.Add(new WordTimestamp(word, start, duration));
        }
        return result.Count > 0 ? result : null;
    }

    private static bool HasInterstitialText(string line, MatchCollection matches)
    {
        for (int m = 0; m < matches.Count - 1; m++)
        {
            int segStart = matches[m].Index + matches[m].Length;
            int segEnd = matches[m + 1].Index;
            if (segEnd > segStart && line[segStart..segEnd].Trim().Length > 0) return true;
        }
        return false;
    }

    private static List<WordTimestamp> BuildInterstitialWords(string line, MatchCollection matches)
    {
        var words = new List<WordTimestamp>();
        for (int m = 0; m < matches.Count; m++)
        {
            var mt = matches[m];
            long start = MillisOf(mt);
            int wordStart = mt.Index + mt.Length;
            int wordEnd = m + 1 < matches.Count ? matches[m + 1].Index : line.Length;
            string word = line[wordStart..wordEnd];
            if (word.Length == 0) continue;
            long duration = m + 1 < matches.Count ? MillisOf(matches[m + 1]) - start : 500;
            words.Add(new WordTimestamp(word, start, duration));
        }
        return words;
    }

    /// <summary>毫秒字段按 PadRight(3,'0').Substring(0,3) 语义补齐：45 → 450，5 → 500。</summary>
    private static long MillisOf(Match match)
    {
        long minutes = long.TryParse(match.Groups[1].Value, out long m) ? m : 0;
        long seconds = long.TryParse(match.Groups[2].Value, out long s) ? s : 0;
        string fraction = match.Groups[3].Value;
        long millis = 0;
        if (!string.IsNullOrEmpty(fraction))
        {
            string padded = fraction.PadRight(3, '0')[..Math.Min(3, fraction.PadRight(3, '0').Length)];
            long.TryParse(padded, out millis);
        }
        return minutes * 60_000 + seconds * 1_000 + millis;
    }
}
