using System.Globalization;
using System.Text.Json;
using Propeton.Domain;

namespace Propeton.Infrastructure.Database;

public sealed partial class SqlitePlantStore
{
    private bool IsControllerAuthorizedCore()
    {
        using var c = OpenConnection(); using var q = c.CreateCommand();
        q.CommandText = "SELECT COUNT(*) FROM controllers WHERE commissioning_status='COMMISSIONED'";
        return Convert.ToInt32(q.ExecuteScalar(), CultureInfo.InvariantCulture) > 0;
    }

    /// <summary>The site engineer takes responsibility for live control. Recorded with name, program hash and reference; revocable.</summary>
    private void AuthorizeControllerCore(Microsoft.Data.Sqlite.SqliteConnection c, Microsoft.Data.Sqlite.SqliteTransaction tx, string engineer, string programSha256, string reference)
    {
        if (string.IsNullOrWhiteSpace(engineer)) throw new ArgumentException("engineer name required", nameof(engineer));
        using var u = c.CreateCommand(); u.Transaction = tx;
        u.CommandText = "UPDATE controllers SET commissioning_status='COMMISSIONED', ladder_checksum=NULLIF($sha,'') WHERE id=1";
        u.Parameters.AddWithValue("$sha", programSha256 ?? "");
        if (u.ExecuteNonQuery() != 1) throw new InvalidOperationException("controller row 1 missing");
        InsertConnectionEvent(c, tx, "ENGINEER_AUTHORIZED_LIVE_CONTROL", JsonSerializer.Serialize(new { engineer, programSha256, reference }));
    }

    private void RevokeControllerAuthorizationCore(Microsoft.Data.Sqlite.SqliteConnection c, Microsoft.Data.Sqlite.SqliteTransaction tx, string engineer)
    {
        using var u = c.CreateCommand(); u.Transaction = tx;
        u.CommandText = "UPDATE controllers SET commissioning_status='UNVERIFIED' WHERE id=1"; u.ExecuteNonQuery();
        InsertConnectionEvent(c, tx, "ENGINEER_REVOKED_LIVE_CONTROL", JsonSerializer.Serialize(new { engineer }));
    }

    public void RecordConnectionEvent(string kind, string diagnostics)
    {
        using var c = OpenConnection(); using var tx = c.BeginTransaction();
        InsertConnectionEvent(c, tx, kind, diagnostics); tx.Commit();
    }

    private static void InsertConnectionEvent(Microsoft.Data.Sqlite.SqliteConnection c, Microsoft.Data.Sqlite.SqliteTransaction tx, string kind, string diag)
    {
        using var q = c.CreateCommand(); q.Transaction = tx;
        q.CommandText = "INSERT INTO connection_events(controller_id,event_time,event_kind,diagnostics) VALUES(1,$t,$k,$d)";
        q.Parameters.AddWithValue("$t", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture)); q.Parameters.AddWithValue("$k", kind); q.Parameters.AddWithValue("$d", diag);
        q.ExecuteNonQuery();
    }

    public int CreateLiveBatch(RecipeForm r, int batches, string engineer, ProductionOrder? order = null, decimal batchVolumeM3 = 0)
    {
        if (batches is < 1 or > 100) throw new ArgumentOutOfRangeException(nameof(batches));
        using var c = OpenConnection(); using var q = c.CreateCommand();
        q.CommandText = @"INSERT INTO live_batches(number,recipe_form_code,recipe_name,recipe_snapshot,batches_requested,engineer,status,created_at,quantity_m3_milli,batch_volume_m3_milli,customer,site,truck,driver,service1,service2,extra_water_kg,order_no)
 VALUES($n,$c,$name,$snap,$b,$e,'START_PENDING',$t,$qm,$bv,$cu,$si,$tr,$dr,$s1,$s2,$ew,$on); SELECT last_insert_rowid();";
        q.Parameters.AddWithValue("$n", "LIVE-" + DateTimeOffset.UtcNow.ToString("yyyyMMddHHmmssfff", CultureInfo.InvariantCulture));
        q.Parameters.AddWithValue("$c", r.Code); q.Parameters.AddWithValue("$name", r.Name);
        q.Parameters.AddWithValue("$snap", JsonSerializer.Serialize(r)); q.Parameters.AddWithValue("$b", batches); q.Parameters.AddWithValue("$e", engineer);
        q.Parameters.AddWithValue("$t", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        q.Parameters.AddWithValue("$qm", order is null ? DBNull.Value : (object)(long)Math.Round(order.QuantityM3 * 1000));
        q.Parameters.AddWithValue("$bv", batchVolumeM3 <= 0 ? DBNull.Value : (object)(long)Math.Round(batchVolumeM3 * 1000));
        q.Parameters.AddWithValue("$cu", (object?)order?.Customer ?? DBNull.Value); q.Parameters.AddWithValue("$si", (object?)order?.Site ?? DBNull.Value);
        q.Parameters.AddWithValue("$s1", (object?)order?.Service1 ?? DBNull.Value); q.Parameters.AddWithValue("$s2", (object?)order?.Service2 ?? DBNull.Value); q.Parameters.AddWithValue("$ew", order is null ? DBNull.Value : (object)(double)order.ExtraWaterKg); q.Parameters.AddWithValue("$on", (object?)order?.OrderNo ?? DBNull.Value);
        q.Parameters.AddWithValue("$tr", (object?)order?.Truck ?? DBNull.Value); q.Parameters.AddWithValue("$dr", (object?)order?.Driver ?? DBNull.Value);
        return Convert.ToInt32(q.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    public void SetLiveBatchesStarted(int id, int started)
    {
        using var c = OpenConnection(); using var q = c.CreateCommand();
        q.CommandText = "UPDATE live_batches SET batches_started=$v WHERE id=$id"; q.Parameters.AddWithValue("$v", started); q.Parameters.AddWithValue("$id", id);
        if (q.ExecuteNonQuery() != 1) throw new InvalidOperationException("live batch not found: " + id);
    }

    /// <summary>The last record that could not be saved is in: a fully produced order is now also fully booked.</summary>
    public void CompleteSavedLiveBatch(int id)
    {
        using var c = OpenConnection(); using var q = c.CreateCommand();
        q.CommandText = "UPDATE live_batches SET status='COMPLETED' WHERE id=$id AND status='COMPLETED_UNSAVED'"; q.Parameters.AddWithValue("$id", id);
        q.ExecuteNonQuery();
    }

    public void SetLiveBatchesDone(int id, int done)
    {
        using var c = OpenConnection(); using var q = c.CreateCommand();
        q.CommandText = "UPDATE live_batches SET batches_done=$v WHERE id=$id"; q.Parameters.AddWithValue("$v", done); q.Parameters.AddWithValue("$id", id);
        if (q.ExecuteNonQuery() != 1) throw new InvalidOperationException("live batch not found: " + id);
    }

    public sealed record LiveBatchRow(string Number, string Created, string Recipe, string QuantityM3, int Batches, int Started, int Done, string Customer, string Site, string Truck, string Driver, string Status, string OrderNo, string Service1, string Service2);
    public IReadOnlyList<LiveBatchRow> GetLiveBatches()
    {
        using var c = OpenConnection(); using var q = c.CreateCommand();
        q.CommandText = "SELECT number,created_at,recipe_form_code||' '||COALESCE(recipe_name,''),COALESCE(quantity_m3_milli,0),batches_requested,batches_started,batches_done,COALESCE(customer,''),COALESCE(site,''),COALESCE(truck,''),COALESCE(driver,''),status,COALESCE(order_no,''),COALESCE(service1,''),COALESCE(service2,'') FROM live_batches ORDER BY id DESC LIMIT 200";
        using var r = q.ExecuteReader(); var l = new List<LiveBatchRow>();
        while (r.Read()) l.Add(new(r.GetString(0), r.GetString(1), r.GetString(2), (r.GetInt64(3) / 1000m).ToString("0.###", CultureInfo.InvariantCulture), r.GetInt32(4), r.GetInt32(5), r.GetInt32(6), r.GetString(7), r.GetString(8), r.GetString(9), r.GetString(10), r.GetString(11), r.GetString(12), r.GetString(13), r.GetString(14)));
        return l;
    }

    public void UpdateLiveBatch(int id, string status, string? correlationId, string? startOutcome, string? notes)
    {
        using var c = OpenConnection(); using var q = c.CreateCommand();
        q.CommandText = "UPDATE live_batches SET status=$s, start_correlation_id=COALESCE($c,start_correlation_id), start_outcome=COALESCE($o,start_outcome), notes=COALESCE($n,notes) WHERE id=$id";
        q.Parameters.AddWithValue("$s", status); q.Parameters.AddWithValue("$c", (object?)correlationId ?? DBNull.Value);
        q.Parameters.AddWithValue("$o", (object?)startOutcome ?? DBNull.Value); q.Parameters.AddWithValue("$n", (object?)notes ?? DBNull.Value); q.Parameters.AddWithValue("$id", id);
        q.ExecuteNonQuery();
    }
}
