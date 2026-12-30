using System.Globalization;
using Propeton.Domain;

namespace Propeton.Infrastructure.Database;

public sealed partial class SqlitePlantStore
{
    private static string Iso(DateTimeOffset t) => t.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    public int SaveConsumption(ConsumptionRecord r) => SaveConsumption(r, out _);
    public int SaveConsumption(ConsumptionRecord r, out SaveOutcome outcome)
    {
        using var c = OpenConnection(); using var tx = c.BeginTransaction();
        int id = InsertConsumption(c, tx, r, out outcome); tx.Commit(); return id;
    }

    /// <summary>One transaction: the batch's record with its items, and what the order now stands at. Three different things are kept apart:
    /// production (every batch number has a finished record: COMPLETED), production incomplete although everything is stored
    /// (COMPLETED_PARTIAL: a batch was stopped and not completed) and storage pending (COMPLETED_UNSAVED: a batch has no record at all).
    /// How good the weights are stays on each record. <paramref name="inserted"/> is false for a retry: nothing is counted again.</summary>
    public int SaveBatch(ConsumptionRecord r, out bool inserted)
    {
        int id = StoreBatch(r, out SaveOutcome outcome); inserted = outcome == SaveOutcome.Inserted; return id;
    }
    public int StoreBatch(ConsumptionRecord r, out SaveOutcome outcome)
    {
        using var c = OpenConnection(); using var tx = c.BeginTransaction();
        int id = InsertConsumption(c, tx, r, out outcome);
        if (r.LiveBatchId is { } order)
        {
            using var q = c.CreateCommand(); q.Transaction = tx;
            // batches_done stays the operational progress (the highest batch number finished: the sequence depends on it).
            // What was really made is counted from the records: a batch number with a finished record, once however many records it has.
            const string Made = "(SELECT COUNT(DISTINCT batch_no) FROM batch_consumption WHERE live_batch_id=$id AND batch_no BETWEEN 1 AND batches_requested AND status LIKE 'COMPLETE%')";
            const string Recorded = "(SELECT COUNT(DISTINCT batch_no) FROM batch_consumption WHERE live_batch_id=$id AND batch_no BETWEEN 1 AND batches_requested)";
            const string Booked = "CASE WHEN " + Made + ">=batches_requested THEN 'COMPLETED' WHEN " + Recorded + ">=batches_requested THEN 'COMPLETED_PARTIAL' ELSE 'COMPLETED_UNSAVED' END";
            const string Notes = "'completed '||" + Made + "||'/'||batches_requested"
                + "||CASE WHEN " + Recorded + ">" + Made + " THEN '; stopped '||(" + Recorded + "-" + Made + ") ELSE '' END"
                + "||CASE WHEN batches_done>" + Recorded + " THEN '; unrecorded '||(batches_done-" + Recorded + ") ELSE '' END";
            bool finished = r.EndedUtc is not null && r.Status.StartsWith("COMPLETE", StringComparison.Ordinal);
            if (finished)
            {
                q.CommandText = $@"UPDATE live_batches SET batches_done=MIN(batches_started, MAX(batches_done, $bn)) WHERE id=$id;
UPDATE live_batches SET status=CASE WHEN batches_done<batches_requested THEN 'BATCH_COMPLETED' ELSE {Booked} END,
    notes={Notes} WHERE id=$id AND status<>'OPERATOR_CANCELLED';";
                q.Parameters.AddWithValue("$bn", r.BatchNo);
            }
            else   // a late record of a stopped batch can be the last one missing
                q.CommandText = $"UPDATE live_batches SET status={Booked}, notes={Notes} WHERE id=$id AND status='COMPLETED_UNSAVED'";
            q.Parameters.AddWithValue("$id", order); q.ExecuteNonQuery();
        }
        tx.Commit(); return id;
    }

    /// <summary>One record per run and batch. A second one with the same identity is a retry (nothing changes), the same batch read further or
    /// finished (the stored record is updated and what it said is kept in the audit), an older partial view (ignored) or a contradiction
    /// (the stored record stays, the other is kept in the audit for review). Weights are never added twice and never replaced without a trace.</summary>
    private int InsertConsumption(Microsoft.Data.Sqlite.SqliteConnection c, Microsoft.Data.Sqlite.SqliteTransaction tx, ConsumptionRecord r, out SaveOutcome outcome)
    {
        long? found = null;
        using (var existing = c.CreateCommand())
        {   // the same run's batch; the start time counts only where one side is of an older version and has no run key
            existing.Transaction = tx;
            existing.CommandText = "SELECT id FROM batch_consumption WHERE (run_key=$k AND batch_no=$bn) OR (($k IS NULL OR run_key IS NULL) AND live_batch_id IS $lb AND batch_no=$bn AND started_at=$s0) LIMIT 1";
            existing.Parameters.AddWithValue("$k", (object?)r.RunKey ?? DBNull.Value); existing.Parameters.AddWithValue("$s0", Iso(r.StartedUtc));
            existing.Parameters.AddWithValue("$lb", (object?)r.LiveBatchId ?? DBNull.Value); existing.Parameters.AddWithValue("$bn", r.BatchNo);
            if (existing.ExecuteScalar() is long x) found = x;
        }
        if (found is { } oldId) return Reconcile(c, tx, checked((int)oldId), r, out outcome);
        outcome = SaveOutcome.Inserted;
        using var q = c.CreateCommand(); q.Transaction = tx;
        q.CommandText = @"INSERT INTO batch_consumption(live_batch_id,batch_no,started_at,ended_at,status,recipe_code,recipe_name,volume_m3_milli,customer,site,truck,driver,order_no,weight_divisor,run_key)
 VALUES($lb,$bn,$s,$e,$st,$rc,$rn,$v,$cu,$si,$tr,$dr,$on,$wd,$rk); SELECT last_insert_rowid();";
        q.Parameters.AddWithValue("$lb", r.LiveBatchId is null ? DBNull.Value : r.LiveBatchId); q.Parameters.AddWithValue("$bn", r.BatchNo);
        q.Parameters.AddWithValue("$s", Iso(r.StartedUtc)); q.Parameters.AddWithValue("$e", r.EndedUtc is null ? DBNull.Value : Iso(r.EndedUtc.Value));
        q.Parameters.AddWithValue("$st", r.Status); q.Parameters.AddWithValue("$rc", r.Recipe); q.Parameters.AddWithValue("$rn", r.Recipe);
        q.Parameters.AddWithValue("$v", (long)Math.Round(r.VolumeM3 * 1000)); q.Parameters.AddWithValue("$cu", r.Customer); q.Parameters.AddWithValue("$si", r.Site);
        q.Parameters.AddWithValue("$tr", r.Truck); q.Parameters.AddWithValue("$dr", r.Driver); q.Parameters.AddWithValue("$on", r.OrderNo); q.Parameters.AddWithValue("$wd", r.WeightDivisor); q.Parameters.AddWithValue("$rk", (object?)r.RunKey ?? DBNull.Value);
        int id = Convert.ToInt32(q.ExecuteScalar(), CultureInfo.InvariantCulture);
        InsertItems(c, tx, id, r.Items);
        Audit(c, tx, "BATCH_CONSUMPTION", id, r.Status + " batch " + r.BatchNo);
        return id;
    }

    private static void InsertItems(Microsoft.Data.Sqlite.SqliteConnection c, Microsoft.Data.Sqlite.SqliteTransaction tx, int id, IReadOnlyList<ConsumptionItem> items)
    {
        foreach (var it in items)
        {
            using var i = c.CreateCommand(); i.Transaction = tx;
            i.CommandText = "INSERT INTO batch_consumption_items(consumption_id,group_code,material,target_kg,actual_kg) VALUES($c,$g,$m,$t,$a)";
            i.Parameters.AddWithValue("$c", id); i.Parameters.AddWithValue("$g", it.Group); i.Parameters.AddWithValue("$m", it.Material);
            i.Parameters.AddWithValue("$t", it.TargetKg is null ? DBNull.Value : (double)it.TargetKg.Value); i.Parameters.AddWithValue("$a", (double)it.ActualKg); i.ExecuteNonQuery();
        }
    }
    private static void Audit(Microsoft.Data.Sqlite.SqliteConnection c, Microsoft.Data.Sqlite.SqliteTransaction tx, string type, int id, string details)
    {
        using var a = c.CreateCommand(); a.Transaction = tx;
        a.CommandText = "INSERT INTO audit_events(event_type,entity_type,entity_id,details,created_at) VALUES($e,'batch_consumption',$id,$d,$t)";
        a.Parameters.AddWithValue("$e", type); a.Parameters.AddWithValue("$id", id); a.Parameters.AddWithValue("$d", details);
        a.Parameters.AddWithValue("$t", Iso(DateTimeOffset.UtcNow)); a.ExecuteNonQuery();
    }

    private int Reconcile(Microsoft.Data.Sqlite.SqliteConnection c, Microsoft.Data.Sqlite.SqliteTransaction tx, int id, ConsumptionRecord r, out SaveOutcome outcome)
    {
        string status, oldRecipe; long? oldOrder; long oldMilli; string? oldRun; var old = new List<ConsumptionItem>();
        using (var q = c.CreateCommand())
        {
            q.Transaction = tx; q.CommandText = "SELECT status,COALESCE(volume_m3_milli,0),live_batch_id,COALESCE(recipe_name,''),run_key FROM batch_consumption WHERE id=$i"; q.Parameters.AddWithValue("$i", id);
            using var rd = q.ExecuteReader(); rd.Read();
            status = rd.GetString(0); oldMilli = rd.GetInt64(1); oldOrder = rd.IsDBNull(2) ? null : rd.GetInt64(2); oldRecipe = rd.GetString(3); oldRun = rd.IsDBNull(4) ? null : rd.GetString(4);
        }
        using (var q = c.CreateCommand())
        {
            q.Transaction = tx; q.CommandText = "SELECT group_code,material,target_kg,actual_kg FROM batch_consumption_items WHERE consumption_id=$i ORDER BY id"; q.Parameters.AddWithValue("$i", id);
            using var rd = q.ExecuteReader();
            while (rd.Read()) old.Add(new(rd.GetString(0), rd.GetString(1), rd.IsDBNull(2) ? null : (decimal)rd.GetDouble(2), (decimal)rd.GetDouble(3)));
        }
        static string Text(string s, IReadOnlyList<ConsumptionItem> items) => s + " | " + string.Join("; ", items.Select(x => (x.Group, x.Material, T: x.TargetKg is { } t ? Math.Round(t, 3) : (decimal?)null, A: Math.Round(x.ActualKg, 3)))
            .OrderBy(x => x.Group, StringComparer.Ordinal).ThenBy(x => x.Material, StringComparer.Ordinal).Select(x => x.Group + ":" + x.Material + "=" + x.A.ToString("0.###", CultureInfo.InvariantCulture) + "/" + x.T?.ToString("0.###", CultureInfo.InvariantCulture)));
        long milli = (long)Math.Round(r.VolumeM3 * 1000);
        static string Head(long v, long? order, string recipe) => " | m3=" + (v / 1000m).ToString("0.###", CultureInfo.InvariantCulture) + " order=" + order + " recipe=" + recipe;
        string before = Text(status, old) + Head(oldMilli, oldOrder, oldRecipe), after = Text(r.Status, r.Items) + Head(milli, r.LiveBatchId, r.Recipe);
        bool Done(string s) => s.StartsWith("COMPLETE", StringComparison.Ordinal);
        bool NoLess(IReadOnlyList<ConsumptionItem> a, IReadOnlyList<ConsumptionItem> b) => b.All(y => y.ActualKg <= a.Where(x => x.Group == y.Group && x.Material == y.Material).Sum(x => x.ActualKg) + 0.001m);
        if (before == after) { outcome = SaveOutcome.Duplicate; return id; }
        // The checkpoint of a whole multi-cycle run, booked after a crash, is not a batch: it holds every cycle's weights and volume.
        // Only that record carries this status. The per-batch records of the same run replace it; it never replaces one of them.
        const string Combined = "INCOMPLETE_CRASH_MULTI";
        bool split = status == Combined && r.Status != Combined && r.RunKey is not null && r.RunKey == oldRun;
        // Two different recipes are two different batches, whatever their weights say. Unknown (empty) proves nothing.
        bool otherRecipe = oldRecipe.Trim().Length > 0 && r.Recipe.Trim().Length > 0 && !string.Equals(oldRecipe.Trim(), r.Recipe.Trim(), StringComparison.Ordinal);
        if (r.Status == Combined && status != Combined && !otherRecipe) { outcome = SaveOutcome.KeptExisting; Audit(c, tx, "BATCH_CONSUMPTION_IGNORED", id, "kept " + before + " => ignored " + after); return id; }
        bool newer = split || (!Done(status) && Done(r.Status)) || (!Done(status) && !Done(r.Status) && NoLess(r.Items, old));
        // a replacement that would move the record to another order, or lose a known volume, is not certain
        if (newer && !otherRecipe && r.LiveBatchId == oldOrder && (milli > 0 || oldMilli == 0))
        {
            outcome = SaveOutcome.Updated;
            using (var q = c.CreateCommand())
            {
                q.Transaction = tx; q.CommandText = "DELETE FROM batch_consumption_items WHERE consumption_id=$i; UPDATE batch_consumption SET status=$s, ended_at=$e, volume_m3_milli=$v WHERE id=$i";
                q.Parameters.AddWithValue("$v", milli);
                q.Parameters.AddWithValue("$i", id); q.Parameters.AddWithValue("$s", r.Status); q.Parameters.AddWithValue("$e", r.EndedUtc is null ? DBNull.Value : Iso(r.EndedUtc.Value)); q.ExecuteNonQuery();
            }
            InsertItems(c, tx, id, r.Items);
            Audit(c, tx, "BATCH_CONSUMPTION_UPDATED", id, "was " + before + " => now " + after);
            return id;
        }
        if (Done(status) && !Done(r.Status) && !otherRecipe) { outcome = SaveOutcome.KeptExisting; Audit(c, tx, "BATCH_CONSUMPTION_IGNORED", id, "kept " + before + " => ignored " + after); return id; }
        outcome = SaveOutcome.Conflict; Audit(c, tx, "BATCH_CONSUMPTION_CONFLICT", id, "kept " + before + " => not applied " + after + " | " + System.Text.Json.JsonSerializer.Serialize(r));   // whole, for review
        return id;
    }

    /// <summary>Records whose start lies in [fromUtc, toUtc).</summary>
    public IReadOnlyList<ConsumptionRecord> LoadConsumption(DateTimeOffset fromUtc, DateTimeOffset toUtc) => Load(fromUtc, toUtc, null);
    public IReadOnlyList<ConsumptionRecord> LoadOrderConsumption(int liveBatchId) => Load(DateTimeOffset.MinValue, DateTimeOffset.MaxValue, liveBatchId);

    /// <summary>For reports over time: the records starting in [fromInclusive, toExclusive) and every other segment of the same batches,
    /// however long before or after. A batch is (order, batch number); a record without both stands alone.</summary>
    public IReadOnlyList<ConsumptionRecord> LoadConsumptionForPeriodWithRelatedSegments(DateTimeOffset fromInclusive, DateTimeOffset toExclusive) =>
        Load(fromInclusive, toExclusive, null, RelatedSegmentsSql);
    /// <summary>The conditions of the partial index ux_consumption_live_batch_segment are repeated on the joined side, or SQLite scans it.</summary>
    public const string RelatedSegmentsSql = @"WITH inside AS (SELECT id,live_batch_id,batch_no FROM batch_consumption WHERE started_at>=$f AND started_at<$t),
 wanted AS (SELECT id FROM inside UNION SELECT b.id FROM (SELECT DISTINCT live_batch_id,batch_no FROM inside WHERE live_batch_id IS NOT NULL AND batch_no>0) k
 JOIN batch_consumption b ON b.live_batch_id=k.live_batch_id AND b.batch_no=k.batch_no
 AND b.live_batch_id IS NOT NULL AND b.batch_no>0) ";

    private IReadOnlyList<ConsumptionRecord> Load(DateTimeOffset fromUtc, DateTimeOffset toUtc, int? order, string? wanted = null)
    {
        const string Range = "b.started_at>=$f AND b.started_at<$t AND ($o IS NULL OR b.live_batch_id=$o)";
        string where = wanted is null ? Range : "b.id IN (SELECT id FROM wanted)";
        using var c = OpenConnection(); var list = new List<ConsumptionRecord>();
        using var snapshot = c.BeginTransaction(deferred: true);   // headers and items from one read, also while production is saving
        using (var q = c.CreateCommand())
        {
            q.CommandText = wanted + @"SELECT id,live_batch_id,batch_no,started_at,ended_at,status,COALESCE(recipe_name,''),COALESCE(volume_m3_milli,0),COALESCE(customer,''),COALESCE(site,''),COALESCE(truck,''),COALESCE(driver,''),COALESCE(order_no,''),weight_divisor,run_key
 FROM batch_consumption b WHERE " + where + " ORDER BY started_at";
            q.Parameters.AddWithValue("$f", Iso(fromUtc)); q.Parameters.AddWithValue("$t", Iso(toUtc)); q.Parameters.AddWithValue("$o", (object?)order ?? DBNull.Value);
            using var r = q.ExecuteReader();
            while (r.Read()) list.Add(new ConsumptionRecord(r.GetInt32(0), r.IsDBNull(1) ? null : r.GetInt32(1), r.GetInt32(2), DateTimeOffset.Parse(r.GetString(3), CultureInfo.InvariantCulture),
                r.IsDBNull(4) ? null : DateTimeOffset.Parse(r.GetString(4), CultureInfo.InvariantCulture), r.GetString(5), r.GetString(6), r.GetInt64(7) / 1000m, r.GetString(8), r.GetString(9), r.GetString(10), r.GetString(11), r.GetString(12), r.GetInt32(13), new List<ConsumptionItem>()) { RunKey = r.IsDBNull(14) ? null : r.GetString(14) });
        }
        // All items of the range in ONE query (it was one query per batch, growing with the history).
        var byId = new Dictionary<int, List<ConsumptionItem>>();
        using (var q = c.CreateCommand())
        {
            q.CommandText = wanted + @"SELECT i.consumption_id,i.group_code,i.material,i.target_kg,i.actual_kg FROM batch_consumption b
 JOIN batch_consumption_items i ON i.consumption_id=b.id WHERE " + where + " ORDER BY i.consumption_id,i.id";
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
