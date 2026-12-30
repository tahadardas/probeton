using System.Collections.Concurrent;
using System.Globalization;
using Microsoft.Data.Sqlite;
using Propeton.Infrastructure.Diagnostics;

namespace Propeton.Infrastructure.Database;

/// <summary>
/// Is a database that passes integrity_check also one of this program's? What it must hold is not written here a second time: it is
/// what the migrations up to its own version create, built once in memory. Reads only; nothing is migrated or repaired.
/// </summary>
public static class SchemaCheck
{
    public const string Rejected = "تعذر اعتماد النسخة الاحتياطية بسبب نقص في بنية قاعدة البيانات. لم يتم تغيير قاعدة البيانات الحالية.";
    private static readonly ConcurrentDictionary<int, IReadOnlyDictionary<string, string[]>> Expected = new();

    /// <summary>Names of the absent tables and table.column; empty when nothing its version needs is missing.</summary>
    public static IReadOnlyList<string> Missing(string file)
    {
        using var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = file, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ConnectionString);
        c.Open();
        int version;
        try { using var q = c.CreateCommand(); q.CommandText = "SELECT COALESCE(MAX(version),0) FROM schema_migrations"; version = Convert.ToInt32(q.ExecuteScalar(), CultureInfo.InvariantCulture); }
        catch (SqliteException) { return new[] { "schema_migrations" }; }
        if (version < 1) return new[] { "schema_migrations" };
        var have = Read(c);
        var missing = new List<string>();
        foreach (var (table, columns) in Expected.GetOrAdd(Math.Min(version, SqliteMigrator.LatestVersion), Build))
        {
            if (!have.TryGetValue(table, out var present)) { missing.Add(table); continue; }
            missing.AddRange(columns.Except(present, StringComparer.OrdinalIgnoreCase).Select(x => table + "." + x));
        }
        return missing;
    }

    public static void ValidateRequiredSchema(string file)
    {
        var missing = Missing(file);
        if (missing.Count == 0) return;
        ApplicationFailureLog.Write("SCHEMA_INCOMPLETE", new InvalidOperationException(string.Join(", ", missing)));
        throw new InvalidOperationException(Rejected);
    }

    private static IReadOnlyDictionary<string, string[]> Build(int version)
    {
        using var c = new SqliteConnection("Data Source=:memory:;Pooling=False"); c.Open();
        foreach (var sql in SqliteMigrator.Scripts(version)) { using var q = c.CreateCommand(); q.CommandText = sql; q.ExecuteNonQuery(); }
        return Read(c);
    }

    private static Dictionary<string, string[]> Read(SqliteConnection c)
    {
        var tables = new List<string>();
        using (var q = c.CreateCommand())
        {
            q.CommandText = "SELECT name FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%'";
            using var r = q.ExecuteReader(); while (r.Read()) tables.Add(r.GetString(0));
        }
        var result = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var table in tables)
        {
            using var q = c.CreateCommand(); q.CommandText = "PRAGMA table_info(\"" + table.Replace("\"", "\"\"") + "\")";
            using var r = q.ExecuteReader(); var columns = new List<string>(); while (r.Read()) columns.Add(r.GetString(1));
            result[table] = columns.ToArray();
        }
        return result;
    }
}
