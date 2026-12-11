using CatClawMusic.Core.Abstractions;
using CatClawMusic.Data.Db;
using Microsoft.Data.Sqlite;

namespace CatClawMusic.Data.AI;

/// <summary>
/// 聊天历史持久化（SQLite），对应 Android Room <c>ChatDao</c> / C# <c>MusicDatabase.Chat.cs</c>。
///
/// 既有库里的 <c>ChatMessageRecord</c> 表（Id/Role/Content/Timestamp）就是为这条链路预留的 ——
/// 表结构与 Android 参考 schema 逐列一致，所以这里**不需要改 schema**。
///
/// ⚠ 排序列用自增 Id 而不是 Timestamp，与 C# 的 <c>OrderByDescending(r =&gt; r.Id)</c> 一致：
/// 同一毫秒内连写两条时 Timestamp 并列，只有自增 Id 能定序。
/// </summary>
public sealed class SqliteConversationStore(CatClawDatabase db) : IConversationStore
{
    public async Task<long> AppendAsync(string role, string content, CancellationToken ct = default)
    {
        await db.EnsureInitializedAsync(ct).ConfigureAwait(false);
        using SqliteConnection connection = db.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO ChatMessageRecord (Role, Content, Timestamp) VALUES ($role, $content, $timestamp);
            SELECT last_insert_rowid();
            """;
        command.Parameters.AddWithValue("$role", role ?? "");
        command.Parameters.AddWithValue("$content", content ?? "");
        command.Parameters.AddWithValue("$timestamp", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        object? result = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return result is null ? 0L : Convert.ToInt64(result);
    }

    public async Task<IReadOnlyList<ConversationMessage>> GetRecentAsync(int limit, CancellationToken ct = default)
    {
        await db.EnsureInitializedAsync(ct).ConfigureAwait(false);
        using SqliteConnection connection = db.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT Id, Role, Content, Timestamp FROM (
                SELECT Id, Role, Content, Timestamp FROM ChatMessageRecord ORDER BY Id DESC LIMIT $limit
            ) ORDER BY Id ASC
            """;
        command.Parameters.AddWithValue("$limit", Math.Max(1, limit));
        return await ReadAllAsync(command, ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<ConversationMessage>> GetOlderThanAsync(
        long beforeId,
        int limit,
        CancellationToken ct = default)
    {
        await db.EnsureInitializedAsync(ct).ConfigureAwait(false);
        using SqliteConnection connection = db.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT Id, Role, Content, Timestamp FROM (
                SELECT Id, Role, Content, Timestamp FROM ChatMessageRecord
                WHERE Id < $beforeId ORDER BY Id DESC LIMIT $limit
            ) ORDER BY Id ASC
            """;
        command.Parameters.AddWithValue("$beforeId", beforeId);
        command.Parameters.AddWithValue("$limit", Math.Max(1, limit));
        return await ReadAllAsync(command, ct).ConfigureAwait(false);
    }

    public async Task<int> CountAsync(CancellationToken ct = default)
    {
        await db.EnsureInitializedAsync(ct).ConfigureAwait(false);
        using SqliteConnection connection = db.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM ChatMessageRecord";
        object? result = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return result is null ? 0 : Convert.ToInt32(result);
    }

    public async Task TrimKeepingNewestAsync(int keep, CancellationToken ct = default)
    {
        await db.EnsureInitializedAsync(ct).ConfigureAwait(false);
        using SqliteConnection connection = db.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            DELETE FROM ChatMessageRecord WHERE Id NOT IN (
                SELECT Id FROM ChatMessageRecord ORDER BY Id DESC LIMIT $keep
            )
            """;
        command.Parameters.AddWithValue("$keep", Math.Max(0, keep));
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task<int> DeleteNewestAsync(int count, CancellationToken ct = default)
    {
        int keep = Math.Max(0, count);
        if (keep == 0) return 0;

        await db.EnsureInitializedAsync(ct).ConfigureAwait(false);
        using SqliteConnection connection = db.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            DELETE FROM ChatMessageRecord WHERE Id IN (
                SELECT Id FROM ChatMessageRecord ORDER BY Id DESC LIMIT $count
            )
            """;
        command.Parameters.AddWithValue("$count", keep);
        return await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }
    public async Task ClearAsync(CancellationToken ct = default)
    {
        await db.EnsureInitializedAsync(ct).ConfigureAwait(false);
        using SqliteConnection connection = db.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "DELETE FROM ChatMessageRecord";
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task<IReadOnlyList<ConversationMessage>> ReadAllAsync(
        SqliteCommand command,
        CancellationToken ct)
    {
        var result = new List<ConversationMessage>();
        using SqliteDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            long id = reader.IsDBNull(0) ? 0L : reader.GetInt64(0);
            string role = reader.IsDBNull(1) ? "" : reader.GetString(1);
            string content = reader.IsDBNull(2) ? "" : reader.GetString(2);
            long timestamp = reader.IsDBNull(3) ? 0L : reader.GetInt64(3);
            result.Add(new ConversationMessage(id, role, content, timestamp));
        }
        return result;
    }
}
