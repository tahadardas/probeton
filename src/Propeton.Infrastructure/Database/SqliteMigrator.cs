using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Propeton.Infrastructure.Database;

public sealed record MigrationResult(IReadOnlyList<int> Applied, int CurrentVersion, string? BackupFile);

/// <summary>
/// Forward-only numbered migrations. Rollback policy: a verified backup is taken before the first pending migration
/// when the database already has data; recovery means restoring that backup. Every migration runs in one transaction.
/// </summary>
public static class SqliteMigrator
{
    private static readonly (int Version, string Resource)[] Migrations =
    {
        (1, "Propeton.Infrastructure.Database.schema.sql"),
        (2, "Propeton.Infrastructure.Database.Migrations.002_tag_catalog_columns.sql"),
        (3, "Propeton.Infrastructure.Database.Migrations.003_batch_state_events.sql"),
        (4, "Propeton.Infrastructure.Database.Migrations.004_settings_notifications.sql"),
        (5, "Propeton.Infrastructure.Database.Migrations.005_recipe_forms_silo_selection.sql"),
        (6, "Propeton.Infrastructure.Database.Migrations.006_master_records.sql"),
        (7, "Propeton.Infrastructure.Database.Migrations.007_equipment_diagnostics.sql"),
        (8, "Propeton.Infrastructure.Database.Migrations.008_command_audit_equipment_tests.sql"),
        (9, "Propeton.Infrastructure.Database.Migrations.009_live_control.sql"),
        (10, "Propeton.Infrastructure.Database.Migrations.010_orders_cleanup.sql"),
        (11, "Propeton.Infrastructure.Database.Migrations.011_order_extra_fields.sql"),
        (12, "Propeton.Infrastructure.Database.Migrations.012_batch_consumption.sql"),
        (13, "Propeton.Infrastructure.Database.Migrations.013_live_batch_counters.sql"),
        (14, "Propeton.Infrastructure.Database.Migrations.014_consumption_segments.sql"),
        (15, "Propeton.Infrastructure.Database.Migrations.015_recipe_yield.sql"),
        (16, "Propeton.Infrastructure.Database.Migrations.016_users.sql"),
        (17, "Propeton.Infrastructure.Database.Migrations.017_cement_stock.sql"),
        (18, "Propeton.Infrastructure.Database.Migrations.018_maintenance.sql"),
        (19, "Propeton.Infrastructure.Database.Migrations.019_compensations.sql"),
        (20, "Propeton.Infrastructure.Database.Migrations.020_compensation_identity.sql"),
        (21, "Propeton.Infrastructure.Database.Migrations.021_run_identity_review.sql"),
    };

    public static int LatestVersion => Migrations[^1].Version;

    /// <summary>The scripts that build a database of the given version, in order.</summary>
    internal static IEnumerable<string> Scripts(int version) => Migrations.Where(m => m.Version <= version).Select(m =>
    {
        using var stream = typeof(SqliteMigrator).Assembly.GetManifestResourceStream(m.Resource)
            ?? throw new InvalidOperationException("Missing migration resource " + m.Resource);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    });

    public static MigrationResult Migrate(SqliteConnection c, string dbFilePath)
    {
        Exec(c, "CREATE TABLE IF NOT EXISTS schema_migrations(version INTEGER PRIMARY KEY, applied_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP);");
        var done = new HashSet<int>();
        using (var q = c.CreateCommand())
        {
            q.CommandText = "SELECT version FROM schema_migrations";
            using var r = q.ExecuteReader();
            while (r.Read()) done.Add(r.GetInt32(0));
        }
        var pending = Migrations.Where(m => !done.Contains(m.Version)).ToList();
        var applied = new List<int>();
        string? backup = null;
        if (pending.Count > 0 && HasUserTables(c) && File.Exists(dbFilePath))
        {
            backup = dbFilePath + $".pre-v{pending[0].Version}.bak";
            using var dest = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = backup, Mode = SqliteOpenMode.ReadWriteCreate }.ConnectionString);
            dest.Open();
            c.BackupDatabase(dest);
        }
        foreach (var (version, resource) in pending)
        {
            using var stream = typeof(SqliteMigrator).Assembly.GetManifestResourceStream(resource)
                ?? throw new InvalidOperationException("Missing migration resource " + resource);
            using var reader = new StreamReader(stream);
            string sql = reader.ReadToEnd();
            using var tx = c.BeginTransaction();
            using (var cmd = c.CreateCommand()) { cmd.Transaction = tx; cmd.CommandText = sql; cmd.ExecuteNonQuery(); }
            using (var ins = c.CreateCommand())
            {
                ins.Transaction = tx;
                ins.CommandText = "INSERT OR IGNORE INTO schema_migrations(version) VALUES($v)";
                ins.Parameters.AddWithValue("$v", version);
                ins.ExecuteNonQuery();
            }
            tx.Commit();
            applied.Add(version);
        }
        VerifyIntegrity(c);
        return new MigrationResult(applied, Migrations[^1].Version, backup);
    }

    public static void VerifyIntegrity(SqliteConnection c)
    {
        using (var q = c.CreateCommand())
        {
            q.CommandText = "PRAGMA integrity_check";
            var res = Convert.ToString(q.ExecuteScalar(), CultureInfo.InvariantCulture);
            if (res != "ok") throw new InvalidOperationException("SQLite integrity_check failed: " + res);
        }
        using var fk = c.CreateCommand();
        fk.CommandText = "PRAGMA foreign_key_check";
        using var r = fk.ExecuteReader();
        if (r.Read()) throw new InvalidOperationException("SQLite foreign_key_check reported violations");
    }

    private static bool HasUserTables(SqliteConnection c)
    {
        using var q = c.CreateCommand();
        q.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name NOT IN ('schema_migrations') AND name NOT LIKE 'sqlite_%'";
        return Convert.ToInt32(q.ExecuteScalar(), CultureInfo.InvariantCulture) > 0;
    }

    private static void Exec(SqliteConnection c, string sql)
    {
        using var cmd = c.CreateCommand(); cmd.CommandText = sql; cmd.ExecuteNonQuery();
    }
}
