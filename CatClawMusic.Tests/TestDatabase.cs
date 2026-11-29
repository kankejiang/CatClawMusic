using CatClawMusic.Data;
using CatClawMusic.Data.Db;
using Microsoft.Data.Sqlite;

namespace CatClawMusic.Tests;

internal sealed class TestDatabase : IDisposable
{
    public TestDatabase()
    {
        Root = TestPaths.TempDirectory("db");
        Paths = new AppPaths(Root);
        Db = new CatClawDatabase(Paths);
        Db.EnsureInitializedAsync().GetAwaiter().GetResult();
    }

    public string Root { get; }
    public AppPaths Paths { get; }
    public CatClawDatabase Db { get; }

    public SqliteConnection Open() => Db.Open();

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(Root, recursive: true); } catch { /* 测试清理失败不影响结果 */ }
    }
}
