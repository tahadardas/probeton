using System.Globalization;
using Microsoft.Data.Sqlite;
using Propeton.Domain;

namespace Propeton.Infrastructure.Database;

/// <summary>Maintenance log: equipment, recurring plans, services (append-only), replaced parts and runtime counters. Never touches the PLC.</summary>
public sealed partial class SqlitePlantStore
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private static string D(DateTime d) => d.ToString("yyyy-MM-ddTHH:mm:ss", Inv);
    private static DateTime ParseD(string s) => DateTime.Parse(s, Inv, DateTimeStyles.None);
    private static double Dbl(object? o) => o is null or DBNull ? 0 : Convert.ToDouble(o, Inv);

    // ---------------- equipment ----------------
    public IReadOnlyList<MaintEquipment> ListEquipment(bool includeInactive = false)
    {
        using var c = OpenConnection(); using var q = c.CreateCommand();
        q.CommandText = "SELECT id,code,name,grp,runtime_source,active FROM maint_equipment" + (includeInactive ? "" : " WHERE active=1") + " ORDER BY sort,id";
        using var r = q.ExecuteReader(); var l = new List<MaintEquipment>();
        while (r.Read()) l.Add(new(r.GetInt32(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetInt32(5) == 1));
        return l;
    }
    public int AddEquipment(string code, string name, string group, string runtimeSource, string actor)
    {
        code = code.Trim().ToUpperInvariant(); runtimeSource = runtimeSource.Trim().ToUpperInvariant();
        var err = MaintenanceRules.ValidateEquipment(code, name, runtimeSource); if (err is not null) throw new ArgumentException(err);
        int id;
        using (var c = OpenConnection())
        {
            using var q = c.CreateCommand();
            q.CommandText = "INSERT INTO maint_equipment(code,name,grp,runtime_source,sort) VALUES($c,$n,$g,$r,(SELECT COALESCE(MAX(sort),0)+1 FROM maint_equipment WHERE sort<99)); SELECT last_insert_rowid();";
            q.Parameters.AddWithValue("$c", code); q.Parameters.AddWithValue("$n", name.Trim()); q.Parameters.AddWithValue("$g", group.Trim()); q.Parameters.AddWithValue("$r", runtimeSource);
            try { id = Convert.ToInt32(q.ExecuteScalar(), Inv); }
            catch (SqliteException ex) when (ex.SqliteErrorCode == 19) { throw new ArgumentException("رمز المعدة مستخدم من قبل."); }
        }
        MaintAudit("MAINT_EQUIPMENT_ADD", "maint_equipment", id, $"{code} {name.Trim()} {runtimeSource}", actor); return id;
    }
    public void SetEquipmentActive(int id, bool active, string actor)
    {
        using (var c = OpenConnection()) { using var q = c.CreateCommand(); q.CommandText = "UPDATE maint_equipment SET active=$a WHERE id=$i"; q.Parameters.AddWithValue("$a", active ? 1 : 0); q.Parameters.AddWithValue("$i", id); q.ExecuteNonQuery(); }
        MaintAudit(active ? "MAINT_EQUIPMENT_ON" : "MAINT_EQUIPMENT_OFF", "maint_equipment", id, active ? "active" : "inactive", actor);
    }

    // ---------------- usage counters ----------------
    /// <summary>Cumulative counters per machine: completed batches and m³ (plant-wide) and hours (per machine, see MaintEquipment.RuntimeSource).</summary>
    public IReadOnlyDictionary<int, MaintUsage> GetUsages(IEnumerable<MaintEquipment> equipment)
    {
        using var c = OpenConnection(); int batches = 0; decimal m3 = 0, batchHours = 0;
        using (var q = c.CreateCommand())
        {
            q.CommandText = @"SELECT COUNT(*), COALESCE(SUM(volume_m3_milli),0)/1000.0,
  COALESCE(SUM(CASE WHEN (julianday(ended_at)-julianday(started_at))*24.0 BETWEEN 0 AND 6 THEN (julianday(ended_at)-julianday(started_at))*24.0 ELSE 0 END),0)
FROM batch_consumption WHERE ended_at IS NOT NULL AND status LIKE 'COMPLETE%'";
            try { using var r = q.ExecuteReader();
            if (r.Read()) { batches = r.GetInt32(0); m3 = (decimal)Dbl(r.GetValue(1)); batchHours = (decimal)Dbl(r.GetValue(2)); } }
            catch (SqliteException) { /* very old consumption table shape: counters stay 0 */ }
        }
        var secs = new Dictionary<int, double>();
        using (var q = c.CreateCommand()) { q.CommandText = "SELECT equipment_id,seconds FROM maint_runtime"; using var r = q.ExecuteReader(); while (r.Read()) secs[r.GetInt32(0)] = r.GetDouble(1); }
        var res = new Dictionary<int, MaintUsage>();
        foreach (var e in equipment)
        {
            decimal h = e.RuntimeSource == "BATCH" ? batchHours : e.RuntimeSource.StartsWith("BITS:", StringComparison.Ordinal) ? (decimal)(secs.GetValueOrDefault(e.Id) / 3600.0) : 0;
            res[e.Id] = new MaintUsage(Math.Round(h, 3), batches, Math.Round(m3, 2));
        }
        return res;
    }
    /// <summary>Adds seconds of measured run time (called by the runtime tracker about once a minute).</summary>
    public void AddRuntimeSeconds(IReadOnlyDictionary<int, double> seconds)
    {
        if (seconds.Count == 0) return;
        using var c = OpenConnection(); using var tx = c.BeginTransaction();
        foreach (var (id, s) in seconds.Where(x => x.Value > 0))
        {
            using var q = c.CreateCommand(); q.Transaction = tx;
            q.CommandText = "INSERT INTO maint_runtime(equipment_id,seconds,updated_at) VALUES($e,$s,$t) ON CONFLICT(equipment_id) DO UPDATE SET seconds=seconds+$s, updated_at=$t";
            q.Parameters.AddWithValue("$e", id); q.Parameters.AddWithValue("$s", s); q.Parameters.AddWithValue("$t", Iso(DateTimeOffset.UtcNow)); q.ExecuteNonQuery();
        }
        tx.Commit();
    }

    // ---------------- plans ----------------
    public IReadOnlyList<MaintPlan> ListPlans(bool includeInactive = false)
    {
        using var c = OpenConnection(); using var q = c.CreateCommand();
        q.CommandText = "SELECT id,equipment_id,task,kind,every_days,every_hours,every_batches,every_m3,active,base_date,base_hours,base_batches,base_m3 FROM maint_plans" + (includeInactive ? "" : " WHERE active=1") + " ORDER BY equipment_id,id";
        using var r = q.ExecuteReader(); var l = new List<MaintPlan>();
        while (r.Read())
            l.Add(new(r.GetInt32(0), r.GetInt32(1), r.GetString(2), (MaintKind)r.GetInt32(3), r.IsDBNull(4) ? null : r.GetInt32(4), r.IsDBNull(5) ? null : (decimal)r.GetDouble(5),
                r.IsDBNull(6) ? null : r.GetInt32(6), r.IsDBNull(7) ? null : (decimal)r.GetDouble(7), r.GetInt32(8) == 1, ParseD(r.GetString(9)),
                new MaintUsage((decimal)r.GetDouble(10), r.GetInt32(11), (decimal)r.GetDouble(12))));
        return l;
    }
    public int AddPlan(int equipmentId, string task, MaintKind kind, int? days, decimal? hours, int? batches, decimal? m3, string actor)
    {
        var err = MaintenanceRules.ValidatePlan(task, days, hours, batches, m3); if (err is not null) throw new ArgumentException(err);
        var eq = ListEquipment(true).FirstOrDefault(e => e.Id == equipmentId) ?? throw new ArgumentException("المعدة غير موجودة.");
        var u = GetUsages(new[] { eq })[eq.Id]; int id;
        using (var c = OpenConnection())
        {
            using var q = c.CreateCommand();
            q.CommandText = @"INSERT INTO maint_plans(equipment_id,task,kind,every_days,every_hours,every_batches,every_m3,active,base_date,base_hours,base_batches,base_m3,created_at)
VALUES($e,$t,$k,$d,$h,$b,$m,1,$bd,$bh,$bb,$bm,$ca); SELECT last_insert_rowid();";
            q.Parameters.AddWithValue("$e", equipmentId); q.Parameters.AddWithValue("$t", task.Trim()); q.Parameters.AddWithValue("$k", (int)kind);
            q.Parameters.AddWithValue("$d", days.HasValue ? days.Value : DBNull.Value); q.Parameters.AddWithValue("$h", hours.HasValue ? (double)hours.Value : DBNull.Value);
            q.Parameters.AddWithValue("$b", batches.HasValue ? batches.Value : DBNull.Value); q.Parameters.AddWithValue("$m", m3.HasValue ? (double)m3.Value : DBNull.Value);
            q.Parameters.AddWithValue("$bd", DateTime.Today.ToString("yyyy-MM-dd", Inv)); q.Parameters.AddWithValue("$bh", (double)u.Hours); q.Parameters.AddWithValue("$bb", u.Batches); q.Parameters.AddWithValue("$bm", (double)u.M3);
            q.Parameters.AddWithValue("$ca", Iso(DateTimeOffset.UtcNow)); id = Convert.ToInt32(q.ExecuteScalar(), Inv);
        }
        MaintAudit("MAINT_PLAN_ADD", "maint_plans", id, $"{eq.Code}: {task.Trim()}", actor); return id;
    }
    public void SetPlanActive(int id, bool active, string actor)
    {
        using (var c = OpenConnection()) { using var q = c.CreateCommand(); q.CommandText = "UPDATE maint_plans SET active=$a WHERE id=$i"; q.Parameters.AddWithValue("$a", active ? 1 : 0); q.Parameters.AddWithValue("$i", id); q.ExecuteNonQuery(); }
        MaintAudit(active ? "MAINT_PLAN_ON" : "MAINT_PLAN_OFF", "maint_plans", id, active ? "active" : "inactive", actor);
    }
    /// <summary>Progress of every active plan against the last matching service (or the plan's baseline when none was logged).</summary>
    public IReadOnlyList<PlanStatus> GetPlanStatuses(DateTime today, decimal soonFraction = 0.9m)
    {
        var equipment = ListEquipment(true).ToDictionary(e => e.Id); var plans = ListPlans().Where(p => equipment.TryGetValue(p.EquipmentId, out var e) && e.Active).ToList();
        var usage = GetUsages(equipment.Values); var res = new List<PlanStatus>();
        using var c = OpenConnection();
        foreach (var p in plans)
        {
            DateTime last = p.BaseDate; MaintUsage baseline = p.BaseUsage;
            using var q = c.CreateCommand();
            q.CommandText = "SELECT performed_at,usage_hours,usage_batches,usage_m3 FROM maint_events WHERE plan_id=$p AND voided=0 ORDER BY performed_at DESC,id DESC LIMIT 1"; q.Parameters.AddWithValue("$p", p.Id);
            using (var r = q.ExecuteReader()) if (r.Read()) { last = ParseD(r.GetString(0)); baseline = new MaintUsage((decimal)r.GetDouble(1), r.GetInt32(2), (decimal)r.GetDouble(3)); }
            res.Add(MaintenanceRules.Evaluate(p, equipment[p.EquipmentId].Name, last, baseline, usage[p.EquipmentId], today, soonFraction));
        }
        return res.OrderByDescending(s => s.State).ThenByDescending(s => s.Fraction).ToList();
    }

    // ---------------- service log ----------------
    public int AddMaintEvent(MaintEventInput e, string recordedBy)
    {
        var err = MaintenanceRules.Validate(e, DateTime.Now); if (err is not null) throw new ArgumentException(err);
        var eq = ListEquipment(true).FirstOrDefault(x => x.Id == e.EquipmentId) ?? throw new ArgumentException("المعدة غير موجودة.");
        var u = GetUsages(new[] { eq })[eq.Id]; int id;
        using (var c = OpenConnection())
        {
            using var tx = c.BeginTransaction();
            using (var q = c.CreateCommand())
            {
                q.Transaction = tx;
                q.CommandText = @"INSERT INTO maint_events(equipment_id,kind,performed_at,technician,description,lubricant,lube_point,downtime_min,plan_id,usage_hours,usage_batches,usage_m3,recorded_by,created_at)
VALUES($e,$k,$at,$t,$d,$l,$lp,$dt,$p,$uh,$ub,$um,$rb,$ca); SELECT last_insert_rowid();";
                q.Parameters.AddWithValue("$e", e.EquipmentId); q.Parameters.AddWithValue("$k", (int)e.Kind); q.Parameters.AddWithValue("$at", D(e.PerformedAt));
                q.Parameters.AddWithValue("$t", e.Technician.Trim()); q.Parameters.AddWithValue("$d", (e.Description ?? "").Trim()); q.Parameters.AddWithValue("$l", (e.Lubricant ?? "").Trim()); q.Parameters.AddWithValue("$lp", (e.LubePoint ?? "").Trim());
                q.Parameters.AddWithValue("$dt", e.DowntimeMin); q.Parameters.AddWithValue("$p", e.PlanId.HasValue ? e.PlanId.Value : DBNull.Value);
                q.Parameters.AddWithValue("$uh", (double)u.Hours); q.Parameters.AddWithValue("$ub", u.Batches); q.Parameters.AddWithValue("$um", (double)u.M3);
                q.Parameters.AddWithValue("$rb", recordedBy); q.Parameters.AddWithValue("$ca", Iso(DateTimeOffset.UtcNow));
                id = Convert.ToInt32(q.ExecuteScalar(), Inv);
            }
            foreach (var p in e.Parts)
            {
                using var q = c.CreateCommand(); q.Transaction = tx;
                q.CommandText = "INSERT INTO maint_parts(event_id,part_name,part_no,qty,unit,note) VALUES($e,$n,$no,$q,$u,$o)";
                q.Parameters.AddWithValue("$e", id); q.Parameters.AddWithValue("$n", p.Name.Trim()); q.Parameters.AddWithValue("$no", (p.PartNo ?? "").Trim()); q.Parameters.AddWithValue("$q", (double)p.Qty); q.Parameters.AddWithValue("$u", (p.Unit ?? "").Trim()); q.Parameters.AddWithValue("$o", (p.Note ?? "").Trim()); q.ExecuteNonQuery();
            }
            tx.Commit();
        }
        MaintAudit("MAINT_EVENT", "maint_events", id, $"{eq.Code} {MaintText.Kind(e.Kind)} {D(e.PerformedAt)} {e.Technician.Trim()} parts={e.Parts.Count}", recordedBy);
        return id;
    }
    public void VoidMaintEvent(int id, string reason, string actor)
    {
        if ((reason ?? "").Trim().Length < 3) throw new ArgumentException("اكتب سبب الإلغاء.");
        using (var c = OpenConnection())
        {
            using var q = c.CreateCommand();
            q.CommandText = "UPDATE maint_events SET voided=1,void_reason=$r,voided_by=$b,voided_at=$t WHERE id=$i AND voided=0";
            q.Parameters.AddWithValue("$r", reason!.Trim()); q.Parameters.AddWithValue("$b", actor); q.Parameters.AddWithValue("$t", Iso(DateTimeOffset.UtcNow)); q.Parameters.AddWithValue("$i", id);
            if (q.ExecuteNonQuery() == 0) throw new ArgumentException("السجل غير موجود أو ملغى سابقاً.");
        }
        MaintAudit("MAINT_EVENT_VOID", "maint_events", id, reason.Trim(), actor);
    }
    public IReadOnlyList<MaintEvent> ListMaintEvents(int? equipmentId = null, DateTime? from = null, DateTime? to = null, bool includeVoided = true, int limit = 1000)
    {
        using var c = OpenConnection(); var heads = new List<MaintEvent>(); var names = ListEquipment(true).ToDictionary(e => e.Id, e => e.Name);
        using (var q = c.CreateCommand())
        {
            q.CommandText = @"SELECT id,equipment_id,kind,performed_at,technician,description,lubricant,lube_point,downtime_min,plan_id,usage_hours,usage_batches,usage_m3,recorded_by,voided,void_reason
FROM maint_events WHERE ($e IS NULL OR equipment_id=$e) AND ($f IS NULL OR performed_at>=$f) AND ($t IS NULL OR performed_at<$t) AND ($v=1 OR voided=0)
ORDER BY performed_at DESC,id DESC LIMIT $l";
            q.Parameters.AddWithValue("$e", equipmentId.HasValue ? equipmentId.Value : DBNull.Value);
            q.Parameters.AddWithValue("$f", from.HasValue ? D(from.Value.Date) : DBNull.Value); q.Parameters.AddWithValue("$t", to.HasValue ? D(to.Value.Date.AddDays(1)) : DBNull.Value);
            q.Parameters.AddWithValue("$v", includeVoided ? 1 : 0); q.Parameters.AddWithValue("$l", Math.Clamp(limit, 1, 10000));
            using var r = q.ExecuteReader();
            while (r.Read())
                heads.Add(new(r.GetInt32(0), r.GetInt32(1), names.GetValueOrDefault(r.GetInt32(1), "?"), (MaintKind)r.GetInt32(2), ParseD(r.GetString(3)), r.GetString(4), r.GetString(5), r.GetString(6), r.GetString(7), r.GetInt32(8),
                    r.IsDBNull(9) ? null : r.GetInt32(9), new MaintUsage((decimal)r.GetDouble(10), r.GetInt32(11), (decimal)r.GetDouble(12)), r.GetString(13), r.GetInt32(14) == 1, r.GetString(15), Array.Empty<MaintPart>()));
        }
        var parts = new Dictionary<int, List<MaintPart>>();
        using (var q = c.CreateCommand())
        {
            q.CommandText = "SELECT event_id,part_name,part_no,qty,unit,note FROM maint_parts WHERE event_id IN (SELECT id FROM maint_events WHERE ($e IS NULL OR equipment_id=$e)) ORDER BY id";
            q.Parameters.AddWithValue("$e", equipmentId.HasValue ? equipmentId.Value : DBNull.Value);
            using var r = q.ExecuteReader();
            while (r.Read()) { int ev = r.GetInt32(0); if (!parts.TryGetValue(ev, out var l)) parts[ev] = l = new(); l.Add(new(r.GetString(1), r.GetString(2), (decimal)r.GetDouble(3), r.GetString(4), r.GetString(5))); }
        }
        return heads.Select(h => parts.TryGetValue(h.Id, out var l) ? h with { Parts = l } : h).ToList();
    }

    private void MaintAudit(string type, string entity, int id, string details, string actor)
    {
        try
        {
            using var c = OpenConnection(); using var a = c.CreateCommand();
            a.CommandText = "INSERT INTO audit_events(event_type,entity_type,entity_id,details,created_at) VALUES($t,$e,$i,$d,$c)";
            a.Parameters.AddWithValue("$t", type); a.Parameters.AddWithValue("$e", entity); a.Parameters.AddWithValue("$i", id); a.Parameters.AddWithValue("$d", details + " | by " + actor); a.Parameters.AddWithValue("$c", Iso(DateTimeOffset.UtcNow)); a.ExecuteNonQuery();
        }
        catch (SqliteException) { /* the audit trail must not break the maintenance entry that was already saved */ }
        AppendChain(type, $"{entity}#{id} {details} by {actor}");
    }
}
