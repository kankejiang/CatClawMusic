using System.Text;
using CatClawMusic.Core.Net;

namespace CatClawMusic.Core.Library;

/// <summary>
/// 远程曲元数据回填时用到的标签快照（Core 纯数据）。
/// Data 层把 TagLib 读到的值映射成这个 record 再套规则，规则本身不依赖 TagLib。
/// </summary>
public sealed record AudioTagSnapshot(
    string? Title = null,
    string? Artist = null,
    string Album = "",
    long DurationMs = 0,
    int BitrateKbps = 0,
    int Year = 0,
    int TrackNumber = 0,
    string Genre = "")
{
    public static AudioTagSnapshot Empty { get; } = new();
}

/// <summary>
/// 远程曲「补全元数据」的纯规则，逐条对齐 Android <c>core/library/MetadataBackfill.kt</c>
/// （其语义来自 C# <c>NetworkMusicService.Metadata</c>）。
///
/// 为什么远程曲需要这一步：WebDAV/SMB 入库时只拿得到目录清单（文件名、大小、路径），
/// 艺术家/专辑/时长都在文件里，那批行是骨架 —— 列表上一眼望去全是 0:00 与空歌手。
/// 补法是把远程文件的**头部字节**取回来解标签；本文件只定判据（取哪些范围、什么算补到了、
/// 占位值不许顶掉真值），真正的 Range 请求与落库在 Data 层。
///
/// 注意：Windows 现有 <c>Data/Remote/RemoteSourceService.BackfillMetadataAsync</c> 没有走
/// 头/尾 Range 窗口（它把整首下载到缓存再交给 TagLib），这些规则目前**尚未接线**；
/// 是否收敛由 lead 决定（见任务报告）。
/// </summary>
public static class MetadataBackfillRules
{
    /// <summary>小头 256 KB：够覆盖 ID3v2 加第一帧，也够 FLAC 的 STREAMINFO 与常规注释块。</summary>
    public const int TagHeadBytes = 256 * 1024;

    /// <summary>大头 2 MB：FLAC 内嵌封面动辄超过 256 KB，小头读空就换这个再来一次。</summary>
    public const int TagHeadLargeBytes = 2 * 1024 * 1024;

    /// <summary>
    /// 文件尾窗口 8 MB（C# <c>TagTailSize</c>）：MP4/M4A 的 <c>moov</c> 装着全部标签与时长，
    /// 而非 faststart 的文件把它放在**文件末尾**，头部窗口再大也没用。
    /// </summary>
    public const int TagTailBytes = 8 * 1024 * 1024;

    /// <summary>有界并行的 worker 数，与 C# <c>MaxDegreeOfParallelism</c> 同值；再多远程会开始排队限流。</summary>
    public const int Workers = 4;

    /// <summary>每批落库的行数，与 C# <c>updated.Chunk(50)</c> 同值：一事务 50 行，取消时不至于白跑一整轮。</summary>
    public const int PersistBatch = 50;

    /// <summary>易带大标签头的容器（C# <c>MayHaveLargeTagHeader</c> 的那批扩展名）。</summary>
    public static IReadOnlySet<string> LargeTagHeaderExtensions { get; } = new HashSet<string>(
        new[] { "flac", "ape", "wav", "aiff", "aif", "dsf", "wv" },
        StringComparer.OrdinalIgnoreCase);

    /// <summary>MP4 这一族会把 <c>moov</c>（全部标签 + 时长）放到文件末尾（C# <c>IsM4aPath</c>）。</summary>
    public static IReadOnlySet<string> MoovAtTailExtensions { get; } = new HashSet<string>(
        new[] { "m4a", "mp4", "m4b" },
        StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 「这首歌还缺元数据吗」：C# 的 WHERE 是 <c>Duration &lt;= 0 OR ArtistId = 0</c>。
    /// <paramref name="artistId"/> 是运行时关联字段：骨架行没有建艺术家关联，判「缺」看 id 为 0。
    /// </summary>
    public static bool NeedsBackfill(int durationSeconds, int artistId) =>
        durationSeconds <= 0 || artistId == 0;

    /// <summary>
    /// 解出来的标签值不值得用 —— 决定要不要再花一次大头/尾窗口请求。
    /// 艺术家、专辑、时长有一个是真值就够（占位词不算真值）。
    /// </summary>
    public static bool HasUseful(AudioTagSnapshot? tags)
    {
        if (tags is null) return false;

        string artist = (tags.Artist ?? "").Trim();
        string album = (tags.Album ?? "").Trim();
        return (artist.Length > 0 && !IsUnknownArtist(artist)) ||
               (album.Length > 0 && !IsUnknownAlbum(album)) ||
               tags.DurationMs > 0;
    }

    /// <summary>取头部的顺序：只有易带大标签头的格式才排两次，否则一次小头就收工。</summary>
    public static IReadOnlyList<int> HeadSizes(string? pathOrUrl) =>
        MayHaveLargeTagHeader(pathOrUrl)
            ? new[] { TagHeadBytes, TagHeadLargeBytes }
            : new[] { TagHeadBytes };

    public static bool MayHaveLargeTagHeader(string? pathOrUrl) =>
        LargeTagHeaderExtensions.Contains(ExtensionOf(pathOrUrl));

    /// <summary>值不值得再 Range 一次文件尾 —— 头部没解出来、且这一族的标签根本不在头部。</summary>
    public static bool MayHaveMoovAtTail(string? pathOrUrl) =>
        MoovAtTailExtensions.Contains(ExtensionOf(pathOrUrl));

    /// <summary>尾部窗口 = min(8 MB, 文件大小)；大小未知（&lt;=0）返回 0：不知道在哪结束就不该去要。</summary>
    public static long TailBytes(long fileSize) =>
        fileSize <= 0 ? 0 : Math.Min(TagTailBytes, fileSize);

    /// <summary>
    /// 头 16 字节像不像音频（C# <c>IsAudioHeader</c> 同一张表）：在解析之前挡掉半截下载、
    /// 加密文件、伪装成音频的东西 —— 省掉一整轮「小头失败再下大头」的请求。
    /// </summary>
    public static bool LooksLikeAudio(ReadOnlySpan<byte> head)
    {
        if (head.Length < 4) return false;

        // MP3 裸帧同步：11 位全 1
        if (head[0] == 0xFF && (head[1] & 0xE0) == 0xE0) return true;

        return Ascii(head, 0, "ID3") ||
               Ascii(head, 0, "fLaC") ||
               Ascii(head, 0, "OggS") ||
               Ascii(head, 4, "ftyp") ||
               (Ascii(head, 0, "RIFF") && Ascii(head, 8, "WAVE")) ||
               Ascii(head, 0, "MAC ") ||
               Ascii(head, 0, "wvpk") ||
               (Ascii(head, 0, "FORM") && Ascii(head, 8, "AIFF")) ||
               Ascii(head, 0, "DSD ") ||
               Ascii(head, 0, "MPCK");
    }

    /// <summary>
    /// 把解到的标签合到已有行上，逐条对齐 C# <c>ApplyTagToSong</c>。
    ///
    /// 三处容易写错（都钉了测试）：
    /// - 占位值不许顶掉真值（<see cref="MediaScanRules.UnknownArtist"/> / <see cref="MediaScanRules.UnknownAlbum"/>
    ///   是扫描时的填充词，不是信息）；
    /// - 数值列只认「大于 0」，0 是「没解出来」而不是「真的是 0」；
    /// - **类型列无条件赋值**：没解到就清空。看着像 bug，但 C# 一直如此 —— 类型没有「0 等于未知」的约定，
    ///   留着旧值反而会把改过的标签藏起来。
    ///
    /// <paramref name="decodeTitle"/> 对应 C# 的 WebDAV 分支：远端标题可能带百分号编码；
    /// 解码走 <see cref="UrlCredentials.PercentDecode"/> 而不是 <c>URLDecoder</c>
    /// —— 后者会把 <c>+</c> 变成空格，标题里的加号（<c>Asia++</c> 这类艺名）会被改坏。
    /// </summary>
    public static AudioTagSnapshot Merge(
        AudioTagSnapshot current,
        AudioTagSnapshot? fetched,
        bool decodeTitle = false)
    {
        ArgumentNullException.ThrowIfNull(current);
        AudioTagSnapshot source = fetched ?? AudioTagSnapshot.Empty;

        string currentTitle = (current.Title ?? "").Trim();
        string fetchedTitle = (source.Title ?? "").Trim();
        string title;
        if (fetchedTitle.Length == 0 || fetchedTitle == currentTitle)
        {
            title = currentTitle;
        }
        else if (!decodeTitle)
        {
            title = fetchedTitle;
        }
        else
        {
            string decoded = UrlCredentials.PercentDecode(fetchedTitle);
            title = decoded == currentTitle ? currentTitle : decoded;
        }

        string fetchedArtist = (source.Artist ?? "").Trim();
        string? artist = fetchedArtist.Length == 0 || IsUnknownArtist(fetchedArtist)
            ? current.Artist
            : fetchedArtist;

        string fetchedAlbum = (source.Album ?? "").Trim();
        string album = fetchedAlbum.Length == 0 || IsUnknownAlbum(fetchedAlbum)
            ? current.Album ?? ""
            : fetchedAlbum;

        return current with
        {
            Title = title,
            Artist = artist,
            Album = album,
            DurationMs = source.DurationMs > 0 ? source.DurationMs : current.DurationMs,
            BitrateKbps = source.BitrateKbps > 0 ? source.BitrateKbps : current.BitrateKbps,
            Year = source.Year > 0 ? source.Year : current.Year,
            TrackNumber = source.TrackNumber > 0 ? source.TrackNumber : current.TrackNumber,
            Genre = source.Genre ?? "",
        };
    }

    /// <summary>
    /// 进度上报的节流：每 10 首或最后一首才报一次（C# 的 <c>d % 10 == 0 || d == total</c>）。
    /// 一千首歌就是三百次重组件重绘，纯粹是浪费。
    /// </summary>
    public static bool ReportsProgress(int done, int total) => done % 10 == 0 || done == total;

    /// <summary>
    /// 扩展名（小写、不带点）；去 query/fragment、取最后一段，兼容 <c>\</c> 与 <c>/</c>。
    /// </summary>
    public static string ExtensionOf(string? pathOrUrl)
    {
        if (string.IsNullOrWhiteSpace(pathOrUrl)) return "";

        string value = pathOrUrl.Replace('\\', '/');
        int query = value.IndexOfAny(new[] { '?', '#' });
        if (query >= 0) value = value[..query];
        value = value.TrimEnd('/');

        int slash = value.LastIndexOf('/');
        string name = slash >= 0 ? value[(slash + 1)..] : value;
        int dot = name.LastIndexOf('.');
        if (dot < 0 || dot == name.Length - 1) return "";
        return name[(dot + 1)..].ToLowerInvariant();
    }

    private static bool IsUnknownArtist(string artist) =>
        artist.Equals(MediaScanRules.UnknownArtist, StringComparison.Ordinal);

    private static bool IsUnknownAlbum(string album) =>
        album.Equals(MediaScanRules.UnknownAlbum, StringComparison.Ordinal);

    private static bool Ascii(ReadOnlySpan<byte> head, int offset, string expected)
    {
        if (offset < 0 || offset + expected.Length > head.Length) return false;
        for (int i = 0; i < expected.Length; i++)
        {
            if (head[offset + i] != (byte)expected[i]) return false;
        }
        return true;
    }
}
