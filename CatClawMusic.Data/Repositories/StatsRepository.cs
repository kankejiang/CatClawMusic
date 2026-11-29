using System.Globalization;
using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Models;
using CatClawMusic.Core.Stats;
using CatClawMusic.Data.Db;
using Microsoft.Data.Sqlite;

namespace CatClawMusic.Data.Repositories;

/// <summary>
/// 统计读路径。范围按 `yyyy-MM-dd` 字符串比较（SQLite 中该格式就是日期序），
/// 时段在 SQL 里折成 24 格，榜单/最近在曲库表上聚合。
/// </summary>
public sealed class StatsRepository(CatClawDatabase db) : IStatsRepository
{
    private const string DateFormat = "yyyy-MM-dd";

    public async Task<ListeningStatsDataset> LoadAsync(
        StatsRange range, DateOnly today, CancellationToken ct = default)
    {
        await db.EnsureInitializedAsync(ct).ConfigureAwait(false);
        using var connection = db.Open();
        BackfillFromHistoryIfNeeded(connection);

        (string Start, string End) current = Bounds(range, today, 0);
        (string Start, string End)? previous = range == StatsRange.All
            ? null
            : Bounds(range, today, 1);

        var days = await ReadDaysAsync(connection, current.Start, current.End, ct).ConfigureAwait(false);
        var previousDays = previous is null
            ? Array.Empty<StatsDay>()
            : await ReadDaysAsync(connection, previous.Value.Start, previous.Value.End, ct).ConfigureAwait(false);
        var hours = await ReadHoursAsync(connection, current.Start, current.End, ct).ConfigureAwait(false);
        int songsHeard = await ReadSongsHeardAsync(connection, current.Start, current.End, ct).ConfigureAwait(false);
        var topSongs = await ReadTopSongsAsync(connection, 10, ct).ConfigureAwait(false);
        var topArtists = await ReadTopArtistsAsync(connection, 5, ct).ConfigureAwait(false);
        var recent = await ReadRecentAsync(connection, 8, ct).ConfigureAwait(false);

        return new ListeningStatsDataset(
            days, previousDays, hours, songsHeard, topSongs, topArtists, recent);
    }

    private static (string Start, string End) Bounds(StatsRange range, DateOnly today, int offset)
    {
        if (range == StatsRange.All) return ("", "");
        int days = range.Days();
        DateOnly end = today.AddDays(-days * offset);
        DateOnly start = end.AddDays(-(days - 1));
        return (Format(start), Format(end));
    }

    private static string Format(DateOnly date) => date.ToString(DateFormat, CultureInfo.InvariantCulture);

    private static async Task<IReadOnlyList<StatsDay>> ReadDaysAsync(
        SqliteConnection connection, string start, string end, CancellationToken ct)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT Date, COALESCE(PlayCount, 0), COALESCE(TotalDurationMs, 0), COALESCE(NightPlayCount, 0)
            FROM DailyPlayStat
            WHERE ($start = '' OR Date >= $start) AND ($end = '' OR Date <= $end)
            ORDER BY Date
            """;
        cmd.Parameters.AddWithValue("$start", start);
        cmd.Parameters.AddWithValue("$end", end);
        using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var rows = new List<StatsDay>();
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            DateOnly date = DateOnly.ParseExact(reader.GetString(0), DateFormat, CultureInfo.InvariantCulture);
            rows.Add(new StatsDay(
                date,
                reader.IsDBNull(1) ? 0 : reader.GetInt32(1),
                reader.IsDBNull(2) ? 0 : reader.GetInt64(2),
                reader.IsDBNull(3) ? 0 : reader.GetInt32(3)));
        }
        return rows;
    }

    private static async Task<IReadOnlyList<StatsHour>> ReadHoursAsync(
        SqliteConnection connection, string start, string end, CancellationToken ct)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT Hour, COALESCE(SUM(PlayCount), 0), COALESCE(SUM(TotalDurationMs), 0)
            FROM HourlyPlayStat
            WHERE ($start = '' OR Date >= $start) AND ($end = '' OR Date <= $end)
            GROUP BY Hour
            ORDER BY Hour
            """;
        cmd.Parameters.AddWithValue("$start", start);
        cmd.Parameters.AddWithValue("$end", end);
        using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var rows = new List<StatsHour>();
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            rows.Add(new StatsHour(
                reader.IsDBNull(0) ? 0 : reader.GetInt32(0),
                reader.IsDBNull(1) ? 0 : reader.GetInt32(1),
                reader.IsDBNull(2) ? 0 : reader.GetInt64(2)));
        }
        return rows;
    }

    private static async Task<int> ReadSongsHeardAsync(
        SqliteConnection connection, string start, string end, CancellationToken ct)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT COUNT(DISTINCT SongId)
            FROM DailySongStat
            WHERE ($start = '' OR Date >= $start) AND ($end = '' OR Date <= $end)
            """;
        cmd.Parameters.AddWithValue("$start", start);
        cmd.Parameters.AddWithValue("$end", end);
        object? value = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return value is null or DBNull ? 0 : Convert.ToInt32(value);
    }

    private static async Task<IReadOnlyList<StatsSong>> ReadTopSongsAsync(
        SqliteConnection connection, int limit, CancellationToken ct)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = $"""
            SELECT {SongSql.SelectColumns}, COALESCE(SUM(h.PlayCount), 0) AS Plays
            FROM Songs s
            INNER JOIN PlayHistory h ON h.SongId = s.Id
            LEFT JOIN Artists a ON a.Id = s.ArtistId
            LEFT JOIN Albums al ON al.Id = s.AlbumId
            GROUP BY s.Id
            ORDER BY Plays DESC, MAX(h.PlayedAt) DESC
            LIMIT $limit
            """;
        cmd.Parameters.AddWithValue("$limit", Math.Max(1, limit));
        using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var rows = new List<StatsSong>();
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            int plays = reader.IsDBNull(22) ? 0 : reader.GetInt32(22);
            rows.Add(new StatsSong(SongSql.Read(reader), plays));
        }
        return rows;
    }

    private static async Task<IReadOnlyList<StatsArtist>> ReadTopArtistsAsync(
        SqliteConnection connection, int limit, CancellationToken ct)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT CASE WHEN a.Name IS NULL OR TRIM(a.Name) = '' THEN '' ELSE TRIM(a.Name) END AS name,
                   SUM(t.plays) AS plays
            FROM (
                SELECT CASE WHEN sa.ArtistId IS NULL OR sa.ArtistId = 0 THEN s.ArtistId ELSE sa.ArtistId END AS artistId,
                       h.SongId AS songId,
                       SUM(h.PlayCount) AS plays
                FROM PlayHistory h
                INNER JOIN Songs s ON s.Id = h.SongId
                LEFT JOIN (SELECT DISTINCT SongId, ArtistId FROM SongArtists) sa ON sa.SongId = s.Id
                GROUP BY 1, 2
            ) t
            LEFT JOIN Artists a ON a.Id = t.artistId
            GROUP BY 1
            ORDER BY plays DESC, name ASC
            LIMIT $limit
            """;
        cmd.Parameters.AddWithValue("$limit", Math.Max(1, limit));
        using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var rows = new List<StatsArtist>();
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            rows.Add(new StatsArtist(
                reader.IsDBNull(0) ? "" : reader.GetString(0),
                reader.IsDBNull(1) ? 0 : reader.GetInt32(1)));
        }
        return rows;
    }

    private static async Task<IReadOnlyList<Song>> ReadRecentAsync(
        SqliteConnection connection, int limit, CancellationToken ct)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = $"""
            SELECT {SongSql.SelectColumns} {SongSql.From}
            INNER JOIN (
                SELECT SongId, MAX(PlayedAt) AS LastPlayed
                FROM PlayHistory
                GROUP BY SongId
                ORDER BY LastPlayed DESC
                LIMIT $limit
            ) h ON h.SongId = s.Id
            ORDER BY h.LastPlayed DESC
            """;
        cmd.Parameters.AddWithValue("$limit", Math.Max(1, limit));
        using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var rows = new List<Song>();
        while (await reader.ReadAsync(ct).ConfigureAwait(false)) rows.Add(SongSql.Read(reader));
        return rows;
    }

    /// <summary>
    /// M1 只写了 PlayHistory，没有 PlaySession/三张汇总表。首次打开统计页时从历史回填，
    /// 否则用户会看到“常听歌曲 90 次”但总播放次数是 0。只回填一次，之后由记录器增量维护。
    /// 老记录可能以毫秒甚至秒写入，用数量级归一化后再按本地时区分桶。
    /// </summary>
    private static void BackfillFromHistoryIfNeeded(SqliteConnection connection)
    {
        using var check = connection.CreateCommand();
        check.CommandText = """
            SELECT (SELECT COUNT(*) FROM DailyPlayStat), (SELECT COUNT(*) FROM PlayHistory)
            """;
        using var reader = check.ExecuteReader();
        if (!reader.Read()) return;
        int daily = reader.IsDBNull(0) ? 0 : reader.GetInt32(0);
        int history = reader.IsDBNull(1) ? 0 : reader.GetInt32(1);
        if (daily > 0 || history <= 0) return;

        using var transaction = connection.BeginTransaction();
        string normalized = """
            SELECT CASE WHEN PlayedAt > 100000000000 THEN PlayedAt / 1000 ELSE PlayedAt END AS ts,
                   COALESCE(PlayCount, 1) AS plays,
                   COALESCE(SongId, 0) AS songId
            FROM PlayHistory
            """;
        using (var dailyCmd = connection.CreateCommand())
        {
            dailyCmd.Transaction = transaction;
            dailyCmd.CommandText = $"""
                INSERT INTO DailyPlayStat(Date, PlayCount, TotalDurationMs, NightPlayCount)
                SELECT date(ts, 'unixepoch', 'localtime'),
                       COALESCE(SUM(plays), 0),
                       0,
                       COALESCE(SUM(CASE WHEN CAST(strftime('%H', ts, 'unixepoch', 'localtime') AS INTEGER) >= 21
                                           OR CAST(strftime('%H', ts, 'unixepoch', 'localtime') AS INTEGER) < 5
                                          THEN plays ELSE 0 END), 0)
                FROM ({normalized})
                GROUP BY date(ts, 'unixepoch', 'localtime')
                """;
            dailyCmd.ExecuteNonQuery();
        }
        using (var hourlyCmd = connection.CreateCommand())
        {
            hourlyCmd.Transaction = transaction;
            hourlyCmd.CommandText = $"""
                INSERT INTO HourlyPlayStat(DateHour, Date, Hour, PlayCount, TotalDurationMs)
                SELECT strftime('%Y-%m-%d %H', ts, 'unixepoch', 'localtime'),
                       date(ts, 'unixepoch', 'localtime'),
                       CAST(strftime('%H', ts, 'unixepoch', 'localtime') AS INTEGER),
                       COALESCE(SUM(plays), 0),
                       0
                FROM ({normalized})
                GROUP BY strftime('%Y-%m-%d %H', ts, 'unixepoch', 'localtime')
                """;
            hourlyCmd.ExecuteNonQuery();
        }
        using (var songCmd = connection.CreateCommand())
        {
            songCmd.Transaction = transaction;
            songCmd.CommandText = $"""
                INSERT INTO DailySongStat(DateSong, Date, SongId, PlayCount, TotalDurationMs)
                SELECT date(ts, 'unixepoch', 'localtime') || '|' || songId,
                       date(ts, 'unixepoch', 'localtime'),
                       songId,
                       COALESCE(SUM(plays), 0),
                       0
                FROM ({normalized})
                WHERE songId > 0
                GROUP BY date(ts, 'unixepoch', 'localtime'), songId
                """;
            songCmd.ExecuteNonQuery();
        }
        transaction.Commit();
    }
}
