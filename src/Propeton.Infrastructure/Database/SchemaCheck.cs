using System.Collections.Concurrent;
using System.Globalization;
using System.Text.RegularExpressions;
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
    private sealed record Schema(Dictionary<string, string[]> Tables, Dictionary<string, string> Constraints);
    private static readonly ConcurrentDictionary<int, Schema> Expected = new();

    /// <summary>Names of the absent tables and table.column; empty when nothing its version needs is missing.</summary>
    public static IReadOnlyList<string> Missing(string file)
    {
        using var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = file, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ConnectionString);
        c.Open();
        int version;
        try { using var q = c.CreateCommand(); q.CommandText = "SELECT COALESCE(MAX(version),0) FROM schema_migrations"; version = Convert.ToInt32(q.ExecuteScalar(), CultureInfo.InvariantCulture); }
        catch (SqliteException) { return new[] { "schema_migrations" }; }
        if (version < 1) return new[] { "schema_migrations" };
        // the highest number proves nothing about the ones before it
        var applied = Rows(c, "SELECT version FROM schema_migrations", r => r.GetInt32(0)).ToHashSet();
        var missing = Enumerable.Range(1, version).Where(n => !applied.Contains(n)).Select(n => "schema_migrations." + n).ToList();
        var have = Read(c);
        var expected = Expected.GetOrAdd(Math.Min(version, SqliteMigrator.LatestVersion), Build);
        foreach (var (table, columns) in expected.Tables)
        {
            if (!have.TryGetValue(table, out var present)) { missing.Add(table); continue; }
            missing.AddRange(columns.Except(present, StringComparer.OrdinalIgnoreCase).Select(x => table + "." + x));
        }
        if (missing.Count > 0) return missing;
        var enforced = Constraints(c);
        missing.AddRange(expected.Constraints.Where(x => !enforced.ContainsKey(x.Key)).Select(x => x.Key + " [" + x.Value + "]"));
        if (missing.Count == 0 && Rows(c, "PRAGMA foreign_key_check", r => r.GetString(0)) is { Count: > 0 } orphans) missing.Add("foreign_key_check: " + string.Join(",", orphans.Distinct()));
        return missing;
    }

    public static void ValidateRequiredSchema(string file)
    {
        var missing = Missing(file);
        if (missing.Count == 0) return;
        ApplicationFailureLog.Write("SCHEMA_INCOMPLETE", new InvalidOperationException(string.Join(", ", missing)));
        throw new InvalidOperationException(Rejected);
    }

    private static Schema Build(int version)
    {
        using var c = new SqliteConnection("Data Source=:memory:;Pooling=False"); c.Open();
        foreach (var sql in SqliteMigrator.Scripts(version)) { using var q = c.CreateCommand(); q.CommandText = sql; q.ExecuteNonQuery(); }
        return new Schema(Read(c), Constraints(c));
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

    /// <summary>What keeps the data from being duplicated or orphaned: primary keys, unique indexes and constraints, foreign keys. Keyed by
    /// what each one enforces, not by its name or its text; indexes that only make queries faster are not required.</summary>
    private static Dictionary<string, string> Constraints(SqliteConnection c)
    {
        var found = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var table in Rows(c, "SELECT name FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%'", r => r.GetString(0)))
        {
            string key = Rows(c, $"SELECT name FROM pragma_table_info({Quote(table)}) WHERE pk>0 ORDER BY pk", r => r.GetString(0)) is { Count: > 0 } pk ? string.Join(",", pk) : "";
            if (key.Length > 0) found[$"{table}: primary key({key})"] = table;
            foreach (var (name, partial) in Rows(c, $"SELECT name,partial FROM pragma_index_list({Quote(table)}) WHERE \"unique\"=1 AND origin<>'pk'", r => (r.GetString(0), r.GetInt32(1) == 1)))
            {
                var columns = Rows(c, $"SELECT COALESCE(name,'?'),coll FROM pragma_index_xinfo({Quote(name)}) WHERE key=1 ORDER BY seqno",
                    r => r.GetString(0) + (r.GetString(1) == "BINARY" ? "" : " " + r.GetString(1)));
                string where = "";
                if (partial)
                {
                    string sql = Rows(c, $"SELECT sql FROM sqlite_master WHERE type='index' AND name={Quote(name)}", r => r.GetString(0)).FirstOrDefault() ?? "";
                    var m = Regex.Match(sql, @"\)\s*WHERE\s(.+)$", RegexOptions.IgnoreCase | RegexOptions.Singleline);
                    where = " where " + Regex.Replace(m.Groups[1].Value, @"[\s;]+", "");
                }
                found[$"{table}: unique({string.Join(",", columns)}){where}"] = name;
            }
            foreach (var fk in Rows(c, $"SELECT id,\"table\",\"from\",COALESCE(\"to\",''),on_delete FROM pragma_foreign_key_list({Quote(table)}) ORDER BY id,seq",
                r => (Id: r.GetInt32(0), Text: $"{r.GetString(2)}->{r.GetString(1)}.{r.GetString(3)} {r.GetString(4)}")).GroupBy(x => x.Id))
                found[$"{table}: foreign key({string.Join(",", fk.Select(x => x.Text))})"] = table;
        }
        return found;
    }

    private static string Quote(string name) => "'" + name.Replace("'", "''") + "'";
    private static List<T> Rows<T>(SqliteConnection c, string sql, Func<SqliteDataReader, T> read)
    {
        using var q = c.CreateCommand(); q.CommandText = sql;
        using var r = q.ExecuteReader(); var list = new List<T>(); while (r.Read()) list.Add(read(r)); return list;
    }
}
