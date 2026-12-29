using System.Globalization;
using Microsoft.Data.Sqlite;
using Propeton.Domain;

namespace Propeton.Infrastructure.Database;

public sealed partial class SqlitePlantStore
{
    private static readonly string OpColumns = "operation_id,run_id,order_id,batch_no,material,detected_kg,requested_kg,applied_kg,previous_raw,expected_raw,operator,created_utc,updated_utc,status,cycle";

    /// <summary>Reserves the excess for one write. False when this run's cycle (or, for a row of 0.10.52, this order's batch) already has one that
    /// left or may have left for the PLC. No time limit: identity, not the clock.</summary>
    public bool TryReserveCompensation(CompensationOp o)
    {
        using (var c = OpenConnection())
        using (var q = c.CreateCommand())
        {
            q.CommandText = "SELECT COUNT(*) FROM compensation_operations WHERE cycle IS NULL AND order_id=$o AND batch_no=$b AND status IN ('Pending','Writing','Verified','Unknown')";
            q.Parameters.AddWithValue("$o", (object?)o.OrderId ?? DBNull.Value); q.Parameters.AddWithValue("$b", o.BatchNo);
            if (Convert.ToInt32(q.ExecuteScalar(), CultureInfo.InvariantCulture) > 0) return false;
        }
        try { InsertCompensation(o); return true; }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 19 && ex.Message.Contains("UNIQUE", StringComparison.Ordinal)) { return false; }
    }

    /// <summary>True when this material of this batch may have been cut short by the compensation of the batch before it.</summary>
    public bool IsCompensationTarget(int orderId, int batchNo, int material)
    {
        using var c = OpenConnection(); using var q = c.CreateCommand();
        q.CommandText = "SELECT COUNT(*) FROM compensation_operations WHERE order_id=$o AND batch_no=$b AND material=$m AND status IN ('Writing','Verified','Unknown')";
        q.Parameters.AddWithValue("$o", orderId); q.Parameters.AddWithValue("$b", batchNo - 1); q.Parameters.AddWithValue("$m", material);
        return Convert.ToInt32(q.ExecuteScalar(), CultureInfo.InvariantCulture) > 0;
    }

    public void InsertCompensation(CompensationOp o)
    {
        using var c = OpenConnection(); using var q = c.CreateCommand();
        q.CommandText = $"INSERT INTO compensation_operations({OpColumns}) VALUES($id,$run,$order,$batch,$mat,$det,$req,$app,$prev,$exp,$who,$c,$u,$st,$cy)";
        void P(string n, object? v) => q.Parameters.AddWithValue(n, v ?? DBNull.Value);
        P("$id", o.OperationId); P("$run", o.RunId); P("$order", o.OrderId); P("$batch", o.BatchNo); P("$mat", o.Material);
        P("$det", (double)o.DetectedKg); P("$req", (double)o.RequestedKg); P("$app", o.AppliedKg is { } a ? (double)a : null);
        P("$prev", o.PreviousRaw); P("$exp", o.ExpectedRaw); P("$who", o.Operator); P("$c", Iso(o.CreatedUtc)); P("$u", Iso(o.UpdatedUtc)); P("$st", o.Status); P("$cy", o.Cycle);
        q.ExecuteNonQuery();
    }

    public void SetCompensationStatus(string operationId, string status, decimal? appliedKg = null)
    {
        using var c = OpenConnection(); using var q = c.CreateCommand();
        q.CommandText = "UPDATE compensation_operations SET status=$s, applied_kg=COALESCE($a,applied_kg), updated_utc=$u WHERE operation_id=$id";
        q.Parameters.AddWithValue("$s", status); q.Parameters.AddWithValue("$a", appliedKg is { } a ? (double)a : DBNull.Value);
        q.Parameters.AddWithValue("$u", Iso(DateTimeOffset.UtcNow)); q.Parameters.AddWithValue("$id", operationId);
        if (q.ExecuteNonQuery() != 1) throw new InvalidOperationException("compensation not found: " + operationId);
    }

    /// <summary>After a restart: a row never marked as being written was not sent; one caught while being written may or may not have been.</summary>
    public void SettleCompensations()
    {
        using var c = OpenConnection(); using var q = c.CreateCommand();
        q.CommandText = "UPDATE compensation_operations SET status=CASE status WHEN 'Pending' THEN 'Cancelled' ELSE 'Unknown' END, updated_utc=$u WHERE status IN ('Pending','Writing')";
        q.Parameters.AddWithValue("$u", Iso(DateTimeOffset.UtcNow)); q.ExecuteNonQuery();
    }

    public IReadOnlyList<CompensationOp> Compensations(DateTimeOffset fromUtc, DateTimeOffset toUtc)
    {
        using var c = OpenConnection(); using var q = c.CreateCommand();
        q.CommandText = $"SELECT {OpColumns} FROM compensation_operations WHERE created_utc>=$f AND created_utc<$t ORDER BY created_utc";
        q.Parameters.AddWithValue("$f", Iso(fromUtc)); q.Parameters.AddWithValue("$t", Iso(toUtc));
        using var r = q.ExecuteReader(); var list = new List<CompensationOp>();
        DateTimeOffset D(int i) => DateTimeOffset.Parse(r.GetString(i), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
        while (r.Read())
            list.Add(new CompensationOp(r.GetString(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetInt32(2), r.GetInt32(3), r.GetInt32(4), (decimal)r.GetDouble(5), (decimal)r.GetDouble(6),
                r.IsDBNull(7) ? null : (decimal)r.GetDouble(7), r.GetInt32(8), r.GetInt32(9), r.GetString(10), D(11), D(12), r.GetString(13), r.IsDBNull(14) ? null : r.GetInt32(14)));
        return list;
    }
}
