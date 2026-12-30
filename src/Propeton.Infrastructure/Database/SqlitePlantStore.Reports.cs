using System.Globalization;
using Propeton.Domain;

namespace Propeton.Infrastructure.Database;

public sealed partial class SqlitePlantStore
{
    private static string Iso(DateTimeOffset t) => t.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    public int SaveConsumption(ConsumptionRecord r)
    {
        using var c = OpenConnection(); using var tx = c.BeginTransaction();
        int id = InsertConsumption(c, tx, r, out _); tx.Commit(); return id;
    }

    /// <summary>One transaction: the batch's record with its items, and what the order now stands at. Three different things are kept apart:
    /// production (every batch number has a finished record: COMPLETED), production incomplete although everything is stored
    /// (COMPLETED_PARTIAL: a batch was stopped and not completed) and storage pending (COMPLETED_UNSAVED: a batch has no record at all).
    /// How good the weights are stays on each record. <paramref name="inserted"/> is false for a retry: nothing is counted again.</summary>
    public int SaveBatch(ConsumptionRecord r, out bool inserted)
    {
        using var c = OpenConnection(); using var tx = c.BeginTransaction();
        int id = InsertConsumption(c, tx, r, out inserted);
        if (r.LiveBatchId is { } order)
        {
            using var q = c.CreateCommand(); q.Transaction = tx;
            const string Booked = @"CASE
      WHEN (SELECT COUNT(DISTINCT batch_no) FROM batch_consumption WHERE live_batch_id=$id AND batch_no BETWEEN 1 AND batches_requested AND status LIKE 'COMPLETE%')>=batches_requested THEN 'COMPLETED'
      WHEN (SELECT COUNT(DISTINCT batch_no) FROM batch_consumption WHERE live_batch_id=$id AND batch_no BETWEEN 1 AND batches_requested)>=batches_requested THEN 'COMPLETED_PARTIAL'
      ELSE 'COMPLETED_UNSAVED' END";
            if (r.EndedUtc is not null && r.Status.StartsWith("COMPLETE", StringComparison.Ordinal))
            {
                q.CommandText = $@"UPDATE live_batches SET batches_done=MIN(batches_started, MAX(batches_done, $bn)) WHERE id=$id;
UPDATE live_batches SET status=CASE WHEN batches_done<batches_requested THEN 'BATCH_COMPLETED' ELSE {Booked} END,
    notes='completed '||batches_done||'/'||batches_requested WHERE id=$id AND status<>'OPERATOR_CANCELLED';";
                q.Parameters.AddWithValue("$bn", r.BatchNo);
            }
            else   // a late record of a stopped batch can be the last one missing
                q.CommandText = $"UPDATE live_batches SET status={Booked} WHERE id=$id AND status='COMPLETED_UNSAVED'";
            q.Parameters.AddWithValue("$id", order); q.ExecuteNonQuery();
        }
        tx.Commit(); return id;
    }

    private int InsertConsumption(Microsoft.Data.Sqlite.SqliteConnection c, Microsoft.Data.Sqlite.SqliteTransaction tx, ConsumptionRecord r, out bool inserted)
    {
        inserted = false;
        using (var existing = c.CreateCommand())
        {   // the same run's batch; the start time counts only where one side is of an older version and has no run key
            existing.Transaction = tx;
            existing.CommandText = "SELECT id FROM batch_consumption WHERE (run_key=$k AND batch_no=$bn) OR (($k IS NULL OR run_key IS NULL) AND live_batch_id IS $lb AND batch_no=$bn AND started_at=$s0) LIMIT 1";
            existing.Parameters.AddWithValue("$k", (object?)r.RunKey ?? DBNull.Value); existing.Parameters.AddWithValue("$s0", Iso(r.StartedUtc));
            existing.Parameters.AddWithValue("$lb", (object?)r.LiveBatchId ?? DBNull.Value); existing.Parameters.AddWithValue("$bn", r.BatchNo);
            if (existing.ExecuteScalar() is long existingId) return checked((int)existingId);
        }
        using var q = c.CreateCommand(); q.Transaction = tx;
        q.CommandText = @"INSERT INTO batch_consumption(live_batch_id,batch_no,started_at,ended_at,status,recipe_code,recipe_name,volume_m3_milli,customer,site,truck,driver,order_no,weight_divisor,run_key)
 VALUES($lb,$bn,$s,$e,$st,$rc,$rn,$v,$cu,$si,$tr,$dr,$on,$wd,$rk); SELECT last_insert_rowid();";
        q.Parameters.AddWithValue("$lb", r.LiveBatchId is null ? DBNull.Value : r.LiveBatchId); q.Parameters.AddWithValue("$bn", r.BatchNo);
        q.Parameters.AddWithValue("$s", Iso(r.StartedUtc)); q.Parameters.AddWithValue("$e", r.EndedUtc is null ? DBNull.Value : Iso(r.EndedUtc.Value));
        q.Parameters.AddWithValue("$st", r.Status); q.Parameters.AddWithValue("$rc", r.Recipe); q.Parameters.AddWithValue("$rn", r.Recipe);
        q.Parameters.AddWithValue("$v", (long)Math.Round(r.VolumeM3 * 1000)); q.Parameters.AddWithValue("$cu", r.Customer); q.Parameters.AddWithValue("$si", r.Site);
        q.Parameters.AddWithValue("$tr", r.Truck); q.Parameters.AddWithValue("$dr", r.Driver); q.Parameters.AddWithValue("$on", r.OrderNo); q.Parameters.AddWithValue("$wd", r.WeightDivisor); q.Parameters.AddWithValue("$rk", (object?)r.RunKey ?? DBNull.Value);
        int id = Convert.ToInt32(q.ExecuteScalar(), CultureInfo.InvariantCulture);
        foreach (var it in r.Items)
        {
            using var i = c.CreateCommand(); i.Transaction = tx;
            i.CommandText = "INSERT INTO batch_consumption_items(consumption_id,group_code,material,target_kg,actual_kg) VALUES($c,$g,$m,$t,$a)";
            i.Parameters.AddWithValue("$c", id); i.Parameters.AddWithValue("$g", it.Group); i.Parameters.AddWithValue("$m", it.Material);
            i.Parameters.AddWithValue("$t", it.TargetKg is null ? DBNull.Value : (double)it.TargetKg.Value); i.Parameters.AddWithValue("$a", (double)it.ActualKg); i.ExecuteNonQuery();
        }
        using var a = c.CreateCommand(); a.Transaction = tx;
        a.CommandText = "INSERT INTO audit_events(event_type,entity_type,entity_id,details,created_at) VALUES('BATCH_CONSUMPTION','batch_consumption',$id,$d,$t)";
        a.Parameters.AddWithValue("$id", id); a.Parameters.AddWithValue("$d", r.Status + " batch " + r.BatchNo); inserted = true; a.Parameters.AddWithValue("$t", Iso(DateTimeOffset.UtcNow)); a.ExecuteNonQuery(); return id;
    }

    /// <summary>Records whose start lies in [fromUtc, toUtc).</summary>
    public IReadOnlyList<ConsumptionRecord> LoadConsumption(DateTimeOffset fromUtc, DateTimeOffset toUtc) => Load(fromUtc, toUtc, null);
    public IReadOnlyList<ConsumptionRecord> LoadOrderConsumption(int liveBatchId) => Load(DateTimeOffset.MinValue, DateTimeOffset.MaxValue, liveBatchId);

    private IReadOnlyList<ConsumptionRecord> Load(DateTimeOffset fromUtc, DateTimeOffset toUtc, int? order)
    {
        using var c = OpenConnection(); var list = new List<ConsumptionRecord>();
        using (var q = c.CreateCommand())
        {
            q.CommandText = @"SELECT id,live_batch_id,batch_no,started_at,ended_at,status,COALESCE(recipe_name,''),COALESCE(volume_m3_milli,0),COALESCE(customer,''),COALESCE(site,''),COALESCE(truck,''),COALESCE(driver,''),COALESCE(order_no,''),weight_divisor
 FROM batch_consumption WHERE started_at>=$f AND started_at<$t AND ($o IS NULL OR live_batch_id=$o) ORDER BY started_at";
            q.Parameters.AddWithValue("$f", Iso(fromUtc)); q.Parameters.AddWithValue("$t", Iso(toUtc)); q.Parameters.AddWithValue("$o", (object?)order ?? DBNull.Value);
            using var r = q.ExecuteReader();
            while (r.Read()) list.Add(new ConsumptionRecord(r.GetInt32(0), r.IsDBNull(1) ? null : r.GetInt32(1), r.GetInt32(2), DateTimeOffset.Parse(r.GetString(3), CultureInfo.InvariantCulture),
                r.IsDBNull(4) ? null : DateTimeOffset.Parse(r.GetString(4), CultureInfo.InvariantCulture), r.GetString(5), r.GetString(6), r.GetInt64(7) / 1000m, r.GetString(8), r.GetString(9), r.GetString(10), r.GetString(11), r.GetString(12), r.GetInt32(13), new List<ConsumptionItem>()));
        }
        // All items of the range in ONE query (it was one query per batch, growing with the history).
        var byId = new Dictionary<int, List<ConsumptionItem>>();
        using (var q = c.CreateCommand())
        {
            q.CommandText = @"SELECT i.consumption_id,i.group_code,i.material,i.target_kg,i.actual_kg FROM batch_consumption b
 JOIN batch_consumption_items i ON i.consumption_id=b.id WHERE b.started_at>=$f AND b.started_at<$t AND ($o IS NULL OR b.live_batch_id=$o) ORDER BY i.consumption_id,i.id";
            q.Parameters.AddWithValue("$f", Iso(fromUtc)); q.Parameters.AddWithValue("$t", Iso(toUtc)); q.Parameters.AddWithValue("$o", (object?)order ?? DBNull.Value);
            using var r = q.ExecuteReader();
            while (r.Read())
            {
                if (!byId.TryGetValue(r.GetInt32(0), out var l)) byId[r.GetInt32(0)] = l = new();
                l.Add(new ConsumptionItem(r.GetString(1), r.GetString(2), r.IsDBNull(3) ? null : (decimal)r.GetDouble(3), (decimal)r.GetDouble(4)));
            }
        }
        for (int k = 0; k < list.Count; k++) list[k] = list[k] with { Items = byId.TryGetValue(list[k].DbId, out var it) ? it : new List<ConsumptionItem>() };
        return list;
    }
}
