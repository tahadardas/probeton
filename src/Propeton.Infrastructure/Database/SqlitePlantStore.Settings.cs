using System.Globalization;
using Microsoft.Data.Sqlite;
using Propeton.Domain;

namespace Propeton.Infrastructure.Database;

public sealed record SettingAuditRow(DateTimeOffset At, string Key, string? Old, string New, string By, string Action);

public sealed partial class SqlitePlantStore
{
    private static string Now() => DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);

    public Dictionary<string, string> LoadSettingValues()
    {
        using var c = OpenConnection(); using var q = c.CreateCommand();
        q.CommandText = "SELECT key,value FROM app_settings";
        using var r = q.ExecuteReader(); var d = new Dictionary<string, string>();
        while (r.Read()) d[r.GetString(0)] = r.GetString(1);
        return d;
    }

    /// <summary>Stores one validated value and audits it, atomically. Caller validates; this only persists.</summary>
    private void SaveSettingCore(string key, string? oldValue, string newValue, string actor, string action)
    {
        using var c = OpenConnection(); using var tx = c.BeginTransaction();
        using (var q = c.CreateCommand())
        {
            q.Transaction = tx;
            if (action == "RESET") { q.CommandText = "DELETE FROM app_settings WHERE key=$k"; q.Parameters.AddWithValue("$k", key); }
            else
            {
                q.CommandText = "INSERT INTO app_settings(key,value,updated_at,updated_by) VALUES($k,$v,$t,$a) ON CONFLICT(key) DO UPDATE SET value=excluded.value,updated_at=excluded.updated_at,updated_by=excluded.updated_by";
                q.Parameters.AddWithValue("$k", key); q.Parameters.AddWithValue("$v", newValue);
                q.Parameters.AddWithValue("$t", Now()); q.Parameters.AddWithValue("$a", actor);
            }
            q.ExecuteNonQuery();
        }
        using (var a = c.CreateCommand())
        {
            a.Transaction = tx;
            a.CommandText = "INSERT INTO settings_audit(key,old_value,new_value,changed_at,changed_by,action) VALUES($k,$o,$n,$t,$a,$x)";
            a.Parameters.AddWithValue("$k", key); a.Parameters.AddWithValue("$o", (object?)oldValue ?? DBNull.Value);
            a.Parameters.AddWithValue("$n", newValue); a.Parameters.AddWithValue("$t", Now());
            a.Parameters.AddWithValue("$a", actor); a.Parameters.AddWithValue("$x", action);
            a.ExecuteNonQuery();
        }
        tx.Commit();
    }

    public IReadOnlyList<SettingAuditRow> GetSettingAudit(int limit = 300)
    {
        using var c = OpenConnection(); using var q = c.CreateCommand();
        q.CommandText = "SELECT changed_at,key,old_value,new_value,changed_by,action FROM settings_audit ORDER BY id DESC LIMIT $l";
        q.Parameters.AddWithValue("$l", Math.Clamp(limit, 1, 2000));
        using var r = q.ExecuteReader(); var x = new List<SettingAuditRow>();
        while (r.Read()) x.Add(new(DateTimeOffset.Parse(r.GetString(0), CultureInfo.InvariantCulture), r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5)));
        return x;
    }

    // ---- notifications ----
    public IReadOnlyList<NotificationItem> GetNotifications(bool activeOnly, int limit = 500)
    {
        using var c = OpenConnection(); using var q = c.CreateCommand();
        q.CommandText = "SELECT id,code,severity,title,message,first_seen,last_seen,occurrences,active,acked_at,acked_by FROM notifications WHERE ($a=0 OR active=1) ORDER BY active DESC, severity DESC, last_seen DESC LIMIT $l";
        q.Parameters.AddWithValue("$a", activeOnly ? 1 : 0); q.Parameters.AddWithValue("$l", Math.Clamp(limit, 1, 5000));
        using var r = q.ExecuteReader(); var x = new List<NotificationItem>();
        while (r.Read()) x.Add(new(r.GetInt32(0), r.GetString(1), (Severity)r.GetInt32(2), r.GetString(3), r.GetString(4),
            DateTimeOffset.Parse(r.GetString(5), CultureInfo.InvariantCulture), DateTimeOffset.Parse(r.GetString(6), CultureInfo.InvariantCulture),
            r.GetInt32(7), r.GetInt32(8) == 1, r.IsDBNull(9) ? null : DateTimeOffset.Parse(r.GetString(9), CultureInfo.InvariantCulture), r.IsDBNull(10) ? null : r.GetString(10)));
        return x;
    }

    /// <summary>Makes the set of active alarms equal to <paramref name="desired"/>. Returns codes that became active just now.</summary>
    public IReadOnlyList<DesiredAlarm> SyncAlarms(IReadOnlyList<DesiredAlarm> desired)
    {
        using var c = OpenConnection(); using var tx = c.BeginTransaction();
        var activeCodes = new HashSet<string>();
        using (var q = c.CreateCommand()) { q.Transaction = tx; q.CommandText = "SELECT code FROM notifications WHERE active=1"; using var r = q.ExecuteReader(); while (r.Read()) activeCodes.Add(r.GetString(0)); }
        var fresh = new List<DesiredAlarm>();
        foreach (var d in desired.DistinctBy(x => x.Code))   // the same code twice would insert a second active row
        {
            using var q = c.CreateCommand(); q.Transaction = tx;
            bool worse = false;
            if (activeCodes.Contains(d.Code))
            {
                using var was = c.CreateCommand(); was.Transaction = tx; was.CommandText = "SELECT severity FROM notifications WHERE code=$c AND active=1"; was.Parameters.AddWithValue("$c", d.Code);
                worse = was.ExecuteScalar() is long old && (int)d.Severity > old;
                if (worse) { was.CommandText = "UPDATE notifications SET acked_at=NULL,acked_by=NULL WHERE code=$c AND active=1"; was.ExecuteNonQuery(); fresh.Add(d); }
            }
            if (activeCodes.Remove(d.Code))
            {
                q.CommandText = "UPDATE notifications SET last_seen=$t,occurrences=occurrences+1,severity=$s,title=$ti,message=$m WHERE code=$c AND active=1";
            }
            else
            {
                q.CommandText = "INSERT INTO notifications(code,severity,title,message,first_seen,last_seen) VALUES($c,$s,$ti,$m,$t,$t)";
                fresh.Add(d);
            }
            q.Parameters.AddWithValue("$c", d.Code); q.Parameters.AddWithValue("$s", (int)d.Severity);
            q.Parameters.AddWithValue("$ti", d.Title); q.Parameters.AddWithValue("$m", d.Message); q.Parameters.AddWithValue("$t", Now());
            q.ExecuteNonQuery();
        }
        foreach (var gone in activeCodes)
        {
            using var q = c.CreateCommand(); q.Transaction = tx;
            q.CommandText = "UPDATE notifications SET active=0,resolved_at=$t WHERE code=$c AND active=1";
            q.Parameters.AddWithValue("$t", Now()); q.Parameters.AddWithValue("$c", gone); q.ExecuteNonQuery();
        }
        tx.Commit(); return fresh;
    }

    public int AcknowledgeNotification(int? id, string actor)
    {
        using var c = OpenConnection(); using var q = c.CreateCommand();
        q.CommandText = "UPDATE notifications SET acked_at=$t,acked_by=$a WHERE acked_at IS NULL AND active=1 AND ($i IS NULL OR id=$i)";
        q.Parameters.AddWithValue("$t", Now()); q.Parameters.AddWithValue("$a", actor); q.Parameters.AddWithValue("$i", id.HasValue ? id.Value : DBNull.Value);
        return q.ExecuteNonQuery();
    }
    public int AcknowledgeNotification(string code, string actor)
    {
        using var c = OpenConnection(); using var q = c.CreateCommand();
        q.CommandText = "UPDATE notifications SET acked_at=$t,acked_by=$a WHERE code=$c AND acked_at IS NULL AND active=1";
        q.Parameters.AddWithValue("$t", Now()); q.Parameters.AddWithValue("$a", actor); q.Parameters.AddWithValue("$c", code);
        return q.ExecuteNonQuery();
    }

    /// <summary>Appends a resolved operational event to the same audit history without making it an active alarm.</summary>
    public int RecordNotificationEvent(DesiredAlarm notification)
    {
        using var c = OpenConnection(); using var q = c.CreateCommand(); string now = Now();
        q.CommandText = "INSERT INTO notifications(code,severity,title,message,first_seen,last_seen,active,resolved_at) VALUES($c,$s,$ti,$m,$t,$t,0,$t); SELECT last_insert_rowid();";
        q.Parameters.AddWithValue("$c", notification.Code); q.Parameters.AddWithValue("$s", (int)notification.Severity); q.Parameters.AddWithValue("$ti", notification.Title); q.Parameters.AddWithValue("$m", notification.Message); q.Parameters.AddWithValue("$t", now);
        return Convert.ToInt32((long)q.ExecuteScalar()!, CultureInfo.InvariantCulture);
    }
    public int UnacknowledgedCount(Severity min = Severity.Info)
    {
        using var c = OpenConnection(); using var q = c.CreateCommand();
        q.CommandText = "SELECT COUNT(*) FROM notifications WHERE active=1 AND acked_at IS NULL AND severity>=$s";
        q.Parameters.AddWithValue("$s", (int)min);
        return Convert.ToInt32(q.ExecuteScalar(), CultureInfo.InvariantCulture);
    }
    public int PruneNotifications(int olderThanDays)
    {
        using var c = OpenConnection(); using var q = c.CreateCommand();
        q.CommandText = "DELETE FROM notifications WHERE active=0 AND last_seen<$t";
        q.Parameters.AddWithValue("$t", DateTimeOffset.UtcNow.AddDays(-Math.Max(1, olderThanDays)).ToString("O", CultureInfo.InvariantCulture));
        return q.ExecuteNonQuery();
    }
}
