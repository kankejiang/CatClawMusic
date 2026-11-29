namespace CatClawMusic.Core.Lyrics;

/// <summary>
/// 全屏歌词「删除空行」这一档的过滤规则，逐条对齐 Android <c>core/lyrics/LyricsFilter.kt</c>。
///
/// **无变化时返回原对象**是这条函数的另一半语义（Android 注释里点名的坑）：
/// 过滤后行数没变却重建了 <see cref="Lyrics"/>，上层会把它当成「歌词换了」而重新滚动/重算当前行，
/// 用户看到的就是歌词列表在滑动中自己跳一下。所以这里只比较行数，不做任何「顺便修正」。
///
/// 删行时**必须保留** <see cref="Lyrics.HasPerLineAlignment"/>：漏了的话，TTML/AMLL 按 role 定的
/// 逐行对齐会退回全局对齐，表现为「歌词本来左右错落，删空行一开就全挤到一边」。
/// </summary>
public static class LyricsFilter
{
    /// <summary>
    /// 过滤原文为空/纯空白的行（只看 <see cref="LyricLine.Text"/>，与 Android 一致：
    /// 译文有内容但原文为空的行同样会被删掉）。
    /// 有删除时返回新对象（行对象复用，元数据克隆），无删除时返回**同一引用**。
    /// </summary>
    public static Lyrics WithoutEmptyLines(Lyrics lyrics)
    {
        ArgumentNullException.ThrowIfNull(lyrics);

        List<LyricLine> kept = lyrics.Lines
            .Where(line => !string.IsNullOrWhiteSpace(line.Text))
            .ToList();
        if (kept.Count == lyrics.Lines.Count) return lyrics;

        return new Lyrics
        {
            // Android 直接共享 metadata 引用；Windows 的 LyricsMetadata 是可变类，克隆以避免结果串改原对象
            Metadata = CloneMetadata(lyrics.Metadata),
            Lines = kept,
            RomaLines = lyrics.RomaLines,
            TranslationLines = lyrics.TranslationLines,
            HasPerLineAlignment = lyrics.HasPerLineAlignment,
        };
    }

    /// <summary>是否含空行（设置页「删除空行」开关的可用状态/预览用）。</summary>
    public static bool HasEmptyLines(Lyrics? lyrics) =>
        lyrics is not null && lyrics.Lines.Any(line => string.IsNullOrWhiteSpace(line.Text));

    private static LyricsMetadata CloneMetadata(LyricsMetadata? source) => source is null
        ? new LyricsMetadata()
        : new LyricsMetadata
        {
            Title = source.Title,
            Artist = source.Artist,
            Album = source.Album,
            Author = source.Author,
            Maker = source.Maker,
            Version = source.Version,
        };
}
