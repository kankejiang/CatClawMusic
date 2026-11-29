using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Xunit;

namespace CatClawMusic.Tests.Data;

public class SchemaParityTests
{
    private static readonly Regex TableRegex = new(
        "CREATE TABLE\\s+\"?([A-Za-z_][A-Za-z0-9_]*)\"?\\s*\\((.*?)\\)\\s*;",
        RegexOptions.Singleline | RegexOptions.Compiled);

    private static readonly Regex ColumnRegex = new(
        "^\\s*\"([A-Za-z_][A-Za-z0-9_]*)\"\\s+",
        RegexOptions.Multiline | RegexOptions.Compiled);

    [Fact]
    public void CreatedSchemaMatchesAndroidReferenceColumnForColumn()
    {
        var expected = ReadReferenceSchema();
        using var test = new TestDatabase();
        using var connection = test.Open();

        var actualTables = new HashSet<string>();
        using (var cmd = connection.CreateCommand())
        {
            cmd.CommandText = "SELECT name FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%'";
            using var reader = cmd.ExecuteReader();
            while (reader.Read()) actualTables.Add(reader.GetString(0));
        }

        Assert.Equal(expected.Keys.OrderBy(x => x), actualTables.OrderBy(x => x));

        foreach (var (table, columns) in expected)
        {
            var actualColumns = new List<string>();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = $"PRAGMA table_info(\"{table}\")";
            using var reader = cmd.ExecuteReader();
            while (reader.Read()) actualColumns.Add(reader.GetString(1));
            Assert.Equal(columns, actualColumns);
        }
    }

    private static Dictionary<string, List<string>> ReadReferenceSchema()
    {
        string path = Path.Combine(
            TestPaths.RepoRoot, "CatClawMusic.Android", "docs-schema", "catclaw.reference.sqlite.sql");
        Assert.True(File.Exists(path), path);
        string sql = File.ReadAllText(path);
        var result = new Dictionary<string, List<string>>();
        foreach (Match table in TableRegex.Matches(sql))
        {
            string name = table.Groups[1].Value;
            if (name == "sqlite_sequence") continue;
            var columns = new List<string>();
            // 参考 SQL 的最后一列可能和前一列挤在同一行，逐行按引号切分才能不漏
            foreach (string line in table.Groups[2].Value.Split('\n'))
            {
                string[] parts = line.Split('"');
                for (int i = 1; i < parts.Length; i += 2)
                {
                    string column = parts[i].Trim();
                    if (column.Length > 0) columns.Add(column);
                }
            }
            Assert.NotEmpty(columns);
            result[name] = columns;
        }
        return result;
    }

    [Fact]
    public void BusinessTableCountIsSeventeen()
    {
        var expected = ReadReferenceSchema();
        Assert.Equal(17, expected.Count);
    }

    [Fact]
    public async Task DatabaseCanBeInitializedTwiceWithoutError()
    {
        using var test = new TestDatabase();
        await test.Db.EnsureInitializedAsync();
        using var connection = test.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM Songs";
        Assert.Equal(0L, Convert.ToInt64(cmd.ExecuteScalar()));
    }
}
