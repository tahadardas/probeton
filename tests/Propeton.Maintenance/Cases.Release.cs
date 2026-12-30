using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Propeton.Desktop.ViewModels;
using Propeton.Infrastructure.Database;
using Propeton.Infrastructure.Recovery;

static partial class Cases
{
    // ---------- 0.10.59: installer ----------
    static string RepoRoot()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !File.Exists(Path.Combine(d.FullName, "Directory.Build.props"))) d = d.Parent;
        return d?.FullName ?? throw new Exception("repository root not found");
    }
    static (int Exit, string Out) Installer(params string[] more)
    {
        var p = new ProcessStartInfo("powershell.exe") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", Path.Combine(RepoRoot(), "scripts", "Build-Installer.ps1"), "-ValidateOnly" }.Concat(more)) p.ArgumentList.Add(a);
        using var run = Process.Start(p)!;
        var err = run.StandardError.ReadToEndAsync(); var text = run.StandardOutput.ReadToEnd() + err.Result; run.WaitForExit();
        return (run.ExitCode, text);
    }
    static string Line(string text, string key) => text.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith(key + "=", StringComparison.Ordinal))?[(key.Length + 1)..] ?? "";

    public static void T23()
    {
        var (exit, text) = Installer(); T.Equal(0, exit, "validate: " + text);
        string v = Line(text, "version");
        T.True(Line(text, "publish").EndsWith(@"artifacts\publish\win-x64\" + v, StringComparison.Ordinal), "publish folder carries the version");
        T.True(Line(text, "setup").EndsWith($@"INSTALLEREND\PropetonNext-Setup-{v}.exe", StringComparison.Ordinal), "setup name");
        T.Equal(v, typeof(RunSummary).Assembly.GetName().Version!.ToString(3), "the program is built with the same version");
        var script = File.ReadAllText(Path.Combine(RepoRoot(), "scripts", "Build-Installer.ps1"));
        T.True(script.Contains("-o $publishDir") && script.Contains("\"/DSrcDir=$publishDir\""), "the folder published to is the folder packed");
    }

    public static void T24()
    {
        var (_, ok) = Installer(); string sums = Line(ok, "setup") + ".sha256.txt"; bool had = File.Exists(sums);
        var other = Installer("-CheckExe", Path.Combine(Environment.SystemDirectory, "cmd.exe"));
        T.True(other.Exit != 0 && other.Out.Contains("Refusing to package"), "a program of another version is refused: " + other.Out);
        T.Equal(had, File.Exists(sums), "no checksum is written for it");
        var own = Installer("-CheckExe", typeof(RunSummary).Assembly.Location);
        T.Equal(0, own.Exit, "the matching program passes: " + own.Out);
    }

    // ---------- 0.10.59: backup and restore (the store's recovery files live next to the database) ----------
    static RecoveryFiles Beside(Rig r) => new(r.Dir);
    static string Unsaved(Rig r, int batch, string run) { var x = T.Rec(batch, 2m, 100m, run: run); var f = Beside(r); var path = f.UnsavedPath(x); f.Save(path, x); return Path.GetFileName(path); }
    static string FullBackup(Rig r) => BackupService.CreateFull(r.Store, BackupService.DefaultDir(r.Store.FilePath), 10, "manual", null, "test").File;
    static string[] LocalUnsaved(Rig r) => Directory.GetFiles(r.Dir, "unsaved_*.json").Select(f => Path.GetFileName(f)).Order().ToArray();
    static string[] Quarantined(Rig r) => Directory.Exists(Path.Combine(r.Dir, "recovery-quarantine"))
        ? Directory.GetFiles(Path.Combine(r.Dir, "recovery-quarantine"), "*.json", SearchOption.AllDirectories).Select(f => Path.GetFileName(f)).ToArray() : Array.Empty<string>();
    static string? Apply(Rig r, Action<string>? reached = null) { SqliteConnection.ClearAllPools(); return BackupService.ApplyPendingRestore(r.Store.FilePath, reached); }

    public static void T25()
    {
        using var r = new Rig();
        var a = Unsaved(r, 1, "run-a"); var b = Unsaved(r, 2, "run-a");
        var zip = FullBackup(r);
        var m = BackupService.ReadManifest(zip)!;
        T.True(!string.IsNullOrEmpty(m.BackupId), "identity");
        T.Equal(2, m.Recovery!.Length, "both waiting records");
        T.True(m.Recovery.Select(x => x.Name).Order().SequenceEqual(new[] { a, b }.Order()), "names");
        T.True(m.Recovery.All(x => x.Bytes > 0 && x.Sha256.Length == 64 && x.RunKey == "run-a" && x.BatchNo is 1 or 2), "size, hash, run and batch");
        T.True(BackupService.Verify(zip).Ok, "whole");
        using (var z = ZipFile.Open(zip, ZipArchiveMode.Update)) { z.GetEntry("recovery/" + a)!.Delete(); using var w = new StreamWriter(z.CreateEntry("recovery/" + a).Open()); w.Write("{}"); }
        T.True(!BackupService.Verify(zip).Ok, "a changed waiting record is detected");
    }

    public static void T26()
    {
        using var r = new Rig();
        Save(r, T.Rec(1, 2m, 100m));
        var own = Unsaved(r, 2, "run-a"); var zip = FullBackup(r);
        File.Delete(Path.Combine(r.Dir, own));
        var foreign = Unsaved(r, 7, "run-b"); File.WriteAllText(Path.Combine(r.Dir, "run_state.json"), "{}");
        BackupService.StageRestore(zip, r.Store.FilePath);
        var note = Apply(r)!;
        T.True(note.StartsWith("تمت"), note);
        T.True(LocalUnsaved(r).SequenceEqual(new[] { own }), "only the backup's own waiting record is back");
        T.True(Quarantined(r).Contains(foreign) && Quarantined(r).Contains("run_state.json"), "the other database's files are kept aside");
        T.True(!File.Exists(Path.Combine(r.Dir, "run_state.json")), "no old order comes back");
        T.Equal(1, r.Records.Count, "nothing was imported by the restore");
    }

    public static void T27()
    {
        using var r = new Rig();
        Save(r, T.Rec(1, 2m, 100m));
        var zip = FullBackup(r);
        using (var z = ZipFile.Open(zip, ZipArchiveMode.Update))
        {   // the manifest as 0.10.58 wrote it
            var e = z.GetEntry("manifest.json")!; string text; using (var read = new StreamReader(e.Open())) text = read.ReadToEnd();
            var old = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(text)!; old.Remove("BackupId"); old.Remove("Recovery");
            e.Delete(); using var w = new StreamWriter(z.CreateEntry("manifest.json").Open()); w.Write(JsonSerializer.Serialize(old));
        }
        T.True(BackupService.ReadManifest(zip)!.Recovery is null && BackupService.Verify(zip).Ok, "an old backup still verifies");
        var local = Unsaved(r, 9, "run-b");
        BackupService.StageRestore(zip, r.Store.FilePath);
        T.True(Apply(r)!.StartsWith("تمت"), "restored");
        T.Equal(0, LocalUnsaved(r).Length, "a local file is not assumed to belong to it");
        T.True(Quarantined(r).Contains(local), "and is not lost");
        T.Equal(1, r.Records.Count, "nor silently imported");
    }

    /// <summary>A backup with one record, then a second record and a waiting file that belong to the present state.</summary>
    static (Rig Rig, string Waiting) Staged()
    {
        var r = new Rig();
        Save(r, T.Rec(1, 2m, 100m)); var zip = FullBackup(r);
        Save(r, T.Rec(2, 2m, 100m)); var waiting = Unsaved(r, 3, "run-1");
        BackupService.StageRestore(zip, r.Store.FilePath);
        return (r, waiting);
    }

    public static void T28()
    {
        var (r, waiting) = Staged(); using var _ = r;
        var note = Apply(r, phase => { if (phase == BackupService.DatabaseSwapped) throw new IOException("injected"); })!;
        T.True(!note.StartsWith("تمت") && note.Contains("أُعيدت الحالة السابقة"), "never reported as done: " + note);
        T.Equal(2, r.Records.Count, "the previous database is back");
        T.True(LocalUnsaved(r).SequenceEqual(new[] { waiting }), "with its waiting record");
        T.True(!BackupService.HasUnfinishedRestore(r.Store.FilePath) && BackupService.HasFailedRestore(r.Store.FilePath), "kept for the user to decide, nothing half done");
    }

    private sealed class PowerCut : Exception { }

    public static void T29()
    {
        foreach (var at in new[] { BackupService.PreviousStateSecured, BackupService.DatabaseSwapped })
        {
            var (r, waiting) = Staged(); using var _ = r;
            try { Apply(r, phase => { if (phase == at) throw new PowerCut(); }); throw new Exception("not interrupted"); } catch (PowerCut) { }
            T.True(BackupService.HasUnfinishedRestore(r.Store.FilePath), "journal left at " + at);
            BackupService.CancelPendingRestore(r.Store.FilePath);
            var note = Apply(r)!;   // the next start
            T.True(note.StartsWith("تمت"), at + ": " + note);
            T.Equal(1, r.Records.Count, at + ": the restored database, once");
            T.Equal(0, LocalUnsaved(r).Length, at + ": the replaced state's file is not imported");
            T.True(Quarantined(r).Contains(waiting), at + ": it is kept");
            T.True(!BackupService.HasUnfinishedRestore(r.Store.FilePath) && Apply(r) is null, at + ": nothing left to do");
        }
    }
}
