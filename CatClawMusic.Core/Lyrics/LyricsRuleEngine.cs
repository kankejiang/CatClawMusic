using System.Text.RegularExpressions;

namespace CatClawMusic.Core.Lyrics;

/// <summary>
/// 把用户设置套用到歌词数据上，逐行对齐 Android <c>lyrico/settings/LyricsSettingsApplier.kt</c>。
///
/// 集中在一处而不是散到各处：清理规则如果分散实现，「预览」和「实际写入」就会不一致 ——
/// 用户在预览里看着干净，写进文件却带着制作人员行。所以预览与写回必须走同一套函数
/// （<see cref="Clean"/> 与 <see cref="CleanLineTexts"/> 共用同一份规则判断）。
///
/// 全部方法不修改入参：需要变化时返回新的 <see cref="Lyrics"/>（行对象也重新构造）；
/// 规则全关/无变化时直接返回**同一引用**，省一次整篇拷贝（与 Android 的短路一致）。
/// </summary>
public static class LyricsRuleEngine
{
    /// <summary>全局标签行的兜底正则（解析层通常已吞掉，这里防脏数据）。</summary>
    private static readonly Regex MetadataTag = new(
        @"^\[(ti|ar|al|by|re|ve|offset):.*]$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>拆分艺人的内部标记（正常歌词里不会出现，与 Android 相同的 <c>\u0000</c>）。</summary>
    private const string ArtistMarker = "\u0000";

    /// <summary>
    /// 套用全部规则，顺序**不能换**：字符映射 → 艺人拆分 → 清理。
    /// （映射可能改变分隔符/内容，拆分必须在清洗前看到最终写法；清洗最后做，避免把映射产物误删。）
    /// </summary>
    public static Lyrics ApplyTo(Lyrics lyrics, LyricsSettings settings)
    {
        ArgumentNullException.ThrowIfNull(lyrics);
        ArgumentNullException.ThrowIfNull(settings);

        Lyrics mapped = settings.CharacterMapping.Enabled
            ? MapCharacters(lyrics, settings.CharacterMapping)
            : lyrics;
        Lyrics split = settings.ArtistSplit.Enabled
            ? SplitArtists(mapped, settings.ArtistSplit)
            : mapped;
        return Clean(split, settings.Cleanup);
    }

    /// <summary>
    /// 逐行清理，顺序与 Android 一致：trim → 去制作人员行 → 去全局标签行 → 去空原文行；
    /// 最后把**空白译文/罗马音转 null**（该转换只在有规则生效时发生，与 Android 相同）。
    /// 只处理 <see cref="Lyrics.Lines"/>；<c>TranslationLines</c>/<c>RomaLines</c> 原样引用。
    /// </summary>
    public static Lyrics Clean(Lyrics lyrics, LyricsCleanupRules rules)
    {
        ArgumentNullException.ThrowIfNull(lyrics);
        ArgumentNullException.ThrowIfNull(rules);

        if (rules.IsNoOp) return lyrics;

        var cleaned = new List<LyricLine>(lyrics.Lines.Count);
        foreach (LyricLine line in lyrics.Lines)
        {
            string text = line.Text ?? "";
            string? translation = line.Translation;
            string? roma = line.Roma;

            if (rules.TrimLines)
            {
                text = text.Trim();
                translation = translation?.Trim();
                roma = roma?.Trim();
            }

            if (rules.RemoveCreditLines && LyricsTextRules.IsMetadataLine(text)) continue;
            if (rules.RemoveMetadataTags && MetadataTag.IsMatch(text)) continue;
            // 空行只对原文判断：译文为空但原文有内容时要保留这一行
            if (rules.RemoveEmptyLines && string.IsNullOrWhiteSpace(text)) continue;

            cleaned.Add(CloneLine(
                line,
                text,
                BlankToNull(translation),
                BlankToNull(roma)));
        }

        return new Lyrics
        {
            Metadata = CloneMetadata(lyrics.Metadata),
            Lines = cleaned,
            RomaLines = lyrics.RomaLines,
            TranslationLines = lyrics.TranslationLines,
            HasPerLineAlignment = lyrics.HasPerLineAlignment,
        };
    }

    /// <summary>
    /// 清理规则的预览：只处理文本行，不必构造完整 <see cref="Lyrics"/>。
    /// 判断逻辑与 <see cref="Clean"/> 完全一致（同一份规则分支，避免预览/写回不一致）。
    /// </summary>
    public static List<string> CleanLineTexts(IReadOnlyList<string>? texts, LyricsCleanupRules rules)
    {
        ArgumentNullException.ThrowIfNull(rules);

        var cleaned = new List<string>(texts?.Count ?? 0);
        if (texts is null) return cleaned;

        foreach (string raw in texts)
        {
            string text = raw ?? "";
            if (rules.TrimLines) text = text.Trim();
            if (rules.RemoveCreditLines && LyricsTextRules.IsMetadataLine(text)) continue;
            if (rules.RemoveMetadataTags && MetadataTag.IsMatch(text)) continue;
            if (rules.RemoveEmptyLines && string.IsNullOrWhiteSpace(text)) continue;
            cleaned.Add(text);
        }
        return cleaned;
    }

    /// <summary>
    /// 字符映射：metadata 的 title/artist/album + 每行 text/translation/roma。
    /// 未启用或映射为空时返回同一引用。
    /// </summary>
    public static Lyrics MapCharacters(Lyrics lyrics, CharacterMapping mapping)
    {
        ArgumentNullException.ThrowIfNull(lyrics);
        ArgumentNullException.ThrowIfNull(mapping);

        if (!mapping.Enabled || mapping.Pairs.Count == 0) return lyrics;

        LyricsMetadata metadata = CloneMetadata(lyrics.Metadata);
        metadata.Title = Map(metadata.Title);
        metadata.Artist = Map(metadata.Artist);
        metadata.Album = Map(metadata.Album);

        var lines = new List<LyricLine>(lyrics.Lines.Count);
        foreach (LyricLine line in lyrics.Lines)
        {
            lines.Add(CloneLine(
                line,
                mapping.Convert(line.Text),
                line.Translation is null ? null : mapping.Convert(line.Translation),
                line.Roma is null ? null : mapping.Convert(line.Roma)));
        }

        return new Lyrics
        {
            Metadata = metadata,
            Lines = lines,
            RomaLines = lyrics.RomaLines,
            TranslationLines = lyrics.TranslationLines,
            HasPerLineAlignment = lyrics.HasPerLineAlignment,
        };

        string? Map(string? value) => value is null ? null : mapping.Convert(value);
    }

    /// <summary>
    /// 艺人拆分：只改 <c>metadata.artist</c>，用 <see cref="ArtistSplitConfig.JoinSeparator"/> 重新拼接。
    /// 未启用、artist 为空、拆分后仍只有一段时返回同一引用。
    /// </summary>
    public static Lyrics SplitArtists(Lyrics lyrics, ArtistSplitConfig config)
    {
        ArgumentNullException.ThrowIfNull(lyrics);
        ArgumentNullException.ThrowIfNull(config);

        if (!config.Enabled) return lyrics;
        string? artist = lyrics.Metadata?.Artist;
        if (string.IsNullOrWhiteSpace(artist)) return lyrics;

        List<string> parts = SplitArtistNames(artist, config);
        if (parts.Count <= 1) return lyrics;

        LyricsMetadata metadata = CloneMetadata(lyrics.Metadata);
        metadata.Artist = string.Join(config.JoinSeparator, parts);

        return new Lyrics
        {
            Metadata = metadata,
            // 只换 artist，行数据原样共享（与 Android 的 result.lines = lyrics.lines 一致）
            Lines = lyrics.Lines,
            RomaLines = lyrics.RomaLines,
            TranslationLines = lyrics.TranslationLines,
            HasPerLineAlignment = lyrics.HasPerLineAlignment,
        };
    }

    /// <summary>
    /// 拆分艺人名：先把各分隔符（大小写不敏感）替换成内部标记，再 split/trim/去空/**保序去重**。
    /// <c>feat.</c>/<c>ft.</c> 这类分隔符本身不会留在结果里（「A feat. B」→ <c>[A, B]</c>）。
    /// </summary>
    public static List<string> SplitArtistNames(string? artist, ArtistSplitConfig config)
    {
        var parts = new List<string>();
        if (string.IsNullOrWhiteSpace(artist) || config is null) return parts;

        string work = artist;
        foreach (string separator in config.Separators ?? Array.Empty<string>())
        {
            if (string.IsNullOrWhiteSpace(separator)) continue;
            work = work.Replace(separator, ArtistMarker, StringComparison.OrdinalIgnoreCase);
        }

        foreach (string part in work.Split(ArtistMarker, StringSplitOptions.None))
        {
            string trimmed = part.Trim();
            if (trimmed.Length == 0) continue;
            // Kotlin distinct() 语义：保序去重
            if (!parts.Contains(trimmed, StringComparer.Ordinal)) parts.Add(trimmed);
        }
        return parts;
    }

    /// <summary>
    /// 去重时间戳（**Windows 预留，Android 当前未接线**）。
    ///
    /// 口径：<c>StartMs</c> 与 <c>Text</c> 都相同才视为重复行，保留第一条；
    /// 同一时间戳但文本不同（对唱/双语/叠唱）一律保留 —— 宁可留脏，不能丢内容。
    /// 无重复时返回同一引用。
    /// </summary>
    public static Lyrics DedupeTimestamps(Lyrics lyrics)
    {
        ArgumentNullException.ThrowIfNull(lyrics);

        var seen = new HashSet<(long StartMs, string Text)>();
        var kept = new List<LyricLine>(lyrics.Lines.Count);
        foreach (LyricLine line in lyrics.Lines)
        {
            if (seen.Add((line.StartMs, line.Text ?? ""))) kept.Add(line);
        }
        if (kept.Count == lyrics.Lines.Count) return lyrics;

        return new Lyrics
        {
            Metadata = CloneMetadata(lyrics.Metadata),
            Lines = kept,
            RomaLines = lyrics.RomaLines,
            TranslationLines = lyrics.TranslationLines,
            HasPerLineAlignment = lyrics.HasPerLineAlignment,
        };
    }

    // ── 深拷贝辅助：Lyrics/LyricLine 是可变类，返回新对象时逐字段复制，绝不共享可变行 ──

    private static LyricsMetadata CloneMetadata(LyricsMetadata? source)
    {
        if (source is null) return new LyricsMetadata();
        return new LyricsMetadata
        {
            Title = source.Title,
            Artist = source.Artist,
            Album = source.Album,
            Author = source.Author,
            Maker = source.Maker,
            Version = source.Version,
        };
    }

    private static LyricLine CloneLine(
        LyricLine source,
        string text,
        string? translation,
        string? roma) => new()
    {
        StartMs = source.StartMs,
        Text = text,
        Translation = translation,
        Roma = roma,
        WordTimestamps = source.WordTimestamps,
        Alignment = source.Alignment,
        SecondaryText = source.SecondaryText,
        SecondaryAlignment = source.SecondaryAlignment,
        IsBackingVocal = source.IsBackingVocal,
        Role = source.Role,
        SingerName = source.SingerName,
    };

    private static string? BlankToNull(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value;
}
