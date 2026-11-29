using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.AI;
using Microsoft.Data.Sqlite;

namespace CatClawMusic.Data.AI;

/// <summary>
/// Yuki 人格词库 <c>wordlib.db</c> 的只读 SQLite 数据源，SQL 与 Android
/// <c>data/.../SqliteWordSource.kt</c> / MAUI <c>YukiWordLibrary</c> 逐条对齐：
///   - <c>Matches</c>：<c>? LIKE '%' || Trigger || '%' ORDER BY LENGTH(Trigger) DESC LIMIT ?</c>
///     —— 用户消息包含触发词即命中，最长（最具体）的排前面；
///   - <c>Random</c>：<c>ORDER BY RANDOM() LIMIT ?</c>。
///
/// Windows 资产是普通文件（不是 APK 压缩 asset），无需像 Android 那样先复制到可写目录，
/// 直接以 <see cref="SqliteOpenMode.ReadOnly"/> 打开 <c>{AppContext.BaseDirectory}/Assets/wordlib.db</c>。
///
/// **线程安全选择：每次查询新建只读连接**（而不是单连接 + lock）。词库查询是低频调用，
/// 连接建立成本可忽略；这样天然线程安全、没有长连接生命周期/释放顺序问题，VM 里临时 new 也不会泄漏。
/// 任何 SQLite 异常/文件缺失都收敛为空列表（<see cref="LastError"/> 保留原因），不向上抛。
/// </summary>
public sealed class SqliteWordSource : IYukiWordSource, IDisposable
{
    /// <summary>词库文件名（与 Android asset 同名）。</summary>
    public const string DatabaseFileName = "wordlib.db";

    /// <summary>随构建输出的资产子目录。</summary>
    public const string AssetsDirectoryName = "Assets";

    /// <summary>词库表名（Android <c>WordEntry(Id, Trigger, Reply)</c>）。</summary>
    public const string TableName = "WordEntry";

    /// <summary>查询条数上限（防止调用方传巨大 LIMIT 拖慢 UI）。</summary>
    public const int MaxLimit = 1000;

    /// <summary>查询条数下限。</summary>
    public const int MinLimit = 1;

    private readonly object _gate = new();
    private bool _disposed;

    /// <summary>
    /// <paramref name="databasePath"/> 为 null/空时用随构建输出的
    /// <c>{AppContext.BaseDirectory}/Assets/wordlib.db</c>；测试可显式传临时库路径。
    /// </summary>
    public SqliteWordSource(string? databasePath = null)
    {
        DatabasePath = string.IsNullOrWhiteSpace(databasePath)
            ? DefaultDatabasePath()
            : Path.GetFullPath(databasePath);
    }

    /// <summary>默认资产路径：<c>{AppContext.BaseDirectory}/Assets/wordlib.db</c>。</summary>
    public static string DefaultDatabasePath() =>
        Path.Combine(AppContext.BaseDirectory, AssetsDirectoryName, DatabaseFileName);

    /// <summary>实际使用的库路径（只读）。</summary>
    public string DatabasePath { get; }

    /// <summary>文件存在且未释放（仅文件级判断，不打开连接）。</summary>
    public bool IsAvailable => !_disposed && File.Exists(DatabasePath);

    /// <summary>最近一次失败原因；成功查询后清空。</summary>
    public string? LastError { get; private set; }

    /// <summary>把调用方的 limit 钳到 1..1000（词库表很大，避免一次拉太多）。</summary>
    public static int ClampLimit(int limit) => Math.Clamp(limit, MinLimit, MaxLimit);

    public IReadOnlyList<WordPair> Matches(string message, int limit)
    {
        string query = (message ?? "").Trim();
        if (query.Length == 0) return Array.Empty<WordPair>();

        int safeLimit = ClampLimit(limit);
        return Query(
            "SELECT Trigger, Reply FROM WordEntry " +
            "WHERE $message LIKE '%' || Trigger || '%' " +
            "ORDER BY LENGTH(Trigger) DESC LIMIT $limit",
            command =>
            {
                command.Parameters.AddWithValue("$message", query);
                command.Parameters.AddWithValue("$limit", safeLimit);
            });
    }

    public IReadOnlyList<WordPair> Random(int limit)
    {
        int safeLimit = ClampLimit(limit);
        return Query(
            "SELECT Trigger, Reply FROM WordEntry ORDER BY RANDOM() LIMIT $limit",
            command => command.Parameters.AddWithValue("$limit", safeLimit));
    }

    /// <summary>只读源没有长连接；Dispose 只标记失效，后续查询返回空（VM 临时实例可安全丢弃）。</summary>
    public void Dispose()
    {
        lock (_gate) _disposed = true;
    }

    private IReadOnlyList<WordPair> Query(string sql, Action<SqliteCommand> bind)
    {
        if (_disposed) return Array.Empty<WordPair>();
        lock (_gate)
        {
            if (_disposed) return Array.Empty<WordPair>();
            try
            {
                if (!File.Exists(DatabasePath))
                {
                    LastError = "词库文件不存在：" + DatabasePath;
                    return Array.Empty<WordPair>();
                }

                var builder = new SqliteConnectionStringBuilder
                {
                    DataSource = DatabasePath,
                    Mode = SqliteOpenMode.ReadOnly,
                    Cache = SqliteCacheMode.Private,
                    DefaultTimeout = 5,
                };
                using var connection = new SqliteConnection(builder.ToString());
                connection.Open();
                using SqliteCommand command = connection.CreateCommand();
                command.CommandText = sql;
                bind(command);
                using SqliteDataReader reader = command.ExecuteReader();
                var rows = new List<WordPair>();
                while (reader.Read())
                {
                    string trigger = reader.IsDBNull(0) ? "" : reader.GetString(0);
                    string reply = reader.IsDBNull(1) ? "" : reader.GetString(1);
                    rows.Add(new WordPair(trigger, reply));
                }
                LastError = null;
                return rows;
            }
            catch (Exception ex)
            {
                // 文件损坏/不是 SQLite/缺表/被占用：一律当作「没有词库」，不打断聊天。
                LastError = ex.Message;
                return Array.Empty<WordPair>();
            }
        }
    }
}
