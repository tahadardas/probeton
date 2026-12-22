using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Propeton.Infrastructure.Database;

public sealed record BackupManifest(string App, string AppVersion, int SchemaVersion, DateTimeOffset CreatedUtc, string Reason,
    string SqliteSha256, long SqliteBytes, Dictionary<string, long> Rows, string[] Extra);
public sealed record BackupEntry(string Path, DateTime CreatedLocal, long Bytes, string Kind, BackupManifest? Manifest);
public sealed record BackupVerify(bool Ok, string Message, BackupManifest? Manifest);
public sealed record BackupResult(string File, string? ExtraCopy, string? ExtraError);

/// <summary>
/// Full backup = ONE zip holding the whole SQLite database (recipes, orders, batches, consumption, settings, audit, notifications...)
/// taken with the SQLite online-backup API, plus a manifest with SHA-256 and row counts, plus the batch-recovery files if present.
/// Restore never overwrites the live database: it is staged and applied at the next start, after the current database is set aside.
/// </summary>
public static class BackupService
{
    public const string SqliteEntry = "propeton.sqlite", ManifestEntry = "manifest.json", RecoveryFolder = "recovery/";
    private static readonly string[] RecoveryNames = { "recovery_inflight.json", "recovery_pending.json" };
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static string DefaultDir(string dbPath) => Path.Combine(Path.GetDirectoryName(Path.GetFullPath(dbPath))!, "backups");
    private static string DbDir(string dbPath) => Path.GetDirectoryName(Path.GetFullPath(dbPath))!;
    private static string RestoreDir(string dbPath) => Path.Combine(DbDir(dbPath), "restore");

    /// <summary>Compatibility wrapper: automatic full backup into <paramref name="dir"/>.</summary>
    public static string Create(SqlitePlantStore store, string dir, int keep) => CreateFull(store, dir, keep, "auto", null, "").File;

    public static BackupResult CreateFull(SqlitePlantStore store, string dir, int keep, string reason, string? extraDir, string appVersion)
    {
        Directory.CreateDirectory(dir);
        string slug = new string(reason.Where(ch => ch is >= 'a' and <= 'z' or '-').ToArray()); if (slug.Length == 0) slug = "auto";
        string tmpDb = Path.Combine(Path.GetTempPath(), "propeton-bk-" + Guid.NewGuid().ToString("N") + ".sqlite");
        string name = "propeton-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "-" + slug + ".zip";
        string finalPath = Path.Combine(dir, name), tmpZip = finalPath + ".tmp";
        try
        {
            store.Backup(tmpDb);                       // online backup + integrity_check
            var (schema, rows) = Inspect(tmpDb);
            string sha = Sha(tmpDb); long bytes = new FileInfo(tmpDb).Length;
            var extra = new List<string>();
            using (var zip = ZipFile.Open(tmpZip, ZipArchiveMode.Create))
            {
                zip.CreateEntryFromFile(tmpDb, SqliteEntry, CompressionLevel.Optimal);
                foreach (var n in RecoveryNames)
                {
                    string p = Path.Combine(DbDir(store.FilePath), n);
                    if (File.Exists(p)) { try { zip.CreateEntryFromFile(p, RecoveryFolder + n, CompressionLevel.Optimal); extra.Add(n); } catch (IOException) { } }
                }
                var m = new BackupManifest("PropetonNext", appVersion, schema, DateTimeOffset.UtcNow, slug, sha, bytes, rows, extra.ToArray());
                var e = zip.CreateEntry(ManifestEntry); using var w = new StreamWriter(e.Open(), new System.Text.UTF8Encoding(false)); w.Write(JsonSerializer.Serialize(m, Json));
            }
            File.Move(tmpZip, finalPath, true);
            var v = Verify(finalPath);                 // never report success for a backup that does not verify
            if (!v.Ok) { try { File.Delete(finalPath); } catch (IOException) { } throw new InvalidOperationException("النسخة لم تجتز الفحص: " + v.Message); }
        }
        finally { TryDelete(tmpDb); TryDelete(tmpZip); }
        Prune(dir, keep);
        string? copy = null, copyErr = null;
        if (!string.IsNullOrWhiteSpace(extraDir))
        {
            try { Directory.CreateDirectory(extraDir); copy = Path.Combine(extraDir, name); File.Copy(finalPath, copy, true); Prune(extraDir, keep); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { copy = null; copyErr = ex.Message; }
        }
        return new BackupResult(finalPath, copy, copyErr);
    }

    private static void Prune(string dir, int keep)
    {
        var all = Directory.GetFiles(dir, "propeton-*").Where(f => f.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".sqlite", StringComparison.OrdinalIgnoreCase)).ToList();
        var protectedFiles = all.Where(f => f.Contains("-before-restore", StringComparison.Ordinal)).OrderByDescending(File.GetLastWriteTimeUtc).Take(5).ToHashSet();
        foreach (var old in all.Except(protectedFiles).OrderByDescending(File.GetLastWriteTimeUtc).Skip(Math.Max(1, keep))) TryDelete(old);
    }

    public static IReadOnlyList<BackupEntry> List(string dir)
    {
        if (!Directory.Exists(dir)) return Array.Empty<BackupEntry>();
        var l = new List<BackupEntry>();
        foreach (var f in Directory.GetFiles(dir, "propeton-*"))
        {
            bool zip = f.EndsWith(".zip", StringComparison.OrdinalIgnoreCase); if (!zip && !f.EndsWith(".sqlite", StringComparison.OrdinalIgnoreCase)) continue;
            l.Add(new BackupEntry(f, File.GetLastWriteTime(f), new FileInfo(f).Length, zip ? "zip" : "sqlite", zip ? ReadManifest(f) : null));
        }
        return l.OrderByDescending(x => x.CreatedLocal).ToList();
    }

    public static int? LatestAgeDays(string dir)
    {
        var l = List(dir); if (l.Count == 0) return null;
        return (int)(DateTime.Now - l[0].CreatedLocal).TotalDays;
    }

    public static BackupManifest? ReadManifest(string zipPath)
    {
        try
        {
            using var z = ZipFile.OpenRead(zipPath); var e = z.GetEntry(ManifestEntry); if (e is null) return null;
            using var r = new StreamReader(e.Open()); return JsonSerializer.Deserialize<BackupManifest>(r.ReadToEnd());
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException) { return null; }
    }

    /// <summary>Checks the archive end to end: manifest present, SHA-256 of the database matches, integrity_check ok, schema not newer than this program.</summary>
    public static BackupVerify Verify(string file)
    {
        string tmp = Path.Combine(Path.GetTempPath(), "propeton-vf-" + Guid.NewGuid().ToString("N") + ".sqlite");
        try
        {
            BackupManifest? m = null;
            if (file.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                m = ReadManifest(file); if (m is null) return new(false, "لا يوجد manifest صالح داخل الأرشيف", null);
                using (var z = ZipFile.OpenRead(file)) { var e = z.GetEntry(SqliteEntry); if (e is null) return new(false, "لا توجد قاعدة بيانات داخل الأرشيف", m); e.ExtractToFile(tmp, true); }
                if (!string.Equals(Sha(tmp), m.SqliteSha256, StringComparison.OrdinalIgnoreCase)) return new(false, "بصمة SHA-256 لا تطابق — الملف تالف أو معدَّل", m);
            }
            else File.Copy(file, tmp, true);
            var (schema, _) = Inspect(tmp, integrity: true);
            if (schema > SqliteMigrator.LatestVersion) return new(false, $"النسخة أحدث من البرنامج (مخطط {schema} > {SqliteMigrator.LatestVersion})", m);
            return new(true, "سليمة — الفحص والبصمة ناجحان (مخطط " + schema.ToString(CultureInfo.InvariantCulture) + ")", m);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or SqliteException or InvalidOperationException) { return new(false, "فشل الفحص: " + ex.Message, null); }
        finally { TryDelete(tmp); }
    }

    /// <summary>Stages a verified backup; it replaces the live database only at the next program start (see <see cref="ApplyPendingRestore"/>).</summary>
    public static string StageRestore(string file, string dbPath)
    {
        var v = Verify(file); if (!v.Ok) throw new InvalidOperationException(v.Message);
        string dir = RestoreDir(dbPath); if (Directory.Exists(dir)) Directory.Delete(dir, true); Directory.CreateDirectory(dir);
        string pending = Path.Combine(dir, "pending.sqlite");
        if (file.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            using var z = ZipFile.OpenRead(file);
            z.GetEntry(SqliteEntry)!.ExtractToFile(pending, true);
            foreach (var n in RecoveryNames) { var e = z.GetEntry(RecoveryFolder + n); if (e is not null) { Directory.CreateDirectory(Path.Combine(dir, "recovery")); e.ExtractToFile(Path.Combine(dir, "recovery", n), true); } }
        }
        else File.Copy(file, pending, true);
        File.WriteAllText(Path.Combine(dir, "pending.json"), JsonSerializer.Serialize(new { source = Path.GetFileName(file), staged = DateTimeOffset.Now }));
        return pending;
    }

    public static bool HasPendingRestore(string dbPath) => File.Exists(Path.Combine(RestoreDir(dbPath), "pending.sqlite"));
    public static void CancelPendingRestore(string dbPath) { try { if (Directory.Exists(RestoreDir(dbPath))) Directory.Delete(RestoreDir(dbPath), true); } catch (IOException) { } }

    /// <summary>Call BEFORE the database is opened. Sets the current database aside (never deletes it) and puts the staged one in place.</summary>
    public static string? ApplyPendingRestore(string dbPath)
    {
        string dir = RestoreDir(dbPath), pending = Path.Combine(dir, "pending.sqlite");
        if (!File.Exists(pending)) return null;
        try
        {
            Inspect(pending, integrity: true);
            string aside = Path.Combine(DefaultDir(dbPath), "propeton-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "-before-restore-replaced.sqlite");
            Directory.CreateDirectory(DefaultDir(dbPath));
            if (File.Exists(dbPath))
            {
                using (var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = dbPath, Mode = SqliteOpenMode.ReadWrite }.ConnectionString))
                { c.Open(); using var q = c.CreateCommand(); q.CommandText = "PRAGMA wal_checkpoint(TRUNCATE)"; q.ExecuteNonQuery(); }
                SqliteConnection.ClearAllPools();
                File.Move(dbPath, aside);
            }
            TryDelete(dbPath + "-wal"); TryDelete(dbPath + "-shm");
            File.Move(pending, dbPath);
            SqlitePlantStore.PermitReadoption(dbPath);
            string rec = Path.Combine(dir, "recovery");
            foreach (var n in RecoveryNames)
            {
                string target = Path.Combine(DbDir(dbPath), n), src = Path.Combine(rec, n);
                if (File.Exists(src)) File.Copy(src, target, true); else TryDelete(target);
            }
            TryDelete(Path.Combine(DbDir(dbPath), "run_state.json"));   // an order saved before the restore belongs to the replaced database
            Directory.Delete(dir, true);
            return "تمت استعادة النسخة الاحتياطية المحدَّدة. القاعدة السابقة محفوظة في: " + aside;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SqliteException)
        {
            return "تعذّرت الاستعادة (ما زالت معلّقة): " + ex.Message;
        }
    }

    private static (int Schema, Dictionary<string, long> Rows) Inspect(string sqlite, bool integrity = false)
    {
        using var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = sqlite, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ConnectionString); c.Open();
        if (integrity)
        {
            using var q = c.CreateCommand(); q.CommandText = "PRAGMA integrity_check";
            if (Convert.ToString(q.ExecuteScalar(), CultureInfo.InvariantCulture) != "ok") throw new InvalidOperationException("integrity_check فشل");
        }
        var names = new List<string>();
        using (var q = c.CreateCommand()) { q.CommandText = "SELECT name FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%' ORDER BY name"; using var r = q.ExecuteReader(); while (r.Read()) names.Add(r.GetString(0)); }
        var rows = new Dictionary<string, long>();
        foreach (var n in names) { using var q = c.CreateCommand(); q.CommandText = "SELECT COUNT(*) FROM \"" + n.Replace("\"", "\"\"") + "\""; rows[n] = Convert.ToInt64(q.ExecuteScalar(), CultureInfo.InvariantCulture); }
        int schema = 0;
        try { using var q = c.CreateCommand(); q.CommandText = "SELECT COALESCE(MAX(version),0) FROM schema_migrations"; schema = Convert.ToInt32(q.ExecuteScalar(), CultureInfo.InvariantCulture); } catch (SqliteException) { }
        return (schema, rows);
    }

    private static string Sha(string file) { using var s = File.OpenRead(file); return Convert.ToHexString(SHA256.HashData(s)); }
    private static void TryDelete(string f) { try { if (File.Exists(f)) File.Delete(f); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
}
