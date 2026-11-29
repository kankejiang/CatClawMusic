namespace CatClawMusic.Core.AI;

/// <summary>快照里的一行艺人：名字 + 名下歌曲数。</summary>
public sealed record SnapshotArtist(string Name, int SongCount);

/// <summary>快照里的一行专辑。</summary>
public sealed record SnapshotAlbum(string Title, int SongCount);

/// <summary>快照里的一行歌（只要 id 用来去重）。</summary>
public sealed record SnapshotSong(int Id, string Title, string Artist);

/// <summary>
/// 音乐库快照的文本格式，逐条对齐 Android <c>core/ai/LibrarySnapshotRules.kt</c>
/// （其对应 C# <c>MusicLibrarySnapshotService</c>）。
///
/// 这份文本会作为一条 system 消息注入对话前缀（AgentService 里的 <c>[音乐库]</c>），
/// 所以它有两个硬约束：**紧凑**（每一行都占 token）与**只陈述事实**（模型据此判断库里有什么，
/// 编排错了它就会凭空报出根本不存在的歌）。抽取成纯函数是为了让这两点可测 ——
/// 排序、截断、去重全在算术里，不在 SQL 里。
///
/// 与 C# 的两处口径差异来自数据模型：艺人歌曲数按 ArtistId 统计、专辑歌曲数取 Albums.SongCount 列。
/// </summary>
public static class LibrarySnapshotRules
{
    public const int TopArtists = 10;
    public const int TopAlbums = 8;
    public const int TopSongs = 20;

    /// <summary>「新增」最多几条。C# 先取最近 8 首、剔掉已进「常听」的，再取 5 首。</summary>
    public const int RecentTake = 5;

    public const int RecentCandidates = 8;

    /// <summary>
    /// 拼快照文本。四段顺序与 C# 一致：概览 / 艺人 / 专辑 / 常听 / 新增；
    /// 某段没有内容就整行不画（画一行「艺人:」后面空的，模型会以为库是空的）。
    ///
    /// 排序一律**稳定**降序：并列时保持传入顺序（与 C# <c>OrderByDescending</c> 的稳定性一致），
    /// 否则同一份库两次生成的快照不同，服务端前缀缓存会白白失效。
    /// </summary>
    public static string Build(
        int songCount,
        int artistCount,
        int albumCount,
        IReadOnlyList<SnapshotArtist> artists,
        IReadOnlyList<SnapshotAlbum> albums,
        IReadOnlyList<SnapshotSong> topSongs,
        IReadOnlyList<SnapshotSong> recentSongs)
    {
        ArgumentNullException.ThrowIfNull(artists);
        ArgumentNullException.ThrowIfNull(albums);
        ArgumentNullException.ThrowIfNull(topSongs);
        ArgumentNullException.ThrowIfNull(recentSongs);

        var builder = new System.Text.StringBuilder();
        builder.Append("概览:").Append(songCount).Append("曲/").Append(artistCount).Append("艺人/")
               .Append(albumCount).Append("专辑").Append('\n');

        var topArtistRows = artists
            .Where(artist => !string.IsNullOrWhiteSpace(artist.Name))
            .OrderByDescending(artist => artist.SongCount)
            .Take(TopArtists)
            .ToList();
        if (topArtistRows.Count > 0)
        {
            builder.Append("艺人:");
            builder.Append(string.Join(",", topArtistRows.Select(a => $"{a.Name}({a.SongCount})")));
            builder.Append('\n');
        }

        var topAlbumRows = albums
            .Where(album => !string.IsNullOrWhiteSpace(album.Title))
            .OrderByDescending(album => album.SongCount)
            .Take(TopAlbums)
            .ToList();
        if (topAlbumRows.Count > 0)
        {
            builder.Append("专辑:");
            builder.Append(string.Join(",", topAlbumRows.Select(a => $"《{a.Title}》({a.SongCount})")));
            builder.Append('\n');
        }

        var songRows = topSongs.Take(TopSongs).ToList();
        if (songRows.Count > 0)
        {
            builder.Append("常听:");
            builder.Append(string.Join(";", songRows.Select(s => $"{s.Title}-{s.Artist}")));
            builder.Append('\n');
        }

        // 「新增」要剔掉已经出现在「常听」里的：同一首在两段里各占一行，纯属浪费 token。
        var topIds = new HashSet<int>(songRows.Select(song => song.Id));
        var fresh = recentSongs
            .Where(song => !topIds.Contains(song.Id))
            .Take(RecentTake)
            .ToList();
        if (fresh.Count > 0)
        {
            builder.Append("新增:");
            builder.Append(string.Join(";", fresh.Select(s => $"{s.Title}-{s.Artist}")));
            builder.Append('\n');
        }

        return builder.ToString();
    }
}
