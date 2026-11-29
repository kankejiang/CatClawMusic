using CatClawMusic.Core.Abstractions;
using Microsoft.Data.Sqlite;

namespace CatClawMusic.Data.Db;

/// <summary>
/// SQLite 数据库。17 张业务表与 Android 线上库 <c>docs-schema/catclaw.reference.sqlite.sql</c>
/// 逐表逐列一致，为将来直接打开 Android 备份留路。
/// </summary>
public sealed class CatClawDatabase
{
    private readonly IAppPaths _paths;
    private readonly SemaphoreSlim _initGate = new(1, 1);
    private volatile bool _initialized;

    public CatClawDatabase(IAppPaths paths)
    {
        _paths = paths;
    }

    public string DatabasePath => _paths.DatabasePath;

    public SqliteConnection Open()
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = _paths.DatabasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            DefaultTimeout = 30,
        }.ToString());
        connection.Open();
        return connection;
    }

    public async Task EnsureInitializedAsync(CancellationToken ct = default)
    {
        if (_initialized) return;
        await _initGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_initialized) return;
            Directory.CreateDirectory(_paths.DataDirectory);
            using var connection = Open();
            using (var check = connection.CreateCommand())
            {
                check.CommandText =
                    "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='Songs'";
                bool hasSongs = Convert.ToInt64(check.ExecuteScalar()) > 0;
                if (!hasSongs)
                {
                    foreach (string statement in ReadSchemaStatements())
                    {
                        using var cmd = connection.CreateCommand();
                        cmd.CommandText = statement;
                        cmd.ExecuteNonQuery();
                    }
                }
            }
            using (var version = connection.CreateCommand())
            {
                version.CommandText = "PRAGMA user_version = 1";
                version.ExecuteNonQuery();
            }
            using (var wal = connection.CreateCommand())
            {
                wal.CommandText = "PRAGMA journal_mode = WAL";
                wal.ExecuteNonQuery();
            }
            _initialized = true;
        }
        finally
        {
            _initGate.Release();
        }
    }

    private static IEnumerable<string> ReadSchemaStatements()
    {
        using var stream = typeof(CatClawDatabase).Assembly
            .GetManifestResourceStream("CatClawMusic.Data.Db.Schema.sql");
        if (stream is null)
            throw new InvalidOperationException("未找到内嵌 Schema.sql");
        using var reader = new StreamReader(stream);
        string script = reader.ReadToEnd();
        foreach (string part in script.Split(';'))
        {
            string statement = part.Trim();
            if (statement.Length > 0) yield return statement;
        }
    }
}
