using System.Globalization;
using System.Reflection;
using Microsoft.Data.Sqlite;
using Propeton.Domain;
using Propeton.Infrastructure.Plc;

namespace Propeton.Infrastructure.Database;

public sealed partial class SqlitePlantStore
{
    private readonly string _dbPath;
    public string FilePath => _dbPath;
    public SqlitePlantStore(string dbPath) => _dbPath = dbPath;
    internal SqliteConnection OpenConnection()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_dbPath))!);
        var builder = new SqliteConnectionStringBuilder { DataSource = _dbPath, Mode = SqliteOpenMode.ReadWriteCreate };
        var c = new SqliteConnection(builder.ConnectionString);
        c.Open();
        using var pragma = c.CreateCommand();
        pragma.CommandText = "PRAGMA foreign_keys = ON; PRAGMA busy_timeout = 5000; PRAGMA journal_mode = WAL;";
        pragma.ExecuteNonQuery();
        return c;
    }
    public MigrationResult Initialize()
    {
        using var c = OpenConnection();
        var migrated = SqliteMigrator.Migrate(c, _dbPath); EnsureIntegrity(); SeedMaintenancePlans(); return migrated;
    }
    public int SchemaVersion()
    {
        using var c = OpenConnection(); using var q = c.CreateCommand();
        q.CommandText = "SELECT COALESCE(MAX(version),0) FROM schema_migrations";
        return Convert.ToInt32(q.ExecuteScalar(), CultureInfo.InvariantCulture);
    }
    public void VerifyIntegrity() { using var c = OpenConnection(); SqliteMigrator.VerifyIntegrity(c); }
    /// <summary>Online backup (SQLite backup API); safe while the database is open in WAL mode.</summary>
    public string Backup(string targetFile)
    {
        using var c = OpenConnection();
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(targetFile))!);
        using var dest = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = targetFile, Mode = SqliteOpenMode.ReadWriteCreate, Pooling = false }.ConnectionString);
        dest.Open();
        c.BackupDatabase(dest);
        using var chk = dest.CreateCommand(); chk.CommandText = "PRAGMA integrity_check";
        if (Convert.ToString(chk.ExecuteScalar(), CultureInfo.InvariantCulture) != "ok") throw new InvalidOperationException("Backup failed integrity_check");
        return targetFile;
    }
    /// <summary>Idempotent upsert of the tag catalog. Every row is stored READ_ONLY / CANDIDATE (DB triggers forbid anything else).</summary>
    public int ImportTagCatalog(TagCatalog catalog, string sourceTable)
    {
        using var c = OpenConnection(); using var tx = c.BeginTransaction();
        using var q = c.CreateCommand(); q.Transaction = tx;
        q.CommandText = @"INSERT INTO plc_tags(controller_id,source_table,source_record_id,nickname,legacy_address,memory_area,data_type,access_policy,verification_status,evidence_file,area,word_address,bit_index,comment,scope,evidence_level,direction)
VALUES(1,$st,$sid,$n,$la,$area,$dt,'READ_ONLY','CANDIDATE',$ev,$area,$w,$b,$c,$sc,$el,$d)
ON CONFLICT(source_table,source_record_id) DO UPDATE SET nickname=excluded.nickname,legacy_address=excluded.legacy_address,memory_area=excluded.memory_area,data_type=excluded.data_type,evidence_file=excluded.evidence_file,area=excluded.area,word_address=excluded.word_address,bit_index=excluded.bit_index,comment=excluded.comment,scope=excluded.scope,evidence_level=excluded.evidence_level,direction=excluded.direction,updated_at=CURRENT_TIMESTAMP";
        foreach (var name in new[]{"$st","$sid","$n","$la","$area","$dt","$ev","$w","$b","$c","$sc","$el","$d"}) q.Parameters.Add(new SqliteParameter(name, null));
        int n = 0;
        foreach (var t in catalog.Tags)
        {
            q.Parameters["$st"].Value = sourceTable; q.Parameters["$sid"].Value = t.Name; q.Parameters["$n"].Value = t.Name;
            q.Parameters["$la"].Value = (object?)t.LegacyReference ?? DBNull.Value;
            q.Parameters["$area"].Value = t.Address.Area.ToString().ToUpperInvariant(); q.Parameters["$dt"].Value = t.DataType;
            q.Parameters["$ev"].Value = sourceTable; q.Parameters["$w"].Value = t.Address.Word;
            q.Parameters["$b"].Value = t.Address.IsBit ? t.Address.Bit : DBNull.Value;
            q.Parameters["$c"].Value = t.Comment; q.Parameters["$sc"].Value = t.Scope;
            q.Parameters["$el"].Value = t.Evidence.ToString(); q.Parameters["$d"].Value = t.Direction.ToString();
            q.ExecuteNonQuery(); n++;
        }
        tx.Commit(); return n;
    }
    public IReadOnlyList<(string Name, string Address, string Type, string Evidence, string Comment)> SearchTags(string? text, int limit = 500)
    {
        using var c = OpenConnection(); using var q = c.CreateCommand();
        q.CommandText = "SELECT nickname,area,word_address,bit_index,data_type,evidence_level,COALESCE(comment,'') FROM plc_tags WHERE ($t IS NULL OR nickname LIKE $p OR comment LIKE $p) ORDER BY nickname LIMIT $l";
        q.Parameters.AddWithValue("$t", string.IsNullOrWhiteSpace(text) ? DBNull.Value : text);
        q.Parameters.AddWithValue("$p", "%" + (text ?? "").Replace("%", "").Replace("_", "") + "%");
        q.Parameters.AddWithValue("$l", Math.Clamp(limit, 1, 5000));
        using var r = q.ExecuteReader(); var list = new List<(string, string, string, string, string)>();
        while (r.Read())
        {
            var addr = new PlcAddress(Enum.Parse<PlcArea>(r.GetString(1), true), r.GetInt32(2), r.IsDBNull(3) ? -1 : r.GetInt32(3));
            list.Add((r.GetString(0), addr.ToString(), r.GetString(4), r.GetString(5), r.GetString(6)));
        }
        return list;
    }
    public void RecordBatchTransition(int? batchId, BatchTransition t, string source, string quality)
    {
        if (source is not ("SIMULATOR" or "PLC_OBSERVED")) throw new ArgumentException("Unknown source", nameof(source));
        using var c = OpenConnection(); using var q = c.CreateCommand();
        q.CommandText = "INSERT INTO batch_state_events(batch_id,observed_at,from_state,to_state,reason,source,quality) VALUES($b,$t,$f,$to,$r,$s,$q)";
        q.Parameters.AddWithValue("$b", batchId.HasValue ? batchId.Value : DBNull.Value);
        q.Parameters.AddWithValue("$t", t.AtUtc.ToString("O", CultureInfo.InvariantCulture));
        q.Parameters.AddWithValue("$f", t.From.ToString()); q.Parameters.AddWithValue("$to", t.To.ToString());
        q.Parameters.AddWithValue("$r", t.Reason); q.Parameters.AddWithValue("$s", source); q.Parameters.AddWithValue("$q", quality);
        q.ExecuteNonQuery();
    }
    public IReadOnlyList<BatchTransition> GetBatchTransitions(int? batchId = null, int limit = 200)
    {
        using var c = OpenConnection(); using var q = c.CreateCommand();
        q.CommandText = "SELECT observed_at,from_state,to_state,reason FROM batch_state_events WHERE ($b IS NULL OR batch_id=$b) ORDER BY id DESC LIMIT $l";
        q.Parameters.AddWithValue("$b", batchId.HasValue ? batchId.Value : DBNull.Value); q.Parameters.AddWithValue("$l", Math.Clamp(limit, 1, 1000));
        using var r = q.ExecuteReader(); var x = new List<BatchTransition>();
        while (r.Read()) x.Add(new BatchTransition(DateTimeOffset.Parse(r.GetString(0), CultureInfo.InvariantCulture), Enum.Parse<BatchState>(r.GetString(1)), Enum.Parse<BatchState>(r.GetString(2)), r.GetString(3)));
        return x;
    }
    public IReadOnlyList<Recipe> GetRecipes()
    {
        using var c = OpenConnection(); using var q = c.CreateCommand();
        q.CommandText = "SELECT id,code,name,aggregates_kg_m3,cement_kg_m3,water_kg_m3,additive_g_m3,is_demo FROM recipes ORDER BY id";
        using var r = q.ExecuteReader(); var x = new List<Recipe>();
        while(r.Read()) x.Add(new Recipe(r.GetInt32(0),r.GetString(1),r.GetString(2),r.GetInt32(3),r.GetInt32(4),r.GetInt32(5),r.GetInt32(6),r.GetInt32(7)==1));
        return x;
    }
    public int AddRecipe(string code,string name,int agg,int cement,int water,int additive)
    {
        if (string.IsNullOrWhiteSpace(code) || string.IsNullOrWhiteSpace(name) || agg<0 || cement<0 || water<0 || additive<0)
            throw new ArgumentException("Invalid recipe");
        using var c = OpenConnection(); using var q = c.CreateCommand();
        q.CommandText = "INSERT INTO recipes(code,name,aggregates_kg_m3,cement_kg_m3,water_kg_m3,additive_g_m3,is_demo,created_at) VALUES($c,$n,$a,$ce,$w,$ad,1,$t); SELECT last_insert_rowid();";
        q.Parameters.AddWithValue("$c",code.Trim()); q.Parameters.AddWithValue("$n",name.Trim());
        q.Parameters.AddWithValue("$a",agg);q.Parameters.AddWithValue("$ce",cement);
        q.Parameters.AddWithValue("$w",water);q.Parameters.AddWithValue("$ad",additive);
        q.Parameters.AddWithValue("$t",DateTimeOffset.UtcNow.ToString("O",CultureInfo.InvariantCulture));
        return Convert.ToInt32(q.ExecuteScalar(),CultureInfo.InvariantCulture);
    }
    public IReadOnlyList<Batch> GetBatches()
    {
        using var c=OpenConnection(); using var q=c.CreateCommand();
        q.CommandText = "SELECT id,number,recipe_code,quantity_m3_milli,status,created_at,is_demo FROM production_batches ORDER BY id DESC LIMIT 100";
        using var r=q.ExecuteReader();var x=new List<Batch>();
        while(r.Read())x.Add(new Batch(r.GetInt32(0),r.GetString(1),r.GetString(2),r.GetInt32(3),r.GetString(4),DateTimeOffset.Parse(r.GetString(5),CultureInfo.InvariantCulture),r.GetInt32(6)==1));
        return x;
    }
    public int Count(string table)
    {
        if (table is not ("recipes" or "production_batches" or "plc_tags" or "audit_events" or "batch_state_events" or "app_settings" or "settings_audit" or "notifications" or "recipe_forms" or "master_records" or "equipment_diagnostic_runs" or "command_attempts" or "equipment_test_runs" or "live_batches" or "connection_events"))throw new ArgumentException("Table not allowlisted");
        using var c=OpenConnection();using var q=c.CreateCommand();q.CommandText="SELECT COUNT(*) FROM "+table;
        return Convert.ToInt32(q.ExecuteScalar(),CultureInfo.InvariantCulture);
    }
}
