using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Propeton.Domain;
using Propeton.Infrastructure.Security;

namespace Propeton.Infrastructure.Database;

public enum SealState { Ok, Mismatch, Missing }

/// <summary>Random HMAC key kept next to the database, protected with Windows DPAPI (current user). "adopted" = the seals were created at least once.</summary>
internal static class IntegrityKey
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("propeton-integrity-v1");
    public static (byte[] Key, bool Adopted) Load(string file)
    {
        try
        {
            if (File.Exists(file))
            {
                using var j = JsonDocument.Parse(Unprotect(File.ReadAllBytes(file)));
                return (Convert.FromBase64String(j.RootElement.GetProperty("k").GetString()!), j.RootElement.GetProperty("adopted").GetBoolean());
            }
        }
        catch (Exception e) when (e is CryptographicException or JsonException or FormatException or KeyNotFoundException or IOException or InvalidOperationException or ArgumentException) { }
        var key = RandomNumberGenerator.GetBytes(32); Save(file, key, false); return (key, false);
    }
    public static void Save(string file, byte[] key, bool adopted)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
        File.WriteAllBytes(file, Protect(JsonSerializer.SerializeToUtf8Bytes(new { k = Convert.ToBase64String(key), adopted })));
    }
    private static byte[] Protect(byte[] d)
    {
        if (!OperatingSystem.IsWindows()) return Encoding.ASCII.GetBytes("RAW").Concat(d).ToArray();
        return Encoding.ASCII.GetBytes("DP1").Concat(ProtectedData.Protect(d, Entropy, DataProtectionScope.CurrentUser)).ToArray();
    }
    private static byte[] Unprotect(byte[] f)
    {
        var tag = Encoding.ASCII.GetString(f, 0, 3); var body = f[3..];
        if (tag == "RAW") return body;
        if (tag == "DP1" && OperatingSystem.IsWindows()) return ProtectedData.Unprotect(body, Entropy, DataProtectionScope.CurrentUser);
        throw new CryptographicException("unknown key file");
    }
}

/// <summary>
/// Tamper evidence for the rows that decide safety: HMAC seals over the controller authorisation, the users table and the settings, plus a hash-chained
/// audit log of the safety-relevant actions. The key is DPAPI-protected, so editing the database with another tool (or deleting a seal) is detected.
/// A legitimate write made by the program re-seals its domain, but only when the domain was still valid before the write (a tampered domain stays flagged).
/// </summary>
public sealed partial class SqlitePlantStore
{
    private static readonly (string Name, string Sql)[] SealDomains =
    {
        ("controller", "SELECT id,commissioning_status,COALESCE(ladder_checksum,'') FROM controllers ORDER BY id"),
        ("users", "SELECT id,username,display_name,password_hash,is_admin,is_active,can_control,pages FROM app_users ORDER BY id"),
        ("settings", "SELECT key,value FROM app_settings ORDER BY key"),
    };
    private readonly object _sealLock = new();
    private byte[]? _sealKey; private bool _adopted;
    private string KeyFile => KeyPathFor(_dbPath);
    private static string KeyPathFor(string dbPath) => Path.Combine(Path.GetDirectoryName(Path.GetFullPath(dbPath))!, Path.GetFileName(dbPath) + ".integrity.key");
    private static long Count(SqliteConnection c, string sql) { using var q = c.CreateCommand(); q.CommandText = sql; return Convert.ToInt64(q.ExecuteScalar(), CultureInfo.InvariantCulture); }

    private byte[] Key() { lock (_sealLock) { if (_sealKey is null) (_sealKey, _adopted) = IntegrityKey.Load(KeyFile); return _sealKey; } }
    private string Mac(string s) => Convert.ToBase64String(HMACSHA256.HashData(Key(), Encoding.UTF8.GetBytes(s)));

    private static void EnsureIntegrityTables(SqliteConnection c)
    {
        using var q = c.CreateCommand();
        q.CommandText = "CREATE TABLE IF NOT EXISTS integrity_seals(name TEXT PRIMARY KEY, mac TEXT NOT NULL);" +
            "CREATE TABLE IF NOT EXISTS audit_chain(id INTEGER PRIMARY KEY AUTOINCREMENT, at TEXT NOT NULL, kind TEXT NOT NULL, payload TEXT NOT NULL, mac TEXT NOT NULL);" +
            "CREATE TABLE IF NOT EXISTS recovery_used(nonce TEXT PRIMARY KEY, used_at TEXT NOT NULL);";
        q.ExecuteNonQuery();
    }
    private static string Canon(SqliteConnection c, string sql)
    {
        using var q = c.CreateCommand(); q.CommandText = sql; var sb = new StringBuilder(); SqliteDataReader r; try { r = q.ExecuteReader(); } catch (SqliteException e) when (e.Message.Contains("no such table", StringComparison.OrdinalIgnoreCase)) { return ""; } using var rr = r;
        while (r.Read())
        {
            for (int i = 0; i < r.FieldCount; i++) { if (i > 0) sb.Append('\u001f'); sb.Append(r.IsDBNull(i) ? "\0" : Convert.ToString(r.GetValue(i), CultureInfo.InvariantCulture)); }
            sb.Append('\n');
        }
        return sb.ToString();
    }
    private static string? ReadSeal(SqliteConnection c, string name)
    {
        using var q = c.CreateCommand(); q.CommandText = "SELECT mac FROM integrity_seals WHERE name=$n"; q.Parameters.AddWithValue("$n", name);
        return q.ExecuteScalar() as string;
    }
    private static void WriteSeal(SqliteConnection c, string name, string mac)
    {
        using var q = c.CreateCommand(); q.CommandText = "INSERT INTO integrity_seals(name,mac) VALUES($n,$m) ON CONFLICT(name) DO UPDATE SET mac=excluded.mac";
        q.Parameters.AddWithValue("$n", name); q.Parameters.AddWithValue("$m", mac); q.ExecuteNonQuery();
    }

    /// <summary>Called after the migrations: creates the seals the first time (upgrade or new install). Afterwards a missing seal counts as tampering.</summary>
    public void EnsureIntegrity()
    {
        Key(); bool was = _adopted;
        using var c = OpenConnection(); EnsureIntegrityTables(c);
        // A database with no users and no audit chain is brand new (or was emptied): there is nothing to protect yet, so missing seals are created.
        bool fresh = Count(c, "SELECT COUNT(*) FROM app_users") == 0 && Count(c, "SELECT COUNT(*) FROM audit_chain") == 0;
        if (!was || fresh)
        {
            if (was) { try { using var u = c.CreateCommand(); u.CommandText = "UPDATE controllers SET commissioning_status='UNVERIFIED' WHERE id=1"; u.ExecuteNonQuery(); } catch (SqliteException) { } }
            foreach (var (name, sql) in SealDomains) if (ReadSeal(c, name) is null) WriteSeal(c, name, Mac(name + "\n" + Canon(c, sql)));
            if (!was) { lock (_sealLock) { _adopted = true; IntegrityKey.Save(KeyFile, _sealKey!, true); } AppendChain("INTEGRITY_ADOPTED", "seals created"); }
        }
    }

    internal SealState CheckSeal(string name)
    {
        try
        {
            using var c = OpenConnection(); EnsureIntegrityTables(c);
            var stored = ReadSeal(c, name); if (stored is null) return SealState.Missing;
            var want = Mac(name + "\n" + Canon(c, SealDomains.First(d => d.Name == name).Sql));
            return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(stored), Encoding.UTF8.GetBytes(want)) ? SealState.Ok : SealState.Mismatch;
        }
        catch (SqliteException) { return SealState.Mismatch; }
    }
    internal bool SealOk(string name) => CheckSeal(name) == SealState.Ok;
    internal void ForceSeal(string name)
    {
        using var c = OpenConnection(); EnsureIntegrityTables(c);
        WriteSeal(c, name, Mac(name + "\n" + Canon(c, SealDomains.First(d => d.Name == name).Sql)));
    }
    public bool UsersTampered => CheckSeal("users") != SealState.Ok;

    // ---- hash-chained audit log -------------------------------------------------------------------------------------------------------------
    internal void AppendChain(string kind, string payload)
    {
        try
        {
            using var c = OpenConnection(); EnsureIntegrityTables(c); using var tx = c.BeginTransaction();
            string prev = ""; using (var q = c.CreateCommand()) { q.Transaction = tx; q.CommandText = "SELECT mac FROM audit_chain ORDER BY id DESC LIMIT 1"; prev = q.ExecuteScalar() as string ?? ""; }
            string at = UNow(), mac = Mac($"{prev}|{at}|{kind}|{payload}"); long id;
            using (var i = c.CreateCommand())
            {
                i.Transaction = tx; i.CommandText = "INSERT INTO audit_chain(at,kind,payload,mac) VALUES($a,$k,$p,$m); SELECT last_insert_rowid()";
                i.Parameters.AddWithValue("$a", at); i.Parameters.AddWithValue("$k", kind); i.Parameters.AddWithValue("$p", payload); i.Parameters.AddWithValue("$m", mac);
                id = Convert.ToInt64(i.ExecuteScalar(), CultureInfo.InvariantCulture);
            }
            using (var h = c.CreateCommand())
            {
                h.Transaction = tx; h.CommandText = "INSERT INTO integrity_seals(name,mac) VALUES('chain_head',$m) ON CONFLICT(name) DO UPDATE SET mac=excluded.mac";
                h.Parameters.AddWithValue("$m", Mac($"head|{id}|{mac}")); h.ExecuteNonQuery();
            }
            tx.Commit();
        }
        catch (SqliteException) { /* the audit chain must never stop an operation */ }
    }

    public (bool Ok, long BrokenAt) VerifyChain()
    {
        try
        {
            using var c = OpenConnection(); EnsureIntegrityTables(c); string prev = ""; long lastId = 0;
            using (var q = c.CreateCommand())
            {
                q.CommandText = "SELECT id,at,kind,payload,mac FROM audit_chain ORDER BY id"; using var r = q.ExecuteReader();
                while (r.Read())
                {
                    string want = Mac($"{prev}|{r.GetString(1)}|{r.GetString(2)}|{r.GetString(3)}");
                    if (want != r.GetString(4)) return (false, r.GetInt64(0));
                    prev = want; lastId = r.GetInt64(0);
                }
            }
            var head = ReadSeal(c, "chain_head");
            if (lastId == 0 && head is null) return (true, 0);
            if (head is null || head != Mac($"head|{lastId}|{prev}")) return (false, lastId);
            return (true, 0);
        }
        catch (SqliteException) { return (false, -1); }
    }

    /// <summary>Human-readable list of what failed (empty = all seals and the chain verify).</summary>
    public IReadOnlyList<string> IntegrityProblems()
    {
        var l = new List<string>();
        foreach (var (n, _) in SealDomains)
        {
            var s = CheckSeal(n); if (s == SealState.Ok) continue;
            l.Add((n switch { "users" => SecurityText.UsersTampered, "controller" => SecurityText.ControllerTampered, _ => SecurityText.SettingsTampered }) + (s == SealState.Missing ? " (" + SecurityText.SealMissing + n + ")" : ""));
        }
        var (ok, at) = VerifyChain(); if (!ok) l.Add(SecurityText.ChainBroken + at.ToString(CultureInfo.InvariantCulture));
        return l;
    }

    // ---- wrappers: every safety-relevant write re-seals its domain and extends the chain ----------------------------------------------------
    public bool IsControllerAuthorized() => IsControllerAuthorizedCore() && SealOk("controller") && SealOk("settings");

    /// <summary>The row change and its new seal commit together: a power cut in between must not look like tampering.</summary>
    private T Sealed<T>(string domain, Func<SqliteConnection, SqliteTransaction, T> write)
    {
        bool ok = SealOk(domain);
        using var c = OpenConnection(); EnsureIntegrityTables(c); using var tx = c.BeginTransaction();
        var result = write(c, tx);
        if (ok) WriteSeal(c, domain, Mac(domain + "\n" + Canon(c, SealDomains.First(d => d.Name == domain).Sql)));
        tx.Commit(); return result;
    }
    private void Sealed(string domain, Action<SqliteConnection, SqliteTransaction> write) => Sealed(domain, (c, tx) => { write(c, tx); return true; });

    public void AuthorizeController(string engineer, string programSha256, string reference)
    {
        Sealed("controller", (c, tx) => AuthorizeControllerCore(c, tx, engineer, programSha256, reference));
        AppendChain("CONTROLLER_AUTHORIZED", engineer + "|" + reference);
    }
    public void RevokeControllerAuthorization(string engineer)
    {
        Sealed("controller", (c, tx) => RevokeControllerAuthorizationCore(c, tx, engineer));
        AppendChain("CONTROLLER_REVOKED", engineer);
    }
    public void SaveSetting(string key, string? oldValue, string newValue, string actor, string action)
    {
        Sealed("settings", (c, tx) => SaveSettingCore(c, tx, key, oldValue, newValue, actor, action));
        AppendChain("SETTING", key + "|" + action + "|" + actor);
    }
    internal int CreateUser(string username, string display, string hash, bool admin, bool control, string[] pages)
    {
        var id = Sealed("users", (c, _) => CreateUserCore(c, username, display, hash, admin, control, pages));
        AppendChain("USER_CREATED", username); return id;
    }
    internal void UpdateUser(int id, string display, bool admin, bool active, bool control, string[] pages)
    {
        Sealed("users", (c, _) => UpdateUserCore(c, id, display, admin, active, control, pages));
        AppendChain("USER_UPDATED", id.ToString(CultureInfo.InvariantCulture));
    }
    internal void SetPasswordHash(int id, string hash)
    {
        Sealed("users", (c, _) => SetPasswordHashCore(c, id, hash));
        AppendChain("PASSWORD_CHANGED", id.ToString(CultureInfo.InvariantCulture));
    }
    internal void DeleteUser(int id)
    {
        Sealed("users", (c, _) => DeleteUserCore(c, id));
        AppendChain("USER_DELETED", id.ToString(CultureInfo.InvariantCulture));
    }
    public void Begin(string correlationId, PlcCommandDefinition def, OperatorIdentity who, string dataMode, string plcStateBefore, DateTimeOffset atUtc)
    { BeginCore(correlationId, def, who, dataMode, plcStateBefore, atUtc); AppendChain("COMMAND_BEGIN", correlationId + "|" + def.CommandId + "|" + who.Name); }
    public void Reject(string correlationId, PlcCommandDefinition? def, OperatorIdentity who, string dataMode, string reason, DateTimeOffset atUtc)
    { RejectCore(correlationId, def, who, dataMode, reason, atUtc); AppendChain("COMMAND_REJECTED", correlationId + "|" + (def?.CommandId ?? "UNKNOWN") + "|" + who.Name); }
    public void Complete(string correlationId, CommandOutcome outcome, string detail, string stateAfter, DateTimeOffset atUtc)
    { CompleteCore(correlationId, outcome, detail, stateAfter, atUtc); AppendChain("COMMAND_" + outcome.ToString().ToUpperInvariant(), correlationId); }

    // ---- signed recovery -------------------------------------------------------------------------------------------------------------------
    public bool TryUseRecoveryNonce(string nonce)
    {
        using var c = OpenConnection(); EnsureIntegrityTables(c); using var q = c.CreateCommand();
        q.CommandText = "INSERT OR IGNORE INTO recovery_used(nonce,used_at) VALUES($n,$t)"; q.Parameters.AddWithValue("$n", nonce); q.Parameters.AddWithValue("$t", UNow());
        return q.ExecuteNonQuery() == 1;
    }
    /// <summary>After a verified recovery: live control goes back to UNVERIFIED (the engineer must authorise again), then every seal is re-created.</summary>
    public void ReadoptAfterRecovery()
    {
        using (var c = OpenConnection()) { using var q = c.CreateCommand(); q.CommandText = "UPDATE controllers SET commissioning_status='UNVERIFIED' WHERE id=1"; q.ExecuteNonQuery(); }
        foreach (var (n, _) in SealDomains) ForceSeal(n);
        AppendChain("RECOVERY_READOPT", "seals re-created after signed recovery token");
    }
    /// <summary>A restore that was undone: the database keeps its own seals, so a missing one is tampering again.</summary>
    public static void RestoreOwnSeals(string dbPath)
    {
        try
        {
            using var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = dbPath, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ConnectionString); c.Open();
            using var q = c.CreateCommand(); q.CommandText = "SELECT COUNT(*) FROM integrity_seals";
            if (Convert.ToInt64(q.ExecuteScalar(), CultureInfo.InvariantCulture) == 0) return;
        }
        catch (SqliteException) { return; }
        var key = KeyPathFor(dbPath);
        var (k, _) = IntegrityKey.Load(key); IntegrityKey.Save(key, k, true);
    }
    /// <summary>A restored backup carries the seals of another key: wipe them and let the next start adopt the restored data (the replaced DB is kept aside by the restore).</summary>
    public static void PermitReadoption(string dbPath)
    {
        try
        {
            using var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = dbPath, Mode = SqliteOpenMode.ReadWrite }.ConnectionString); c.Open();
            using var q = c.CreateCommand(); q.CommandText = "DROP TABLE IF EXISTS integrity_seals; DROP TABLE IF EXISTS audit_chain;"; q.ExecuteNonQuery();
        }
        catch (SqliteException) { }
        var key = KeyPathFor(dbPath);
        var (k, _) = IntegrityKey.Load(key); IntegrityKey.Save(key, k, false);
    }
}
