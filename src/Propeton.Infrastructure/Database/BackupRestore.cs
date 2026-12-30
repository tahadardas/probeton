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
        DatabaseSwapped = "DatabaseSwapped", RecoveryFilesApplied = "RecoveryFilesApplied", Verified = "Verified", RollbackRequired = "RollbackRequired",
        Completed = "Completed", RolledBack = "RolledBack";

    private sealed record Journal(string Phase, string Aside, string Quarantine, bool HadDatabase, string Source)
    {   // added in 0.10.60; a journal written before has none of them, and their absence proves nothing
        public string? RestoreId { get; init; }
        public string? BackupId { get; init; }
        public string? PreviousDatabaseSha256 { get; init; }
        public long PreviousDatabaseSize { get; init; }
        public string? ExpectedDatabaseSha256 { get; init; }
        public long ExpectedDatabaseSize { get; init; }
        public DateTimeOffset CreatedUtc { get; init; }
    }
    private sealed record Staged
    {   // pending.json; before 0.10.61 it had no approved fingerprint and no state, and such a staging is never applied by itself
        public string? source { get; init; }
        public string? sourcePath { get; init; }
        public string? restoreId { get; init; }
        public string? backupId { get; init; }
        public DateTimeOffset staged { get; init; }
        public string? approvedDatabaseSha256 { get; init; }
        public long approvedDatabaseSize { get; init; }
        public int approvedSchemaVersion { get; init; }
        public string? recoveryManifestSha256 { get; init; }
        public string? state { get; init; }
    }

    private static string JournalPath(string dbPath) => Path.Combine(DbDir(dbPath), JournalName);
    /// <summary>A journal left by a finished or undone restore is only litter; an unreadable one counts as unfinished.</summary>
    public static bool HasUnfinishedRestore(string dbPath)
    {
        if (!File.Exists(JournalPath(dbPath))) return false;
        try { var j = JsonSerializer.Deserialize<Journal>(File.ReadAllText(JournalPath(dbPath))); return j is null || !IsOver(j); }
        catch (Exception ex) when (IsRestoreFailure(ex)) { return true; }
    }
    // 0.10.59 had no Completed: it deleted the journal right after Verified, so a Verified one of its own means that deletion failed
    private static bool IsOver(Journal j) => j.Phase is Completed or RolledBack || (j.RestoreId is null && j.Phase == Verified);

    private static bool IsRecoveryName(string n) => n == Path.GetFileName(n) &&
        (n is "recovery_inflight.json" or "recovery_pending.json" || (n.StartsWith("unsaved_", StringComparison.Ordinal) && n.EndsWith(".json", StringComparison.Ordinal)));
    /// <summary>Files that describe the state of one database: they never stay next to another one.</summary>
    private static List<string> LocalStateFiles(string dir)
    {
        var files = Directory.GetFiles(dir, "*.json").Where(f => IsRecoveryName(Path.GetFileName(f)) || Path.GetFileName(f) == "run_state.json").ToList();
        string runId = Path.Combine(dir, "run_id.txt");   // the run identity of the replaced database; this one name, no other text file
        if (File.Exists(runId)) files.Add(runId);
        return files;
    }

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

    public const string PendingApproved = "PendingApproved", FailedAwaitingManualRetry = "FailedAwaitingManualRetry";
    public const string StagedMismatch = "تعذر تطبيق الاستعادة لأن النسخة المجهزة لا تطابق النسخة التي تم التحقق منها. لم تتغير قاعدة البيانات الحالية.";
    /// <summary>What waits in the restore folder. Only PendingApproved is ever applied without the user asking again.</summary>
    public enum StagedRestore { None, PendingApproved, NeedsDecision }

    /// <summary>Stages a verified backup; it replaces the live database only at the next program start (see <see cref="ApplyPendingRestore"/>).
    /// Everything is built aside from a private copy of the file, and becomes the staged restore only when complete.</summary>
    public static string StageRestore(string file, string dbPath)
    {
        if (HasUnfinishedRestore(dbPath)) throw new InvalidOperationException("توجد استعادة سابقة غير مكتملة: أعد تشغيل البرنامج أولاً.");
        string dir = RestoreDir(dbPath), building = dir + ".building", old = dir + ".old";
        if (Directory.Exists(building)) Directory.Delete(building, true);
        Directory.CreateDirectory(Path.Combine(building, "recovery"));
        try
        {
            string copy = Path.Combine(building, "source" + Path.GetExtension(file));
            File.Copy(file, copy);   // what is verified and what is staged are the same bytes, whatever happens to the original
            var v = Verify(copy); if (!v.Ok) throw new InvalidOperationException(v.Message);
            string pending = Path.Combine(building, "pending.sqlite");
            var names = new List<string>();
            if (file.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                using var z = ZipFile.OpenRead(copy);
                // backups made before 0.10.59 carried these two only
                foreach (var n in v.Manifest?.Recovery?.Select(x => x.Name) ?? new[] { "recovery_inflight.json", "recovery_pending.json" })
                    if (IsRecoveryName(n) && z.GetEntry(RecoveryFolder + n) is { } e) { e.ExtractToFile(Path.Combine(building, "recovery", n), true); names.Add(n); }
                z.GetEntry(SqliteEntry)!.ExtractToFile(pending, true);
            }
            else File.Copy(copy, pending);
            string approved = ShaOf(pending);
            if (file.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) && v.Manifest is { } m && !string.Equals(approved, m.SqliteSha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(StagedMismatch);
            var (schema, _) = Inspect(pending, integrity: true);
            SchemaCheck.ValidateRequiredSchema(pending);
            var listed = v.Manifest?.Recovery ?? names.Select(n =>
            {
                var bytes = File.ReadAllBytes(Path.Combine(building, "recovery", n));
                return new RecoveryEntry(n, bytes.LongLength, Hex(bytes), DateTime.UtcNow, null, null);
            }).ToArray();
            string manifest = Path.Combine(building, ManifestCopy);
            File.WriteAllText(manifest, JsonSerializer.Serialize(listed, Json));
            VerifyStagedFiles(manifest, Path.Combine(building, "recovery"));
            File.Delete(copy);
            WriteStaged(building, new Staged
            {
                source = Path.GetFileName(file), sourcePath = Path.GetFullPath(file), restoreId = Guid.NewGuid().ToString("N"), backupId = v.Manifest?.BackupId,
                staged = DateTimeOffset.UtcNow, approvedDatabaseSha256 = approved, approvedDatabaseSize = new FileInfo(pending).Length,
                approvedSchemaVersion = schema, recoveryManifestSha256 = ShaOf(manifest), state = PendingApproved,
            });
            // published last, in one rename; a good earlier staging stays until this one is complete
            if (Directory.Exists(old)) Directory.Delete(old, true);
            if (Directory.Exists(dir)) Directory.Move(dir, old);
            try { Directory.Move(building, dir); }
            catch (IOException) { if (Directory.Exists(old)) Directory.Move(old, dir); throw; }
        }
        finally { TryDeleteDirectory(building); }
        TryDeleteDirectory(old);
        return Path.Combine(dir, "pending.sqlite");
    }

    public static StagedRestore StagedState(string dbPath)
    {
        string dir = RestoreDir(dbPath);
        if (!File.Exists(Path.Combine(dir, "pending.sqlite"))) return StagedRestore.None;
        return ReadStaged(dir) is { state: PendingApproved, approvedDatabaseSha256: not null } ? StagedRestore.PendingApproved : StagedRestore.NeedsDecision;
    }
    /// <summary>A restore the next start will apply by itself.</summary>
    public static bool HasPendingRestore(string dbPath) => StagedState(dbPath) == StagedRestore.PendingApproved;
    /// <summary>A staged copy that failed, or was staged by an older version: nothing happens until the user decides.</summary>
    public static bool HasFailedRestore(string dbPath) => StagedState(dbPath) == StagedRestore.NeedsDecision;
    /// <summary>The backup the staged copy came from, to verify and stage it again; null when it is not there any more.</summary>
    public static string? StagedSource(string dbPath) => ReadStaged(RestoreDir(dbPath))?.sourcePath is { } p && File.Exists(p) ? p : null;

    public static (bool Ok, string Message) CancelPendingRestore(string dbPath)
    {
        // a restore under way is finished or undone at the start, not cancelled
        if (HasUnfinishedRestore(dbPath)) return (false, "لا يمكن الإلغاء: توجد استعادة غير مكتملة تُستكمل أو يُتراجع عنها عند تشغيل البرنامج.");
        string dir = RestoreDir(dbPath);
        try
        {
            File.Delete(Path.Combine(dir, "pending.json"));   // without it nothing is applied by itself, whatever happens to the rest
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
            return (true, "أُلغيت الاستعادة المعلّقة.");
        }
        catch (DirectoryNotFoundException) { return (true, "لا توجد استعادة معلّقة."); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return (false, "تعذّر إلغاء الاستعادة: " + ex.Message); }
    }

    private static void TryDeleteDirectory(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
    private static string ShaOf(string file) { using var s = File.OpenRead(file); return Convert.ToHexString(SHA256.HashData(s)); }
    private static void WriteStaged(string dir, Staged s)
    {
        string path = Path.Combine(dir, "pending.json"), tmp = path + ".tmp";
        using (var f = new FileStream(tmp, FileMode.Create, FileAccess.Write)) { JsonSerializer.Serialize(f, s); f.Flush(true); }
        File.Move(tmp, path, true);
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
            if (IsOver(j)) { CleanUp(dbPath, j); j = null; }   // never replayed; what was made since is left alone
            else if (j.Phase == RollbackRequired) return RollBack(dbPath, j);
        }
        if (j is null && !File.Exists(pending)) return null;
        var staged = ReadStaged(dir);
        if (j is null)
        {
            // an automatic attempt is made once: the approval is spent before anything is touched, so a failure needs no write to stay put
            if (staged is { state: FailedAwaitingManualRetry }) return null;
            bool approved = staged is { state: PendingApproved, approvedDatabaseSha256: not null };
            try { Directory.CreateDirectory(dir); WriteStaged(dir, (staged ?? new Staged()) with { state = FailedAwaitingManualRetry }); }
            catch (Exception ex) when (IsRestoreFailure(ex)) { return "تعذّرت الاستعادة ولم تتغيّر القاعدة الحالية: " + ex.Message; }
            if (!approved) return "توجد نسخة مجهّزة بلا بصمة معتمدة (من إصدار أقدم) ولم تُطبَّق. افتح «النسخ الاحتياطي» لإعادة التحقق منها أو إلغائها.";
        }
        else if (staged?.approvedDatabaseSha256 is not null && staged.restoreId != j.RestoreId && File.Exists(pending)) throw Blocked(dbPath, j, null);

        void Step(string phase)
        {
            var next = j! with { Phase = phase };
            WriteJournal(dbPath, next); j = next; reached?.Invoke(phase);
        }
        FileStream? guard = null;   // while held, nothing can write the current database between its fingerprint and its move
        try
        {
            if (j is null)
            {
                string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
                j = new Journal(Prepared, Path.Combine(DefaultDir(dbPath), "propeton-" + stamp + "-before-restore-replaced.sqlite"),
                    Path.Combine(DbDir(dbPath), "recovery-quarantine", stamp + "-" + Guid.NewGuid().ToString("N")[..4]), File.Exists(dbPath), staged?.source ?? "")
                { RestoreId = staged?.restoreId ?? Guid.NewGuid().ToString("N"), BackupId = staged?.backupId, CreatedUtc = DateTime.UtcNow };
                Step(Prepared);
            }
            bool swapped = false;
            if (j.Phase is Prepared or Validated)
            {
                if (!File.Exists(pending)) return Abandon(dbPath, j!, "الملف المجهّز غير موجود");
                try { ValidateStaged(dir, pending, staged); }
                catch (Exception ex) when (IsRestoreFailure(ex)) { return Abandon(dbPath, j!, ex.Message); }
                // the fingerprint approved when the user chose the backup, never that of whatever is in the folder now
                j = staged?.approvedDatabaseSha256 is { } sha
                    ? j with { ExpectedDatabaseSha256 = sha, ExpectedDatabaseSize = staged.approvedDatabaseSize }
                    : j with { ExpectedDatabaseSha256 = ShaOf(pending), ExpectedDatabaseSize = new FileInfo(pending).Length };
                Step(Validated);
                // a full copy of what is about to be replaced, before anything moves
                Directory.CreateDirectory(j.Quarantine);
                foreach (var f in LocalStateFiles(DbDir(dbPath))) File.Copy(f, Path.Combine(j.Quarantine, Path.GetFileName(f)), true);
                CheckpointCurrent(dbPath);
                if (File.Exists(dbPath))
                {
                    guard = Hold(dbPath);
                    j = j with { PreviousDatabaseSha256 = Sha(guard), PreviousDatabaseSize = guard.Length };
                }
                Step(PreviousStateSecured);
            }
            else if (j.Phase == PreviousStateSecured)
            {
                // What happened is read from the files themselves: a missing staged file alone proves nothing.
                bool moved = File.Exists(j.Aside);
                if (File.Exists(pending))
                {
                    if (j.ExpectedDatabaseSha256 is null) j = j with { ExpectedDatabaseSha256 = ShaOf(pending), ExpectedDatabaseSize = new FileInfo(pending).Length };
                    else if (!Matches(pending, j.ExpectedDatabaseSha256, j.ExpectedDatabaseSize)) throw Blocked(dbPath, j, null);
                    if (File.Exists(dbPath))
                    {
                        if (moved) throw Blocked(dbPath, j, null);
                        guard = Hold(dbPath);
                        if (j.PreviousDatabaseSha256 is not null && !Matches(guard, j.PreviousDatabaseSha256, j.PreviousDatabaseSize)) throw Blocked(dbPath, j, null);
                    }
                    else if (j.HadDatabase && !moved) throw Blocked(dbPath, j, null);
                }
                else if (j.HadDatabase && !moved)
                {
                    if (File.Exists(dbPath) && j.PreviousDatabaseSha256 is not null && !Matches(dbPath, j.PreviousDatabaseSha256, j.PreviousDatabaseSize)) throw Blocked(dbPath, j, null);
                    return Abandon(dbPath, j!, "الملف المجهّز اختفى قبل الاستبدال");
                }
                else if (moved && !File.Exists(dbPath)) return RollBack(dbPath, j);
                else if (moved && (j.ExpectedDatabaseSha256 is null || Matches(dbPath, j.ExpectedDatabaseSha256, j.ExpectedDatabaseSize))) swapped = true;
                else if (!j.HadDatabase && j.ExpectedDatabaseSha256 is not null && Matches(dbPath, j.ExpectedDatabaseSha256, j.ExpectedDatabaseSize)) swapped = true;
                else throw Blocked(dbPath, j, null);
            }
            else
            {   // the swap was verified and written down; the restored database may have changed legitimately since
                if (!File.Exists(dbPath) || File.Exists(pending) || (j.HadDatabase && !File.Exists(j.Aside))) throw Blocked(dbPath, j, null);
                swapped = true;
            }
            if (!swapped)
            {
                // the old database (and any log it could not merge) moves as a whole
                Directory.CreateDirectory(DefaultDir(dbPath));
                if (File.Exists(dbPath)) File.Move(dbPath, j.Aside);
                foreach (var suffix in new[] { "-wal", "-shm" })
                    if (File.Exists(dbPath + suffix)) File.Move(dbPath + suffix, j.Aside + suffix, true);
                File.Move(pending, dbPath);
            }
            guard?.Dispose(); guard = null;
            if (j.Phase == PreviousStateSecured)
            {
                if (j.ExpectedDatabaseSha256 is not null && !Matches(dbPath, j.ExpectedDatabaseSha256, j.ExpectedDatabaseSize))
                    throw new InvalidOperationException("القاعدة المستبدَلة لا تطابق النسخة المجهّزة");   // checked before anything changes it
                Step(DatabaseSwapped);
            }
            SqlitePlantStore.PermitReadoption(dbPath);
            foreach (var f in LocalStateFiles(DbDir(dbPath))) File.Delete(f);   // copied to the quarantine above
            string rec = Path.Combine(dir, "recovery");
            if (Directory.Exists(rec))
                foreach (var f in Directory.GetFiles(rec)) if (IsRecoveryName(Path.GetFileName(f))) File.Copy(f, Path.Combine(DbDir(dbPath), Path.GetFileName(f)), true);
            Step(RecoveryFilesApplied);
            VerifyApplied(dbPath, dir);
            Step(Verified);
            Step(Completed);   // durable before success is said: from here nothing is ever redone
        }
        catch (Exception ex) when (IsRestoreFailure(ex))
        {
            guard?.Dispose(); guard = null;
            if (j is null) return "تعذّرت الاستعادة ولم تتغيّر القاعدة الحالية: " + ex.Message;
            if (j.Phase != Completed)
            {
                // decided by the files, not by the last written step: was the previous database touched?
                if (!File.Exists(j.Aside) && (j.HadDatabase || File.Exists(pending) || !File.Exists(dbPath)))
                    return Abandon(dbPath, j!, ex.Message);
                return RollBack(dbPath, j) + " السبب: " + ex.Message;
            }
        }
        finally { guard?.Dispose(); }
        int kept = Directory.Exists(j!.Quarantine) ? Directory.GetFiles(j.Quarantine).Length : 0;
        CleanUp(dbPath, j);
        return "تمت استعادة النسخة الاحتياطية المحدَّدة. القاعدة السابقة محفوظة في: " + j.Aside +
            (kept > 0 ? $" — وعُزلت {kept} ملفات استعادة محلية تخصّها (لم تُدخَل في القاعدة المستعادة) في: {j.Quarantine}" : "");
    }

    /// <summary>Forgets a restore that moved nothing. Not when the database it should have left in place is gone, or is another one:
    /// opening the program then would create an empty database, or use an unknown one.</summary>
    private static string Abandon(string dbPath, Journal j, string why)
    {
        if (j.HadDatabase && !File.Exists(dbPath)) throw Blocked(dbPath, j, null);
        TryDelete(JournalPath(dbPath));
        return "تعذّرت الاستعادة ولم تتغيّر القاعدة الحالية: " + why + " — لن تُعاد المحاولة تلقائياً.";
    }

    private static Staged? ReadStaged(string dir)
    {
        try { return JsonSerializer.Deserialize<Staged>(File.ReadAllText(Path.Combine(dir, "pending.json"))); }
        catch (Exception ex) when (IsRestoreFailure(ex)) { return null; }
    }

    /// <summary>Removes what a finished (or undone) restore left behind. Failing to is not a failed restore. A restore staged since, under
    /// another identity, is not touched.</summary>
    private static void CleanUp(string dbPath, Journal j)
    {
        string dir = RestoreDir(dbPath);
        if (j.Phase != RolledBack && Directory.Exists(dir))
        {
            string? id = ReadStaged(dir)?.restoreId;
            if (!File.Exists(Path.Combine(dir, "pending.sqlite")) || (id is not null && id == j.RestoreId))
                try { Directory.Delete(dir, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        TryDelete(JournalPath(dbPath));
    }

    private static FileStream Hold(string file) => new(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
    private static string Sha(FileStream s) { s.Position = 0; return Convert.ToHexString(SHA256.HashData(s)); }
    private static bool Matches(FileStream s, string sha, long bytes) => s.Length == bytes && string.Equals(Sha(s), sha, StringComparison.OrdinalIgnoreCase);
    private static bool Matches(string file, string sha, long bytes) =>
        File.Exists(file) && new FileInfo(file).Length == bytes && string.Equals(Sha(file), sha, StringComparison.OrdinalIgnoreCase);

    private static void ValidateStaged(string dir, string pending, Staged? approved)
    {
        string manifest = Path.Combine(dir, ManifestCopy), folder = Path.Combine(dir, "recovery");
        if (approved?.approvedDatabaseSha256 is { } sha)
        {
            if (!Matches(pending, sha, approved.approvedDatabaseSize) || !File.Exists(manifest) || !string.Equals(ShaOf(manifest), approved.recoveryManifestSha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(StagedMismatch);
            var listed = (JsonSerializer.Deserialize<RecoveryEntry[]>(File.ReadAllText(manifest)) ?? Array.Empty<RecoveryEntry>()).Select(x => x.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (Directory.Exists(folder) && Directory.GetFiles(folder).Any(f => !listed.Contains(Path.GetFileName(f)))) throw new InvalidOperationException(StagedMismatch);
        }
        var (schema, _) = Inspect(pending, integrity: true);
        if (schema > SqliteMigrator.LatestVersion) throw new InvalidOperationException("النسخة أحدث من البرنامج");
        SchemaCheck.ValidateRequiredSchema(pending);
        VerifyStagedFiles(manifest, folder);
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
        SchemaCheck.ValidateRequiredSchema(dbPath);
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
            // the restored copy waits again; it is never written over an existing file
            void SetRestoredAside()
            {
                Directory.CreateDirectory(dir);
                File.Move(dbPath, File.Exists(pending) ? j.Aside + ".rejected" : pending, true);
                TryDelete(dbPath + "-wal"); TryDelete(dbPath + "-shm");   // they belong to the copy just removed
            }
            if (File.Exists(j.Aside))
            {
                if (File.Exists(dbPath)) SetRestoredAside();
                File.Move(j.Aside, dbPath);
                foreach (var suffix in new[] { "-wal", "-shm" }) if (File.Exists(j.Aside + suffix)) File.Move(j.Aside + suffix, dbPath + suffix, true);
            }
            else if (!j.HadDatabase) { if (File.Exists(dbPath)) SetRestoredAside(); }
            else if (!File.Exists(dbPath) || (j.PreviousDatabaseSha256 is not null && !Matches(dbPath, j.PreviousDatabaseSha256, j.PreviousDatabaseSize)))
                throw new InvalidOperationException("القاعدة السابقة غير موجودة في مكانها المتوقع");
            foreach (var f in LocalStateFiles(DbDir(dbPath))) File.Delete(f);
            if (Directory.Exists(j.Quarantine))
                foreach (var f in Directory.GetFiles(j.Quarantine)) File.Copy(f, Path.Combine(DbDir(dbPath), Path.GetFileName(f)), true);
            SqlitePlantStore.RestoreOwnSeals(dbPath);
            WriteJournal(dbPath, j with { Phase = RolledBack });
            TryDelete(JournalPath(dbPath));
            return "تعذّرت الاستعادة وأُعيدت الحالة السابقة كما كانت (النسخة محفوظة ولن تُعاد المحاولة تلقائياً: أعدها أو ألغها من «النسخ الاحتياطي»).";
        }
        catch (Exception ex) when (IsRestoreFailure(ex)) { throw Blocked(dbPath, j, ex); }
    }

    private static RestoreBlockedException Blocked(string dbPath, Journal? j, Exception? inner) => new(
        "استعادة غير مكتملة ولا يمكن تحديد حالتها أو إتمامها تلقائياً. لن يُفتح البرنامج حتى لا تُنشأ قاعدة فارغة، ولم يُحذف أي ملف.\n" +
        "القاعدة السابقة: " + (j?.Aside ?? DefaultDir(dbPath)) + "\nملفات الاستعادة: " + (j?.Quarantine ?? Path.Combine(DbDir(dbPath), "recovery-quarantine")) +
        "\nالنسخة المجهّزة: " + RestoreDir(dbPath) + "\nسجلّ العملية: " + JournalPath(dbPath) + (inner is null ? "" : "\nالخطأ: " + inner.Message), inner);
}
