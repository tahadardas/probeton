using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Propeton.Infrastructure.Database;

public sealed record BackupManifest(string App, string AppVersion, int SchemaVersion, DateTimeOffset CreatedUtc, string Reason,
    string SqliteSha256, long SqliteBytes, Dictionary<string, long> Rows, string[] Extra)
{
    /// <summary>Identity of this backup; null in backups made before 0.10.59.</summary>
    public string? BackupId { get; init; }
    /// <summary>The recovery files that belong to the database in this backup; null before 0.10.59.</summary>
    public RecoveryEntry[]? Recovery { get; init; }
}
public sealed record RecoveryEntry(string Name, long Bytes, string Sha256, DateTimeOffset CreatedUtc, string? RunKey, int? BatchNo);
public sealed record BackupEntry(string Path, DateTime CreatedLocal, long Bytes, string Kind, BackupManifest? Manifest);
public sealed record BackupVerify(bool Ok, string Message, BackupManifest? Manifest);
public sealed record BackupResult(string File, string? ExtraCopy, string? ExtraError);

/// <summary>
/// Full backup = ONE zip holding the whole SQLite database (recipes, orders, batches, consumption, settings, audit, notifications...)
/// taken with the SQLite online-backup API, plus a manifest with SHA-256 and row counts, plus the batch-recovery files if present.
/// Restore never overwrites the live database: it is staged and applied at the next start, after the current database is set aside.
/// </summary>
public static partial class BackupService
{
    public const string SqliteEntry = "propeton.sqlite", ManifestEntry = "manifest.json", RecoveryFolder = "recovery/";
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
            // Read BEFORE the database snapshot: a record saved in between is then in one of the two (or both, and saved once), never in neither.
            var recovery = ReadRecoveryFiles(DbDir(store.FilePath));
            store.Backup(tmpDb);                       // online backup + integrity_check
            var (schema, rows) = Inspect(tmpDb);
            string sha = Sha(tmpDb); long bytes = new FileInfo(tmpDb).Length;
            var extra = new List<string>();
            using (var zip = ZipFile.Open(tmpZip, ZipArchiveMode.Create))
            {
                zip.CreateEntryFromFile(tmpDb, SqliteEntry, CompressionLevel.Optimal);
                var entries = new List<RecoveryEntry>();
                foreach (var (entry, content) in recovery)
                {
                    using (var s = zip.CreateEntry(RecoveryFolder + entry.Name, CompressionLevel.Optimal).Open()) s.Write(content);
                    extra.Add(entry.Name); entries.Add(entry);
                }
                var m = new BackupManifest("PropetonNext", appVersion, schema, DateTimeOffset.UtcNow, slug, sha, bytes, rows, extra.ToArray())
                { BackupId = Guid.NewGuid().ToString("N"), Recovery = entries.ToArray() };
                var e = zip.CreateEntry(ManifestEntry); using var w = new StreamWriter(e.Open(), new System.Text.UTF8Encoding(false)); w.Write(JsonSerializer.Serialize(m, Json));
            }
            File.Move(tmpZip, finalPath, true);
            var v = Verify(finalPath, structure: false);   // never report success for a backup that does not verify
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
    public static BackupVerify Verify(string file) => Verify(file, structure: true);
    // a new backup is checked for being a faithful copy only: the current database must stay savable even when something in it is missing
    private static BackupVerify Verify(string file, bool structure)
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
                if (m.Recovery is not null && CheckRecoveryEntries(file, m.Recovery) is { } bad) return new(false, "ملف استعادة ناقص أو معدَّل داخل الأرشيف: " + bad, m);
            }
            else File.Copy(file, tmp, true);
            var (schema, _) = Inspect(tmp, integrity: true);
            if (schema > SqliteMigrator.LatestVersion) return new(false, $"النسخة أحدث من البرنامج (مخطط {schema} > {SqliteMigrator.LatestVersion})", m);
            if (structure)
            {
                var missing = SchemaCheck.Missing(tmp);
                if (missing.Count > 0)
                {
                    Diagnostics.ApplicationFailureLog.Write("SCHEMA_INCOMPLETE", new InvalidOperationException(Path.GetFileName(file) + ": " + string.Join(", ", missing)));
                    return new(false, SchemaCheck.Rejected, m);
                }
            }
            return new(true, "سليمة — الفحص والبصمة ناجحان (مخطط " + schema.ToString(CultureInfo.InvariantCulture) + ")", m);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or SqliteException or InvalidOperationException) { return new(false, "فشل الفحص: " + ex.Message, null); }
        finally { TryDelete(tmp); }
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
