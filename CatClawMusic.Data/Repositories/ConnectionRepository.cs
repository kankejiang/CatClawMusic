using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Models;
using CatClawMusic.Data.Db;
using Microsoft.Data.Sqlite;

namespace CatClawMusic.Data.Repositories;

public sealed class ConnectionRepository(CatClawDatabase db) : IConnectionRepository
{
    public async Task<IReadOnlyList<ConnectionProfile>> GetAllAsync(CancellationToken ct = default)
    {
        await db.EnsureInitializedAsync(ct).ConfigureAwait(false);
        using var connection = db.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = $"SELECT {Columns} FROM ConnectionProfiles ORDER BY Id";
        using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var result = new List<ConnectionProfile>();
        while (await reader.ReadAsync(ct).ConfigureAwait(false)) result.Add(Read(reader));
        return result;
    }

    public async Task<ConnectionProfile?> GetAsync(int id, CancellationToken ct = default)
    {
        await db.EnsureInitializedAsync(ct).ConfigureAwait(false);
        using var connection = db.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = $"SELECT {Columns} FROM ConnectionProfiles WHERE Id = $id";
        cmd.Parameters.AddWithValue("$id", id);
        using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await reader.ReadAsync(ct).ConfigureAwait(false) ? Read(reader) : null;
    }

    public async Task<int> SaveAsync(ConnectionProfile profile, CancellationToken ct = default)
    {
        await db.EnsureInitializedAsync(ct).ConfigureAwait(false);
        using var connection = db.Open();
        using var cmd = connection.CreateCommand();
        if (profile.Id > 0)
        {
            cmd.CommandText = """
                UPDATE ConnectionProfiles
                SET Name=$name, Protocol=$protocol, Host=$host, Port=$port, UserName=$user,
                    Password=$pass, BasePath=$base, IsEnabled=$enabled, ApiVersion=$api,
                    ClientName=$client, UseHttps=$https, DomainName=$domain,
                    ShareName=$share, ServerType=$serverType
                WHERE Id=$id
                """;
            cmd.Parameters.AddWithValue("$id", profile.Id);
        }
        else
        {
            cmd.CommandText = """
                INSERT INTO ConnectionProfiles
                    (Name, Protocol, Host, Port, UserName, Password, BasePath, IsEnabled,
                     ApiVersion, ClientName, UseHttps, DomainName, ShareName, ServerType)
                VALUES
                    ($name, $protocol, $host, $port, $user, $pass, $base, $enabled,
                     $api, $client, $https, $domain, $share, $serverType)
                """;
        }

        cmd.Parameters.AddWithValue("$name", profile.Name);
        cmd.Parameters.AddWithValue("$protocol", (int)profile.Protocol);
        cmd.Parameters.AddWithValue("$host", profile.Host);
        cmd.Parameters.AddWithValue("$port", profile.Port);
        cmd.Parameters.AddWithValue("$user", profile.UserName);
        cmd.Parameters.AddWithValue("$pass", profile.Password);
        cmd.Parameters.AddWithValue("$base", profile.BasePath);
        cmd.Parameters.AddWithValue("$enabled", profile.IsEnabled ? 1 : 0);
        cmd.Parameters.AddWithValue("$api", (object?)profile.ApiVersion ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$client", (object?)profile.ClientName ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$https", profile.UseHttps ? 1 : 0);
        cmd.Parameters.AddWithValue("$domain", (object?)profile.DomainName ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$share", (object?)profile.ShareName ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$serverType", profile.ServerType);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        if (profile.Id > 0) return profile.Id;

        using var last = connection.CreateCommand();
        last.CommandText = "SELECT last_insert_rowid()";
        return Convert.ToInt32(await last.ExecuteScalarAsync(ct).ConfigureAwait(false));
    }

    public async Task<bool> DeleteAsync(int id, CancellationToken ct = default)
    {
        await db.EnsureInitializedAsync(ct).ConfigureAwait(false);
        using var connection = db.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "DELETE FROM ConnectionProfiles WHERE Id=$id";
        cmd.Parameters.AddWithValue("$id", id);
        return await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false) > 0;
    }

    public async Task SetEnabledAsync(int id, bool enabled, CancellationToken ct = default)
    {
        await db.EnsureInitializedAsync(ct).ConfigureAwait(false);
        using var connection = db.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "UPDATE ConnectionProfiles SET IsEnabled=$enabled WHERE Id=$id";
        cmd.Parameters.AddWithValue("$enabled", enabled ? 1 : 0);
        cmd.Parameters.AddWithValue("$id", id);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private const string Columns = """
        Id, COALESCE(Name, ''), COALESCE(Protocol, 0), COALESCE(Host, ''), COALESCE(Port, 0),
        COALESCE(UserName, ''), COALESCE(Password, ''), COALESCE(BasePath, ''), COALESCE(IsEnabled, 1),
        ApiVersion, ClientName, COALESCE(UseHttps, 0), DomainName, ShareName, COALESCE(ServerType, 0)
        """;

    private static ConnectionProfile Read(SqliteDataReader reader) => new()
    {
        Id = reader.GetInt32(0),
        Name = reader.GetString(1),
        Protocol = (ProtocolType)reader.GetInt32(2),
        Host = reader.GetString(3),
        Port = reader.GetInt32(4),
        UserName = reader.GetString(5),
        Password = reader.GetString(6),
        BasePath = reader.GetString(7),
        IsEnabled = reader.GetInt32(8) != 0,
        ApiVersion = reader.IsDBNull(9) ? null : reader.GetString(9),
        ClientName = reader.IsDBNull(10) ? null : reader.GetString(10),
        UseHttps = reader.GetInt32(11) != 0,
        DomainName = reader.IsDBNull(12) ? null : reader.GetString(12),
        ShareName = reader.IsDBNull(13) ? null : reader.GetString(13),
        ServerType = reader.GetInt32(14),
    };
}
