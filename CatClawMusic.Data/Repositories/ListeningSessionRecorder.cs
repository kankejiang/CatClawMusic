using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Stats;
using CatClawMusic.Data.Db;

namespace CatClawMusic.Data.Repositories;

/// <summary>
/// 一次聆听的落库：开始写 PlayHistory + PlaySession，播放中按位置增量刷新会话，
/// 三张汇总表按同一份键做 UPSERT。实现对齐 Android 的 PlayHistoryRecorder：
/// 进度取最大值而不是墙钟差值，暂停时立刻结算，换歌时补交上一段。
/// </summary>
public sealed class ListeningSessionRecorder(
    CatClawDatabase db,
    IHistoryRepository history) : IPlaybackHistoryRecorder
{
    private const int FlushIntervalSeconds = 30;
    private const int MaxSessions = 2000;

    private readonly object _gate = new();
    private readonly SemaphoreSlim _dbGate = new(1, 1);

    private int _sessionSongId;
    private int _sessionId;
    private long _maxPositionMs;
    private long _lastFlushedMs;
    private DateTimeOffset _lastFlushAt;

    public async Task RecordAsync(int songId, CancellationToken ct = default)
    {
        if (songId <= 0) return;
        long? pendingId = null;
        long pendingMs = 0;
        lock (_gate)
        {
            if (_sessionId > 0 && _maxPositionMs > _lastFlushedMs)
            {
                pendingId = _sessionId;
                pendingMs = _maxPositionMs;
            }
            _sessionId = 0;
            _sessionSongId = 0;
            _maxPositionMs = 0;
            _lastFlushedMs = 0;
            _lastFlushAt = DateTimeOffset.UtcNow;
        }

        if (pendingId is long id) await FlushAsync(id, pendingMs, ct).ConfigureAwait(false);
        await _dbGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await history.RecordAsync(songId, ct).ConfigureAwait(false);
            long nowSeconds = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var keys = PlayStatRules.KeysFor(nowSeconds, songId);

            await db.EnsureInitializedAsync(ct).ConfigureAwait(false);
            using var connection = db.Open();
            using var transaction = connection.BeginTransaction();
            long sessionId = InsertSession(connection, transaction, songId, nowSeconds);
            BumpDaily(connection, transaction, keys.Date, 1, 0, keys.Night ? 1 : 0);
            BumpHourly(connection, transaction, keys.DateHour, keys.Date, keys.Hour, 1, 0);
            BumpSong(connection, transaction, keys.DateSong, keys.Date, songId, 1, 0);
            TrimSessions(connection, transaction);
            transaction.Commit();

            lock (_gate)
            {
                _sessionSongId = songId;
                _sessionId = (int)sessionId;
                _maxPositionMs = 0;
                _lastFlushedMs = 0;
                _lastFlushAt = DateTimeOffset.UtcNow;
            }
        }
        finally
        {
            _dbGate.Release();
        }
    }

    public void Sample(int songId, long positionMs, bool playing)
    {
        long? flushId = null;
        long flushMs = 0;
        lock (_gate)
        {
            if (songId <= 0 || songId != _sessionSongId || _sessionId <= 0) return;
            if (positionMs > _maxPositionMs) _maxPositionMs = positionMs;
            bool moved = _maxPositionMs > _lastFlushedMs;
            if (!moved) return;

            bool due;
            if (!playing)
            {
                // 暂停/拖动时位置可能已变化；立刻结算，进程随时可能退出。
                due = true;
            }
            else
            {
                due = (DateTimeOffset.UtcNow - _lastFlushAt).TotalSeconds >= FlushIntervalSeconds;
            }
            if (!due) return;

            flushId = _sessionId;
            flushMs = _maxPositionMs;
            _lastFlushedMs = _maxPositionMs;
            _lastFlushAt = DateTimeOffset.UtcNow;
        }

        if (flushId is long id) _ = FlushAsync(id, flushMs, CancellationToken.None);
    }

    public async Task FlushPendingAsync(CancellationToken ct = default)
    {
        long? id = null;
        long ms = 0;
        lock (_gate)
        {
            if (_sessionId > 0 && _maxPositionMs > _lastFlushedMs)
            {
                id = _sessionId;
                ms = _maxPositionMs;
                _lastFlushedMs = _maxPositionMs;
            }
        }
        if (id is long sessionId) await FlushAsync(sessionId, ms, ct).ConfigureAwait(false);
    }

    private async Task FlushAsync(long sessionId, long totalMs, CancellationToken ct)
    {
        if (sessionId <= 0) return;
        await _dbGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await db.EnsureInitializedAsync(ct).ConfigureAwait(false);
            using var connection = db.Open();
            using var transaction = connection.BeginTransaction();

            long previousMs;
            long playedAt;
            int songId;
            using (var read = connection.CreateCommand())
            {
                read.CommandText = "SELECT SongId, PlayedAt, COALESCE(DurationMs, 0) FROM PlaySession WHERE Id = $id";
                read.Transaction = transaction;
                read.Parameters.AddWithValue("$id", sessionId);
                using var reader = read.ExecuteReader();
                if (!reader.Read())
                {
                    transaction.Rollback();
                    return;
                }
                songId = reader.IsDBNull(0) ? 0 : reader.GetInt32(0);
                playedAt = reader.IsDBNull(1) ? 0 : reader.GetInt64(1);
                previousMs = reader.IsDBNull(2) ? 0 : reader.GetInt64(2);
            }

            long next = Math.Max(0, totalMs);
            long delta = next - previousMs;
            if (delta <= 0)
            {
                transaction.Commit();
                return;
            }

            long nowSeconds = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            using (var update = connection.CreateCommand())
            {
                update.CommandText = "UPDATE PlaySession SET DurationMs = $ms, PlayedAt = $at WHERE Id = $id";
                update.Transaction = transaction;
                update.Parameters.AddWithValue("$ms", next);
                update.Parameters.AddWithValue("$at", nowSeconds);
                update.Parameters.AddWithValue("$id", sessionId);
                update.ExecuteNonQuery();
            }

            // 跨午夜时归到会话开始那天：键始终取旧 PlayedAt。
            var keys = PlayStatRules.KeysFor(playedAt, songId);
            BumpDaily(connection, transaction, keys.Date, 0, delta, 0);
            BumpHourly(connection, transaction, keys.DateHour, keys.Date, keys.Hour, 0, delta);
            BumpSong(connection, transaction, keys.DateSong, keys.Date, songId, 0, delta);
            transaction.Commit();
        }
        catch
        {
            // 记录链是 fire-and-forget；失败不能影响播放，下一次采样会再次尝试。
        }
        finally
        {
            _dbGate.Release();
        }
    }

    private static long InsertSession(Microsoft.Data.Sqlite.SqliteConnection connection,
        Microsoft.Data.Sqlite.SqliteTransaction transaction, int songId, long nowSeconds)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = "INSERT INTO PlaySession (SongId, PlayedAt, DurationMs) VALUES ($song, $at, 0)";
        cmd.Parameters.AddWithValue("$song", songId);
        cmd.Parameters.AddWithValue("$at", nowSeconds);
        cmd.ExecuteNonQuery();
        using var read = connection.CreateCommand();
        read.Transaction = transaction;
        read.CommandText = "SELECT last_insert_rowid()";
        return Convert.ToInt64(read.ExecuteScalar());
    }

    private static void BumpDaily(Microsoft.Data.Sqlite.SqliteConnection connection,
        Microsoft.Data.Sqlite.SqliteTransaction transaction, string date, int plays, long ms, int night)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = """
            INSERT INTO DailyPlayStat(Date, PlayCount, TotalDurationMs, NightPlayCount)
            VALUES ($date, $plays, $ms, $night)
            ON CONFLICT(Date) DO UPDATE SET
                PlayCount = PlayCount + excluded.PlayCount,
                TotalDurationMs = TotalDurationMs + excluded.TotalDurationMs,
                NightPlayCount = NightPlayCount + excluded.NightPlayCount
            """;
        cmd.Parameters.AddWithValue("$date", date);
        cmd.Parameters.AddWithValue("$plays", plays);
        cmd.Parameters.AddWithValue("$ms", ms);
        cmd.Parameters.AddWithValue("$night", night);
        cmd.ExecuteNonQuery();
    }

    private static void BumpHourly(Microsoft.Data.Sqlite.SqliteConnection connection,
        Microsoft.Data.Sqlite.SqliteTransaction transaction, string dateHour, string date, int hour, int plays, long ms)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = """
            INSERT INTO HourlyPlayStat(DateHour, Date, Hour, PlayCount, TotalDurationMs)
            VALUES ($dh, $date, $hour, $plays, $ms)
            ON CONFLICT(DateHour) DO UPDATE SET
                PlayCount = PlayCount + excluded.PlayCount,
                TotalDurationMs = TotalDurationMs + excluded.TotalDurationMs
            """;
        cmd.Parameters.AddWithValue("$dh", dateHour);
        cmd.Parameters.AddWithValue("$date", date);
        cmd.Parameters.AddWithValue("$hour", hour);
        cmd.Parameters.AddWithValue("$plays", plays);
        cmd.Parameters.AddWithValue("$ms", ms);
        cmd.ExecuteNonQuery();
    }

    private static void BumpSong(Microsoft.Data.Sqlite.SqliteConnection connection,
        Microsoft.Data.Sqlite.SqliteTransaction transaction, string dateSong, string date, int songId, int plays, long ms)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = """
            INSERT INTO DailySongStat(DateSong, Date, SongId, PlayCount, TotalDurationMs)
            VALUES ($ds, $date, $song, $plays, $ms)
            ON CONFLICT(DateSong) DO UPDATE SET
                PlayCount = PlayCount + excluded.PlayCount,
                TotalDurationMs = TotalDurationMs + excluded.TotalDurationMs
            """;
        cmd.Parameters.AddWithValue("$ds", dateSong);
        cmd.Parameters.AddWithValue("$date", date);
        cmd.Parameters.AddWithValue("$song", songId);
        cmd.Parameters.AddWithValue("$plays", plays);
        cmd.Parameters.AddWithValue("$ms", ms);
        cmd.ExecuteNonQuery();
    }

    private static void TrimSessions(Microsoft.Data.Sqlite.SqliteConnection connection,
        Microsoft.Data.Sqlite.SqliteTransaction transaction)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = """
            DELETE FROM PlaySession WHERE Id NOT IN (
                SELECT Id FROM PlaySession ORDER BY PlayedAt DESC, Id DESC LIMIT 2000
            )
            """;
        cmd.ExecuteNonQuery();
    }
}
