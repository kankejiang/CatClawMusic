namespace CatClawMusic.Core.Abstractions;

public sealed record SongTagEdit(
    string Title,
    string Artist,
    string Album,
    string Genre,
    int Year,
    int TrackNumber);

public sealed record SongFileToolResult(bool Ok, string Message);

/// <summary>Android MetadataEditScreen / LyricsMatchScreen / CoverMatchScreen 的桌面写盘能力。</summary>
public interface ISongFileTools
{
    Task<SongFileToolResult> WriteTagsAsync(int songId, SongTagEdit edit, string? coverSourcePath, CancellationToken ct = default);

    /// <summary>把歌词文件写成同名侧车（.lrc），播放页立即读取。</summary>
    Task<SongFileToolResult> ApplyLyricsAsync(int songId, string sourcePath, CancellationToken ct = default);

    /// <summary>
    /// 把歌词文件写进音频内嵌标签（Android LyricsMatchScreen 的写回路径）；
    /// 同时同步曲库 Lyrics 缓存，保证播放页立刻看到新歌词。
    /// </summary>
    Task<SongFileToolResult> ApplyEmbeddedLyricsAsync(int songId, string sourcePath, CancellationToken ct = default);

    /// <summary>
    /// 直接写歌词文本（在线匹配候选没有本地文件）：
    /// <paramref name="embedded"/> 为 true 写内嵌标签，否则写同名侧车 .lrc。
    /// </summary>
    Task<SongFileToolResult> ApplyLyricsTextAsync(
        int songId, string lyricsText, bool embedded, CancellationToken ct = default);

    /// <summary>读取音频文件内嵌歌词；没有则返回 null。</summary>
    Task<string?> ReadEmbeddedLyricsAsync(int songId, CancellationToken ct = default);

    Task<SongFileToolResult> ApplyCoverAsync(int songId, string sourcePath, CancellationToken ct = default);
}
