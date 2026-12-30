using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Propeton.Domain;

namespace Propeton.Infrastructure.Database;

/// <summary>A restore stopped half way and can be neither finished nor undone: the production database must not be opened.</summary>
public sealed class RestoreBlockedException : Exception
{
    public RestoreBlockedException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>
/// Restore = stage, then apply at the next start under a small journal. Each step is written down before it is taken, so a power cut
/// leaves a state that the next start finishes or undoes. Nothing is deleted before a copy of it is kept.
/// </summary>
public static partial class BackupService
{
    private const string JournalName = "restore_journal.json", ManifestCopy = "restore-manifest.json";
    public const string Prepared = "Prepared", Validated = "Validated", PreviousStateSecured = "PreviousStateSecured",
        DatabaseSwapped = "DatabaseSwapped", RecoveryFilesApplied = "RecoveryFilesApplied", Verified = "Verified", RollbackRequired = "RollbackRequired";

    private sealed record Journal(string Phase, string Aside, string Quarantine, bool HadDatabase, string Source);

    private static string JournalPath(string dbPath) => Path.Combine(DbDir(dbPath), JournalName);
    public static bool HasUnfinishedRestore(string dbPath) => File.Exists(JournalPath(dbPath));

    private static bool IsRecoveryName(string n) => n == Path.GetFileName(n) &&
        (n is "recovery_inflight.json" or "recovery_pending.json" || (n.StartsWith("unsaved_", StringComparison.Ordinal) && n.EndsWith(".json", StringComparison.Ordinal)));
    /// <summary>Files that describe the state of one database: they never stay next to another one.</summary>
    private static List<string> LocalStateFiles(string dir) => Directory.GetFiles(dir, "*.json")
        .Where(f => IsRecoveryName(Path.GetFileName(f)) || Path.GetFileName(f) == "run_state.json").ToList();

    private static List<(RecoveryEntry Entry, byte[] Content)> ReadRecoveryFiles(string dir)
    {
        var l = new List<(RecoveryEntry, byte[])>();
        if (!Directory.Exists(dir)) return l;
        foreach (var f in Directory.GetFiles(dir, "*.json").Where(f => IsRecoveryName(Path.GetFileName(f))).OrderBy(x => x, StringComparer.Ordinal))
        {
            byte[] content; DateTime created;
            try { content = File.ReadAllBytes(f); created = File.GetCreationTimeUtc(f); }
            catch (FileNotFoundException) { continue; }   // saved into the database a moment ago; any other failure fails the backup
            ConsumptionRecord? r = null;
            try { r = JsonSerializer.Deserialize<ConsumptionRecord>(content); } catch (JsonException) { }
            l.Add((new RecoveryEntry(Path.GetFileName(f), content.LongLength, Hex(content), created, r?.RunKey, r?.BatchNo), content));
        }
        return l;
    }
    private static string Hex(byte[] b) => Convert.ToHexString(SHA256.HashData(b));

    /// <summary>The name of the first listed file that is absent or changed; null when all are whole.</summary>
    private static string? CheckRecoveryEntries(string zipPath, RecoveryEntry[] entries)
    {
        using var z = ZipFile.OpenRead(zipPath);
        foreach (var x in entries)
        {
            if (!IsRecoveryName(x.Name) || z.GetEntry(RecoveryFolder + x.Name) is not { } e) return x.Name;
            using var s = e.Open(); using var m = new MemoryStream(); s.CopyTo(m);
            if (!string.Equals(Hex(m.ToArray()), x.Sha256, StringComparison.OrdinalIgnoreCase)) return x.Name;
        }
        return null;
    }

    /// <summary>Stages a verified backup; it replaces the live database only at the next program start (see <see cref="ApplyPendingRestore"/>).</summary>
    public static string StageRestore(string file, string dbPath)
    {
        if (HasUnfinishedRestore(dbPath)) throw new InvalidOperationException("توجد استعادة سابقة غير مكتملة: أعد تشغيل البرنامج أولاً.");
        var v = Verify(file); if (!v.Ok) throw new InvalidOperationException(v.Message);
        string dir = RestoreDir(dbPath); if (Directory.Exists(dir)) Directory.Delete(dir, true); Directory.CreateDirectory(Path.Combine(dir, "recovery"));
        string pending = Path.Combine(dir, "pending.sqlite");
        if (file.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            using var z = ZipFile.OpenRead(file);
            var listed = v.Manifest?.Recovery?.Select(x => x.Name);
            // backups made before 0.10.59 carried these two only
            foreach (var n in listed ?? new[] { "recovery_inflight.json", "recovery_pending.json" })
                if (IsRecoveryName(n) && z.GetEntry(RecoveryFolder + n) is { } e) e.ExtractToFile(Path.Combine(dir, "recovery", n), true);
            if (v.Manifest?.Recovery is { } entries) File.WriteAllText(Path.Combine(dir, ManifestCopy), JsonSerializer.Serialize(entries, Json));
            z.GetEntry(SqliteEntry)!.ExtractToFile(pending, true);
        }
        else File.Copy(file, pending, true);
        File.WriteAllText(Path.Combine(dir, "pending.json"), JsonSerializer.Serialize(new { source = Path.GetFileName(file), staged = DateTimeOffset.Now }));
        return pending;
    }

    public static bool HasPendingRestore(string dbPath) => File.Exists(Path.Combine(RestoreDir(dbPath), "pending.sqlite"));
    public static void CancelPendingRestore(string dbPath)
    {
        if (HasUnfinishedRestore(dbPath)) return;   // a restore under way is finished or undone at the start, not cancelled
        try { if (Directory.Exists(RestoreDir(dbPath))) Directory.Delete(RestoreDir(dbPath), true); } catch (IOException) { }
    }

    private static void WriteJournal(string dbPath, Journal j)
    {
        string path = JournalPath(dbPath), tmp = path + ".tmp";
        using (var s = new FileStream(tmp, FileMode.Create, FileAccess.Write))
        {
            JsonSerializer.Serialize(s, j); s.Flush(true);
        }
        File.Move(tmp, path, true);
    }

    private static bool IsRestoreFailure(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or SqliteException or InvalidOperationException or InvalidDataException or JsonException;

    /// <summary>Call BEFORE the database is opened. Sets the current database aside (never deletes it) and puts the staged one in place.
    /// <paramref name="reached"/> is told each step (tests stop the restore there).</summary>
    public static string? ApplyPendingRestore(string dbPath, Action<string>? reached = null)
    {
        dbPath = Path.GetFullPath(dbPath);
        string dir = RestoreDir(dbPath), pending = Path.Combine(dir, "pending.sqlite");
        Journal? j = null;
        if (File.Exists(JournalPath(dbPath)))
        {
            try { j = JsonSerializer.Deserialize<Journal>(File.ReadAllText(JournalPath(dbPath))); }
            catch (Exception ex) when (IsRestoreFailure(ex)) { throw Blocked(dbPath, null, ex); }
            if (j is null) throw Blocked(dbPath, null, null);
            if (j.Phase == RollbackRequired) return RollBack(dbPath, j);
        }
        else if (!File.Exists(pending)) return null;

        void Step(string phase)
        {
            j = j! with { Phase = phase }; WriteJournal(dbPath, j); reached?.Invoke(phase);
        }
        bool swapped = j is not null && !File.Exists(pending);
        if (swapped && j!.Phase is Prepared or Validated)
        {   // the staged file vanished before anything was touched
            TryDelete(JournalPath(dbPath));
            return "تعذّرت الاستعادة ولم تتغيّر القاعدة الحالية: الملف المجهّز غير موجود.";
        }
        try
        {
            if (!swapped)
            {
                if (j is null)
                {
                    string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
                    j = new Journal(Prepared, Path.Combine(DefaultDir(dbPath), "propeton-" + stamp + "-before-restore-replaced.sqlite"),
                        Path.Combine(DbDir(dbPath), "recovery-quarantine", stamp + "-" + Guid.NewGuid().ToString("N")[..4]), File.Exists(dbPath), "");
                    Step(Prepared);
                }
                if (j.Phase is Prepared or Validated)
                {
                    ValidateStaged(dir, pending);
                    Step(Validated);
                    // a full copy of what is about to be replaced, before anything moves
                    Directory.CreateDirectory(j.Quarantine);
                    foreach (var f in LocalStateFiles(DbDir(dbPath))) File.Copy(f, Path.Combine(j.Quarantine, Path.GetFileName(f)), true);
                    CheckpointCurrent(dbPath);
                    Step(PreviousStateSecured);
                }
                // the old database (and any log it could not merge) moves as a whole
                Directory.CreateDirectory(DefaultDir(dbPath));
                if (File.Exists(dbPath)) File.Move(dbPath, j.Aside);
                foreach (var suffix in new[] { "-wal", "-shm" })
                    if (File.Exists(dbPath + suffix)) File.Move(dbPath + suffix, j.Aside + suffix, true);
                File.Move(pending, dbPath);
            }
            if (!File.Exists(dbPath)) throw new InvalidOperationException("قاعدة البيانات المستعادة غير موجودة");
            Step(DatabaseSwapped);
            SqlitePlantStore.PermitReadoption(dbPath);
            foreach (var f in LocalStateFiles(DbDir(dbPath))) File.Delete(f);   // copied to the quarantine above
            string rec = Path.Combine(dir, "recovery");
            if (Directory.Exists(rec))
                foreach (var f in Directory.GetFiles(rec)) if (IsRecoveryName(Path.GetFileName(f))) File.Copy(f, Path.Combine(DbDir(dbPath), Path.GetFileName(f)), true);
            Step(RecoveryFilesApplied);
            VerifyApplied(dbPath, dir);
            Step(Verified);
        }
        catch (Exception ex) when (IsRestoreFailure(ex))
        {
            if (j is null) return "تعذّرت الاستعادة ولم تتغيّر القاعدة الحالية: " + ex.Message;
            // decided by the files, not by the last written step: was the previous database touched?
            bool moved = File.Exists(j.Aside) || (!File.Exists(pending) && File.Exists(dbPath) && j.Phase != Prepared && j.Phase != Validated);
            if (!moved)
            {
                TryDelete(JournalPath(dbPath));
                return "تعذّرت الاستعادة ولم تتغيّر القاعدة الحالية (ما زالت معلّقة): " + ex.Message;
            }
            return RollBack(dbPath, j) + " السبب: " + ex.Message;
        }
        int kept = Directory.Exists(j!.Quarantine) ? Directory.GetFiles(j.Quarantine).Length : 0;
        TryDelete(JournalPath(dbPath));
        try { Directory.Delete(dir, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return "تمت استعادة النسخة الاحتياطية المحدَّدة. القاعدة السابقة محفوظة في: " + j.Aside +
            (kept > 0 ? $" — وعُزلت {kept} ملفات استعادة محلية تخصّها (لم تُدخَل في القاعدة المستعادة) في: {j.Quarantine}" : "");
    }

    private static void ValidateStaged(string dir, string pending)
    {
        var (schema, rows) = Inspect(pending, integrity: true);
        if (schema < 1 || !rows.ContainsKey("schema_migrations")) throw new InvalidOperationException("الملف المجهّز ليس قاعدة بيانات للبرنامج");
        if (schema > SqliteMigrator.LatestVersion) throw new InvalidOperationException("النسخة أحدث من البرنامج");
        VerifyStagedFiles(Path.Combine(dir, ManifestCopy), Path.Combine(dir, "recovery"));
    }
    private static void VerifyStagedFiles(string manifest, string folder)
    {
        if (!File.Exists(manifest)) return;
        foreach (var x in JsonSerializer.Deserialize<RecoveryEntry[]>(File.ReadAllText(manifest)) ?? Array.Empty<RecoveryEntry>())
        {
            string f = Path.Combine(folder, x.Name);
            if (!File.Exists(f) || !string.Equals(Hex(File.ReadAllBytes(f)), x.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("ملف استعادة ناقص أو معدَّل: " + x.Name);
        }
    }
    private static void VerifyApplied(string dbPath, string dir)
    {
        Inspect(dbPath, integrity: true);
        VerifyStagedFiles(Path.Combine(dir, ManifestCopy), DbDir(dbPath));
    }

    /// <summary>Merges the log into the current database. A database too damaged for that is moved aside with its log untouched.</summary>
    private static void CheckpointCurrent(string dbPath)
    {
        if (!File.Exists(dbPath)) return;
        try
        {
            using var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = dbPath, Mode = SqliteOpenMode.ReadWrite, Pooling = false }.ConnectionString);
            c.Open(); using var q = c.CreateCommand(); q.CommandText = "PRAGMA wal_checkpoint(TRUNCATE)";
            using var r = q.ExecuteReader();
            if (r.Read() && r.GetInt64(0) != 0) throw new InvalidOperationException("قاعدة البيانات الحالية مستعملة من برنامج آخر");
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode is 11 or 26) { }   // corrupt / not a database: this is why one restores
        finally { SqliteConnection.ClearAllPools(); }
    }

    /// <summary>Puts the previous database and its files back. When that fails too, production stays closed.</summary>
    private static string RollBack(string dbPath, Journal j)
    {
        string dir = RestoreDir(dbPath), pending = Path.Combine(dir, "pending.sqlite");
        try
        {
            WriteJournal(dbPath, j with { Phase = RollbackRequired });
            SqliteConnection.ClearAllPools();
            if (File.Exists(j.Aside))
            {
                Directory.CreateDirectory(dir);
                if (File.Exists(dbPath)) File.Move(dbPath, pending, true);   // the restored copy waits again
                TryDelete(dbPath + "-wal"); TryDelete(dbPath + "-shm");       // they belong to the copy just removed
                File.Move(j.Aside, dbPath);
                foreach (var suffix in new[] { "-wal", "-shm" }) if (File.Exists(j.Aside + suffix)) File.Move(j.Aside + suffix, dbPath + suffix, true);
            }
            else if (!j.HadDatabase && File.Exists(dbPath)) File.Move(dbPath, pending, true);
            else if (j.HadDatabase && !File.Exists(dbPath)) throw new InvalidOperationException("القاعدة السابقة غير موجودة في مكانها المتوقع");
            foreach (var f in LocalStateFiles(DbDir(dbPath))) File.Delete(f);
            if (Directory.Exists(j.Quarantine))
                foreach (var f in Directory.GetFiles(j.Quarantine)) File.Copy(f, Path.Combine(DbDir(dbPath), Path.GetFileName(f)), true);
            SqlitePlantStore.RestoreOwnSeals(dbPath);
            TryDelete(JournalPath(dbPath));
            return "تعذّرت الاستعادة وأُعيدت الحالة السابقة كما كانت (ما زالت النسخة معلّقة ويمكن إلغاؤها).";
        }
        catch (Exception ex) when (IsRestoreFailure(ex)) { throw Blocked(dbPath, j, ex); }
    }

    private static RestoreBlockedException Blocked(string dbPath, Journal? j, Exception? inner) => new(
        "استعادة غير مكتملة ولا يمكن إتمامها أو التراجع عنها تلقائياً. لن يُفتح البرنامج حتى لا تُنشأ قاعدة فارغة.\n" +
        "القاعدة السابقة: " + (j?.Aside ?? DefaultDir(dbPath)) + "\nملفات الاستعادة: " + (j?.Quarantine ?? Path.Combine(DbDir(dbPath), "recovery-quarantine")) +
        "\nسجلّ العملية: " + JournalPath(dbPath) + (inner is null ? "" : "\nالخطأ: " + inner.Message), inner);
}
