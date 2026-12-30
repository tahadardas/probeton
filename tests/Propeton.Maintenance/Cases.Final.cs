using System.ComponentModel;
using System.Windows.Controls;
using Microsoft.Data.Sqlite;
using Propeton.Desktop.Views;
using Propeton.Domain;
using Propeton.Infrastructure.Database;
using Propeton.Infrastructure.Reports;

static partial class Cases
{
    // ---------- 0.10.60: restore ----------
    static void StopAt(Rig r, string phase)
    {
        try { Apply(r, reached => { if (reached == phase) throw new PowerCut(); }); throw new Exception("not interrupted at " + phase); } catch (PowerCut) { }
    }

    public static void T40()
    {
        var (r, waiting) = Staged(); using var _ = r;
        StopAt(r, BackupService.PreviousStateSecured);
        File.Delete(Path.Combine(r.Dir, "restore", "pending.sqlite"));
        var note = Apply(r)!;
        T.True(!note.StartsWith("تمت") && note.Contains("لم تتغيّر"), "no false success: " + note);
        T.Equal(2, r.Records.Count, "the current database stays");
        T.True(LocalUnsaved(r).SequenceEqual(new[] { waiting }), "its waiting file stays, nothing is mixed in");
        T.True(Quarantined(r).Contains(waiting), "and the copy is kept");
        T.True(Directory.GetFiles(BackupService.DefaultDir(r.Store.FilePath), "*.zip").Length == 1 && !BackupService.HasUnfinishedRestore(r.Store.FilePath), "the backup can be staged again");

        // neither the staged file nor the database is there: closed, never an empty database in its place
        var (gone, _) = Staged(); using var rig = gone;
        StopAt(gone, BackupService.PreviousStateSecured);
        File.Delete(Path.Combine(gone.Dir, "restore", "pending.sqlite")); File.Delete(gone.Store.FilePath);
        try { throw new Exception("not blocked: " + Apply(gone)); } catch (RestoreBlockedException) { }
        T.True(!File.Exists(gone.Store.FilePath) && BackupService.HasUnfinishedRestore(gone.Store.FilePath), "the journal stays");
    }

    public static void T41()
    {
        var (r, _) = Staged(); using var rig = r;
        StopAt(r, BackupService.Completed);   // the journal could not be removed
        var made = Unsaved(r, 8, "after");
        Save(r, T.Rec(9, 2m, 100m, run: "after"));
        T.True(!BackupService.HasUnfinishedRestore(r.Store.FilePath), "a completed journal is not an unfinished restore");
        T.True(Apply(r) is null, "nothing is applied again");
        T.True(LocalUnsaved(r).SequenceEqual(new[] { made }), "the new waiting record survives");
        T.Equal(2, r.Records.Count, "the database is as it was");
        T.True(!File.Exists(Path.Combine(r.Dir, "restore_journal.json")), "only the litter is cleaned");
    }

    public static void T42()
    {
        foreach (var fail in new[] { false, true })
        {
            var (r, _) = Staged(); using var rig = r;
            string id = Path.Combine(r.Dir, "run_id.txt"), other = Path.Combine(r.Dir, "notes.txt");
            File.WriteAllText(id, "old-run"); File.WriteAllText(other, "mine");
            var note = Apply(r, phase => { if (fail && phase == BackupService.DatabaseSwapped) throw new IOException("injected"); })!;
            T.Equal(!fail, note.StartsWith("تمت"), note);
            T.True(File.Exists(other), "other text files are not touched");
            if (fail) T.Equal("old-run", File.ReadAllText(id), "undone: the identity is back");
            else
            {
                T.True(!File.Exists(id), "the replaced database's identity is not active");
                var kept = Directory.GetFiles(Path.Combine(r.Dir, "recovery-quarantine"), "run_id.txt", SearchOption.AllDirectories).Single();
                T.Equal("old-run", File.ReadAllText(kept), "it is kept");
            }
        }
    }

    /// <summary>A database as the migrations up to <paramref name="version"/> leave it.</summary>
    static string Database(Rig r, int version, string name)
    {
        var assembly = typeof(SqliteMigrator).Assembly; var file = Path.Combine(r.Dir, name);
        using var c = new SqliteConnection($"Data Source={file};Pooling=False"); c.Open();
        void Run(string sql) { using var q = c.CreateCommand(); q.CommandText = sql; q.ExecuteNonQuery(); }
        Run("CREATE TABLE schema_migrations(version INTEGER PRIMARY KEY, applied_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP)");
        foreach (var res in assembly.GetManifestResourceNames().Where(n => n.EndsWith(".sql")))
        {
            var last = res.Split('.')[^2];
            int v = last == "schema" ? 1 : int.Parse(last.Split('_')[0]);
            if (v > version) continue;
            using var s = new StreamReader(assembly.GetManifestResourceStream(res)!); Run(s.ReadToEnd()); Run($"INSERT OR IGNORE INTO schema_migrations(version) VALUES({v})");
        }
        return file;
    }

    public static void T43()
    {
        using var r = new Rig();
        Save(r, T.Rec(1, 2m, 100m)); var waiting = Unsaved(r, 3, "run-1");
        T.True(BackupService.Verify(Database(r, 12, "old.sqlite")).Ok, "a supported older structure is accepted");
        var broken = Database(r, SqliteMigrator.LatestVersion, "broken.sqlite");
        using (var c = new SqliteConnection($"Data Source={broken};Pooling=False")) { c.Open(); using var q = c.CreateCommand(); q.CommandText = "DROP TABLE batch_consumption_items"; q.ExecuteNonQuery(); }
        var v = BackupService.Verify(broken);
        T.True(!v.Ok && v.Message == SchemaCheck.Rejected, "refused: " + v.Message);
        T.True(SchemaCheck.Missing(broken).SequenceEqual(new[] { "batch_consumption_items" }), "and named");
        try { BackupService.StageRestore(broken, r.Store.FilePath); throw new Exception("staged"); } catch (InvalidOperationException) { }
        // the same refusal at apply time, when the staged file is not what was verified
        BackupService.StageRestore(FullBackup(r), r.Store.FilePath);
        Save(r, T.Rec(2, 2m, 100m));
        File.Copy(broken, Path.Combine(r.Dir, "restore", "pending.sqlite"), true);
        var note = Apply(r)!;
        T.True(!note.StartsWith("تمت"), note);
        T.Equal(2, r.Records.Count, "the current database stays");
        T.True(LocalUnsaved(r).SequenceEqual(new[] { waiting }), "with its files");
        T.True(SchemaCheck.Missing(broken).Count == 1, "nothing was created to hide it");
    }

    // ---------- 0.10.60: reports ----------
    public static void T44()
    {
        Styled();
        using var r = new Rig();
        var start = new DateTimeOffset(new DateTime(2026, 12, 1, 9, 0, 0, DateTimeKind.Local));
        foreach (var (name, m3, i) in new[] { ("أحمد", 5m, 0), ("محمد", 12m, 1), ("خالد", 8m, 2) })
            r.Store.SaveConsumption(T.Rec(i + 1, m3, 100m, run: "r" + i) with { Customer = name, StartedUtc = start.AddMinutes(i), EndedUtc = start.AddMinutes(i + 1) });
        var view = new ReportsView(r.Store, new SettingsService(r.Store));
        Field<DatePicker>(view, "_from").SelectedDate = start.Date; Field<DatePicker>(view, "_to").SelectedDate = start.Date;
        view.Show("production");
        var grid = Field<DataGrid>(view, "_grid");
        grid.Items.SortDescriptions.Add(new SortDescription("[2]", ListSortDirection.Descending));
        var rows = grid.Items.Cast<string[]>().ToList();
        var picked = rows.Single(x => x[2] == "12.00");
        T.True(rows.IndexOf(picked) != 1, "sorting moved the row");
        var record = view.SlipFor(picked)!;
        T.True(record.Customer == "محمد" && record.VolumeM3 == 12m, "the slip of that row: " + record.Customer);
        T.True(view.SlipFor(rows.Single(x => x[0] == "المجموع")) is null, "the totals row has none");
        view.Show("mtotals");
        T.True(view.SlipFor(picked) is null, "no old link after another report");
    }

    public static void T45()
    {
        using var r = new Rig();
        var day1 = new DateTimeOffset(new DateTime(2026, 10, 1, 0, 0, 0, DateTimeKind.Local));
        int Add(int? order, int batch, int day, string status = "COMPLETE")
        {
            var at = day1.AddDays(day - 1).AddHours(8 + batch);
            int id = r.Store.SaveConsumption(T.Rec(batch, 2m, 100m, status, run: $"{order}-{batch}-{day}") with { StartedUtc = at, EndedUtc = at.AddMinutes(5) });
            if (order is { } o) r.Query($"PRAGMA foreign_keys=OFF; UPDATE batch_consumption SET live_batch_id={o} WHERE id={id}");
            return id;
        }
        int stopped = Add(1, 1, 1, "INCOMPLETE"), finished = Add(1, 1, 46), second = Add(1, 2, 1), otherOrder = Add(2, 1, 46), unrelated = Add(3, 1, 20), panel = Add(null, 1, 1);
        var loaded = r.Store.LoadConsumptionForPeriodWithRelatedSegments(day1, day1.AddDays(1));
        T.True(loaded.Select(x => x.DbId).Order().SequenceEqual(new[] { stopped, finished, second, panel }.Order()), "related segments only: " + string.Join(",", loaded.Select(x => x.DbId)));
        T.Equal(4, loaded.Sum(x => x.Items.Count), "with their items");
        IReadOnlyList<ConsumptionRecord> Report(DateTimeOffset from, DateTimeOffset to) => ReportsView.Records(r.Store, "ptotals", true, GroupBy.Day, from, to);
        var first = Report(day1, day1.AddDays(1));
        T.True(ReportService.Counts(first) == (3, 3, 6m), "finished 45 days later, counted once on the day it started: " + ReportService.Counts(first));
        var later = Report(day1.AddDays(45), day1.AddDays(46));
        T.True(ReportService.Counts(later) == (1, 1, 2m) && otherOrder > 0 && unrelated > 0, "the same batch number of another order is its own: " + ReportService.Counts(later));
        var whole = Report(day1, day1.AddDays(60));
        T.Equal(10m, ReportService.Counts(whole).M3, "whole period");
        T.Equal(whole.Sum(x => x.VolumeM3), first.Sum(x => x.VolumeM3) + later.Sum(x => x.VolumeM3) + Report(day1.AddDays(19), day1.AddDays(20)).Sum(x => x.VolumeM3), "parts add up");
    }

    public static void T46()
    {
        var rows = Enumerable.Range(1, 5).Select(i => Pour(i, i, Local(2026, 12, 1, 8, i), i < 5 ? "COMPLETE" : "INCOMPLETE")).ToList();
        var order = ReportsView.Summary(ReportService.MergeByPour(rows), overTime: false);
        T.True(order.Contains("الطلبية كاملة): 1 ") && order.Contains("الجبلات: 5"), order);
        var time = ReportsView.Summary(ReportService.MergeByBatch(rows, Day(2026, 12, 1), Day(2026, 12, 2)), overTime: true);
        T.Equal("إجمالي الجبلات: 5 | المكتملة: 4 | المتوقفة: 1 | الكمية المنتجة: 8.00 م³", time, "batches");
        T.True(!time.Contains("صبّة") && !time.Contains("طلبية"), "not called orders");
        T.True(ReportsView.Summary(Array.Empty<ConsumptionRecord>(), true).Contains("جبلات"), "empty, over time");
    }

    // ---------- 0.10.60: choosing cases ----------
    public static void T47()
    {
        var known = Enumerable.Range(1, 47).Select(n => $"T{n:00}").ToArray();
        IReadOnlyList<string>? Pick(string v) => Selection.Resolve(v, known, out _);
        T.True(Pick("maintenance-0.10.59")!.SequenceEqual(known.Skip(22).Take(17)), "0.10.59 is T23 to T39");
        T.True(Pick("maintenance-0.10.60")!.SequenceEqual(known.Skip(39)), "0.10.60 is T40 to T47");
        T.Equal(Pick("maintenance-0.10.59,maintenance-0.10.60")!.Count, Pick("maintenance-0.10.59,maintenance-0.10.60,T39,T40")!.Count, "no duplicates");
        T.True(Pick("T39")!.SequenceEqual(new[] { "T39" }) && Pick("T40")!.SequenceEqual(new[] { "T40" }), "one alone");
        T.True(Pick("T99") is null, "unknown");
    }
}
