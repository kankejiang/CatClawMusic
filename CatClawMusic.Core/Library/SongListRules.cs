using CatClawMusic.Core.Models;

namespace CatClawMusic.Core.Library;

/// <summary>五档，与 Android 端 SortOptions 并集一致。没有「按播放次数」档。</summary>
public enum SongSortKey
{
    Title,
    Artist,
    Album,
    Duration,
    DateAdded,
}

public static class SongSortKeyExtensions
{
    /// <summary>时间/时长默认降序，其余升序；点同一档就是把方向翻过来。</summary>
    public static bool DefaultDescending(this SongSortKey key) =>
        key is SongSortKey.Duration or SongSortKey.DateAdded;
}

/// <summary>参与比较的列。各页行类型不同，由调用方给投影函数。</summary>
public sealed record SongSortFields(
    string Title,
    string Artist,
    string Album,
    int DurationSeconds,
    long DateAdded,
    int Id);

/// <summary>
/// 先按关键词过滤（标题/歌手/专辑任一含之，忽略大小写），再按档位排。
/// 每档都带第二键：同名歌/同批入库歌的相对顺序才不会随数据库回读顺序漂移。
/// </summary>
public static class SongListRules
{
    public static IReadOnlyList<T> FilterAndSortSongs<T>(
        IReadOnlyList<T> rows,
        SongSortKey key,
        string query,
        bool? descending = null,
        Func<T, SongSortFields>? fieldsOf = null)
    {
        var projection = fieldsOf ?? throw new ArgumentNullException(nameof(fieldsOf));
        string q = query.Trim();

        IEnumerable<T> filtered = rows;
        if (q.Length > 0)
        {
            filtered = rows.Where(row =>
            {
                var f = projection(row);
                return f.Title.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                       f.Artist.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                       f.Album.Contains(q, StringComparison.OrdinalIgnoreCase);
            });
        }

        Comparison<T> ascending = key switch
        {
            SongSortKey.Title => (a, b) =>
            {
                int c = string.Compare(projection(a).Title, projection(b).Title, StringComparison.OrdinalIgnoreCase);
                return c != 0 ? c : projection(a).Id.CompareTo(projection(b).Id);
            },
            SongSortKey.Artist => (a, b) =>
            {
                int c = string.Compare(projection(a).Artist, projection(b).Artist, StringComparison.OrdinalIgnoreCase);
                if (c != 0) return c;
                return string.Compare(projection(a).Title, projection(b).Title, StringComparison.OrdinalIgnoreCase);
            },
            SongSortKey.Album => (a, b) =>
            {
                int c = string.Compare(projection(a).Album, projection(b).Album, StringComparison.OrdinalIgnoreCase);
                if (c != 0) return c;
                return string.Compare(projection(a).Title, projection(b).Title, StringComparison.OrdinalIgnoreCase);
            },
            SongSortKey.Duration => (a, b) =>
            {
                int c = projection(a).DurationSeconds.CompareTo(projection(b).DurationSeconds);
                return c != 0 ? c : projection(a).Id.CompareTo(projection(b).Id);
            },
            SongSortKey.DateAdded => (a, b) =>
            {
                int c = projection(a).DateAdded.CompareTo(projection(b).DateAdded);
                return c != 0 ? c : projection(a).Id.CompareTo(projection(b).Id);
            },
            _ => throw new ArgumentOutOfRangeException(nameof(key)),
        };

        bool desc = descending ?? key.DefaultDescending();
        var list = filtered.ToList();
        list.Sort(new ComparisonComparer<T>(desc
            ? (a, b) => ascending(b, a)
            : ascending));
        return list;
    }

    private sealed class ComparisonComparer<T>(Comparison<T> comparison) : IComparer<T>
    {
        public int Compare(T? x, T? y)
        {
            if (x is null && y is null) return 0;
            if (x is null) return -1;
            if (y is null) return 1;
            return comparison(x, y);
        }
    }
}

/// <summary>「全部 / 本地 / 网络」来源筛选三档。</summary>
public enum SongSourceFilter
{
    All,
    Local,
    Network,
}

public static class SongFilter
{
    /// <summary>
    /// 判据只看 Source 的 ordinal 契约：Local=0、WebDAV=1、SMB=2、Cache=3。
    /// 「网络」写成 !=0，以后加远程协议不会静默落进"本地"。
    /// </summary>
    public static bool Accepts(this SongSourceFilter filter, int source) => filter switch
    {
        SongSourceFilter.All => true,
        SongSourceFilter.Local => source == 0,
        SongSourceFilter.Network => source != 0,
        _ => true,
    };

    public static IReadOnlyList<T> FilterBySource<T>(
        IReadOnlyList<T> rows,
        SongSourceFilter filter,
        Func<T, int> sourceOf)
    {
        if (filter == SongSourceFilter.All) return rows;
        return rows.Where(row => filter.Accepts(sourceOf(row))).ToList();
    }
}

/// <summary>「已停用的连接，它的歌不显示」：本地/缓存永远显示，远程按协议看是否有启用的连接。</summary>
public static class ConnectionFilter
{
    private const int SourceLocal = 0;
    private const int SourceCache = 3;

    public static bool IsConnectionFree(int source) => source is SourceLocal or SourceCache;

    public static IReadOnlyList<T> FilterByEnabledProtocols<T>(
        IReadOnlyList<T> rows,
        IReadOnlySet<int> enabledProtocols,
        Func<T, int> sourceOf,
        Func<T, int> protocolOf)
    {
        if (rows.Count == 0) return rows;
        return rows.Where(row =>
        {
            int source = sourceOf(row);
            return IsConnectionFree(source) || enabledProtocols.Contains(protocolOf(row));
        }).ToList();
    }

    public static HashSet<int> EnabledProtocols(IEnumerable<ConnectionProfile> profiles) =>
        profiles.Where(p => p.IsEnabled).Select(p => (int)p.Protocol).ToHashSet();
}

/// <summary>按某一个网络服务筛选；没有「全部服务」档。</summary>
public enum NetworkProtocolFilter
{
    WebDAV = 0,
    Navidrome = 1,
    SMB = 2,
}

public static class NetworkProtocolRules
{
    public static bool Accepts(this NetworkProtocolFilter filter, int protocol, int source)
    {
        if (ConnectionFilter.IsConnectionFree(source)) return false;
        return protocol == (int)filter;
    }

    public static NetworkProtocolFilter Of(int protocolOrdinal) =>
        protocolOrdinal is 0 or 1 or 2 ? (NetworkProtocolFilter)protocolOrdinal : NetworkProtocolFilter.WebDAV;

    public static IReadOnlyList<T> FilterByNetworkProtocol<T>(
        IReadOnlyList<T> rows,
        NetworkProtocolFilter filter,
        Func<T, int> protocolOf,
        Func<T, int> sourceOf) =>
        rows.Where(row => filter.Accepts(protocolOf(row), sourceOf(row))).ToList();
}
