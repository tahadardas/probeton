using System.Globalization;
using Propeton.Domain;

namespace Propeton.Infrastructure.Database;

public sealed partial class SqlitePlantStore
{
    public DateTime GetCementLedgerStart()
    {
        using var c = OpenConnection(); using var q = c.CreateCommand(); q.CommandText = "SELECT start_date FROM cement_ledger_meta WHERE id=1";
        if (q.ExecuteScalar() is string s && DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) return d.Date;
        SetCementLedgerStart(DateTime.Today); return DateTime.Today;
    }
    public void SetCementLedgerStart(DateTime d)
    {
        using var c = OpenConnection(); using var q = c.CreateCommand();
        q.CommandText = "INSERT INTO cement_ledger_meta(id,start_date) VALUES(1,$d) ON CONFLICT(id) DO UPDATE SET start_date=$d"; q.Parameters.AddWithValue("$d", d.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)); q.ExecuteNonQuery();
    }
    public decimal[] GetCementOpening()
    {
        var r = new decimal[CementStock.SiloCount]; using var c = OpenConnection(); using var q = c.CreateCommand(); q.CommandText = "SELECT silo,kg FROM cement_opening";
        using var rd = q.ExecuteReader(); while (rd.Read()) { int s = rd.GetInt32(0); if (s is >= 1 and <= CementStock.SiloCount) r[s - 1] = (decimal)rd.GetDouble(1); } return r;
    }
    public void SetCementOpening(decimal[] kg)
    {
        using var c = OpenConnection(); using var tx = c.BeginTransaction();
        for (int i = 0; i < CementStock.SiloCount; i++)
        {
            using var q = c.CreateCommand(); q.Transaction = tx;
            q.CommandText = "INSERT INTO cement_opening(silo,kg) VALUES($s,$k) ON CONFLICT(silo) DO UPDATE SET kg=$k"; q.Parameters.AddWithValue("$s", i + 1); q.Parameters.AddWithValue("$k", (double)kg[i]); q.ExecuteNonQuery();
        }
        using var a = c.CreateCommand(); a.Transaction = tx;
        a.CommandText = "INSERT INTO audit_events(event_type,entity_type,entity_id,details,created_at) VALUES('CEMENT_OPENING','cement_opening',0,$d,$t)";
        a.Parameters.AddWithValue("$d", string.Join("/", kg.Select(k => (k / 1000m).ToString("0.###", CultureInfo.InvariantCulture)))); a.Parameters.AddWithValue("$t", Iso(DateTimeOffset.UtcNow)); a.ExecuteNonQuery();
        tx.Commit();
    }
    public int AddCementPurchase(DateTime date, string docNo, string supplier, string note, decimal[] kgPerSilo)
    {
        var err = CementStock.Validate(docNo, kgPerSilo); if (err is not null) throw new ArgumentException(err);
        using var c = OpenConnection(); using var tx = c.BeginTransaction();
        using var q = c.CreateCommand(); q.Transaction = tx;
        q.CommandText = "INSERT INTO cement_purchases(purchased_on,doc_no,supplier,note,created_at) VALUES($d,$n,$s,$o,$t); SELECT last_insert_rowid();";
        q.Parameters.AddWithValue("$d", date.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)); q.Parameters.AddWithValue("$n", docNo.Trim()); q.Parameters.AddWithValue("$s", supplier.Trim()); q.Parameters.AddWithValue("$o", note.Trim()); q.Parameters.AddWithValue("$t", Iso(DateTimeOffset.UtcNow));
        int id = Convert.ToInt32(q.ExecuteScalar(), CultureInfo.InvariantCulture);
        for (int i = 0; i < kgPerSilo.Length; i++)
        {
            if (kgPerSilo[i] <= 0) continue;
            using var l = c.CreateCommand(); l.Transaction = tx; l.CommandText = "INSERT INTO cement_purchase_lines(purchase_id,silo,kg) VALUES($p,$s,$k)";
            l.Parameters.AddWithValue("$p", id); l.Parameters.AddWithValue("$s", i + 1); l.Parameters.AddWithValue("$k", (double)kgPerSilo[i]); l.ExecuteNonQuery();
        }
        using var a = c.CreateCommand(); a.Transaction = tx;
        a.CommandText = "INSERT INTO audit_events(event_type,entity_type,entity_id,details,created_at) VALUES('CEMENT_PURCHASE','cement_purchases',$id,$d,$t)";
        a.Parameters.AddWithValue("$id", id); a.Parameters.AddWithValue("$d", $"{docNo} {kgPerSilo.Sum() / 1000m:0.###} t"); a.Parameters.AddWithValue("$t", Iso(DateTimeOffset.UtcNow)); a.ExecuteNonQuery();
        tx.Commit(); return id;
    }
    public void DeleteCementPurchase(int id)
    {
        using var c = OpenConnection(); using var tx = c.BeginTransaction();
        foreach (var sql in new[] { "DELETE FROM cement_purchase_lines WHERE purchase_id=$i", "DELETE FROM cement_purchases WHERE id=$i" })
        { using var q = c.CreateCommand(); q.Transaction = tx; q.CommandText = sql; q.Parameters.AddWithValue("$i", id); q.ExecuteNonQuery(); }
        using var a = c.CreateCommand(); a.Transaction = tx;
        a.CommandText = "INSERT INTO audit_events(event_type,entity_type,entity_id,details,created_at) VALUES('CEMENT_PURCHASE_DELETE','cement_purchases',$id,'deleted',$t)"; a.Parameters.AddWithValue("$id", id); a.Parameters.AddWithValue("$t", Iso(DateTimeOffset.UtcNow)); a.ExecuteNonQuery();
        tx.Commit();
    }
    public IReadOnlyList<CementPurchase> ListCementPurchases()
    {
        using var c = OpenConnection(); var heads = new List<(int Id, DateTime D, string No, string Sup, string Note)>();
        using (var q = c.CreateCommand())
        {
            q.CommandText = "SELECT id,purchased_on,doc_no,supplier,note FROM cement_purchases ORDER BY purchased_on DESC,id DESC"; using var r = q.ExecuteReader();
            while (r.Read()) heads.Add((r.GetInt32(0), DateTime.Parse(r.GetString(1), CultureInfo.InvariantCulture), r.GetString(2), r.GetString(3), r.GetString(4)));
        }
        var res = new List<CementPurchase>();
        foreach (var h in heads)
        {
            var lines = new List<CementPurchaseLine>(); using var q = c.CreateCommand(); q.CommandText = "SELECT silo,kg FROM cement_purchase_lines WHERE purchase_id=$p ORDER BY silo"; q.Parameters.AddWithValue("$p", h.Id);
            using var r = q.ExecuteReader(); while (r.Read()) lines.Add(new(r.GetInt32(0), (decimal)r.GetDouble(1)));
            res.Add(new(h.Id, h.D, h.No, h.Sup, h.Note, lines));
        }
        return res;
    }
    /// <summary>Current per-silo ledger: opening + purchases − poured cement since the ledger start date.</summary>
    public IReadOnlyList<SiloBalance> GetCementBalances()
    {
        var start = GetCementLedgerStart();
        var recs = LoadConsumption(new DateTimeOffset(start), DateTimeOffset.Now.AddDays(1));
        return CementStock.Compute(GetCementOpening(), ListCementPurchases(), recs, start);
    }
}
