using CatClawMusic.Core.Stats;
using CatClawMusic.Data.Repositories;
using Xunit;

namespace CatClawMusic.Tests.Data;

public class StatsRepositoryTests
{
    [Fact]
    public async Task LoadsCurrentAndPreviousRangesAndRankings()
    {
        using var test = new TestDatabase();
        using (var connection = test.Open())
        {
            using var artist = connection.CreateCommand();
            artist.CommandText = "INSERT INTO Artists (Name) VALUES ('A')";
            artist.ExecuteNonQuery();

            using var song = connection.CreateCommand();
            song.CommandText = """
                INSERT INTO Songs (Title, ArtistId, Duration, FilePath, Source)
                VALUES ('Song', (SELECT Id FROM Artists LIMIT 1), 180, '/m/a.mp3', 0)
                """;
            song.ExecuteNonQuery();

            using var daily = connection.CreateCommand();
            daily.CommandText = """
                INSERT INTO DailyPlayStat (Date, PlayCount, TotalDurationMs, NightPlayCount) VALUES
                    ('2026-03-04', 3, 40000, 1),
                    ('2026-03-06', 5, 60000, 2),
                    ('2026-02-25', 9, 90000, 0)
                """;
            daily.ExecuteNonQuery();

            using var hourly = connection.CreateCommand();
            hourly.CommandText = """
                INSERT INTO HourlyPlayStat (DateHour, Date, Hour, PlayCount, TotalDurationMs) VALUES
                    ('2026-03-04 09', '2026-03-04', 9, 2, 20000),
                    ('2026-03-06 09', '2026-03-06', 9, 3, 30000),
                    ('2026-03-06 23', '2026-03-06', 23, 1, 5000)
                """;
            hourly.ExecuteNonQuery();

            using var songs = connection.CreateCommand();
            songs.CommandText = """
                INSERT INTO DailySongStat (DateSong, Date, SongId, PlayCount, TotalDurationMs) VALUES
                    ('2026-03-04|1', '2026-03-04', 1, 1, 0),
                    ('2026-03-06|1', '2026-03-06', 1, 1, 0)
                """;
            songs.ExecuteNonQuery();

            using var history = connection.CreateCommand();
            history.CommandText = "INSERT INTO PlayHistory (SongId, PlayedAt, PlayCount) VALUES (1, 1000, 5)";
            history.ExecuteNonQuery();
        }

        var repo = new StatsRepository(test.Db);
        var data = await repo.LoadAsync(StatsRange.Week, new DateOnly(2026, 3, 10));

        Assert.Equal(2, data.Days.Count);
        Assert.Equal(8, data.Days.Sum(d => d.Plays));
        Assert.Equal(100_000, data.Days.Sum(d => d.TotalMs));
        Assert.Single(data.PreviousDays);
        Assert.Equal(9, data.PreviousDays[0].Plays);
        Assert.Equal(2, data.Hours.Count);
        Assert.Equal(5, data.Hours.First(h => h.Hour == 9).Plays);
        Assert.Equal(1, data.SongsHeard);
        Assert.Single(data.TopSongs);
        Assert.Equal("Song", data.TopSongs[0].Song.Title);
        Assert.Equal(5, data.TopSongs[0].Plays);
        Assert.Single(data.TopArtists);
        Assert.Equal("A", data.TopArtists[0].Name);
        Assert.Single(data.RecentSongs);
    }

    [Fact]
    public async Task RecorderCreatesSessionAndSummaryRows()
    {
        using var test = new TestDatabase();
        using (var connection = test.Open())
        {
            using var song = connection.CreateCommand();
            song.CommandText = """
                INSERT INTO Songs (Title, Duration, FilePath, Source)
                VALUES ('Song', 180, '/m/a.mp3', 0)
                """;
            song.ExecuteNonQuery();
        }

        var history = new HistoryRepository(test.Db);
        var recorder = new ListeningSessionRecorder(test.Db, history);
        await recorder.RecordAsync(1);

        using var check = test.Open();
        Assert.Equal(1, Scalar(check, "SELECT COUNT(*) FROM PlayHistory"));
        Assert.Equal(1, Scalar(check, "SELECT COUNT(*) FROM PlaySession"));
        Assert.Equal(1, Scalar(check, "SELECT COALESCE(SUM(PlayCount), 0) FROM DailyPlayStat"));
        Assert.Equal(1, Scalar(check, "SELECT COALESCE(SUM(PlayCount), 0) FROM HourlyPlayStat"));
        Assert.Equal(1, Scalar(check, "SELECT COALESCE(SUM(PlayCount), 0) FROM DailySongStat"));
    }

    private static int Scalar(Microsoft.Data.Sqlite.SqliteConnection connection, string sql)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToInt32(cmd.ExecuteScalar());
    }
}
