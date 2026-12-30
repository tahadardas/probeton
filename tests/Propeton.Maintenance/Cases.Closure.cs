using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Data.Sqlite;
using Propeton.Desktop.Views;
using Propeton.Domain;
using Propeton.Infrastructure.Database;
using Propeton.Infrastructure.Reports;

static partial class Cases
{
    static object? Call(object on, string name, params object[] args) =>
        on.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(on, args);
    /// <summary>Runs the dispatcher until the condition holds; the guard keeps a deadlock from hanging the run.</summary>
    static void Pump(Func<bool> until, string what)
    {
        var watch = Stopwatch.StartNew();
        while (!until())
        {
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, () => frame.Continue = false);
            Dispatcher.PushFrame(frame);
            if (watch.Elapsed.TotalSeconds > 8) throw new Exception("blocked: " + what);
        }
    }
    static void Sql(string file, string sql)
    {
        using var c = new SqliteConnection($"Data Source={file};Pooling=False"); c.Open();
        using var q = c.CreateCommand(); q.CommandText = sql; q.ExecuteNonQuery();
    }
    static string PendingFile(Rig r, string name = "pending.sqlite") => Path.Combine(r.Dir, "restore", name);

    // ---------- 0.10.61: restore ----------
    public static void T48()
    {
        Styled();
        var before = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        try
        {
            using var r = new Rig();
            Save(r, T.Rec(1, 2m, 100m)); FullBackup(r);
            var gate = new TaskCompletionSource<bool>(); int calls = 0;
            async Task<BackupResult?> Backup(string why)
            {
                calls++;
                bool works = await gate.Task;   // resumes on the dispatcher, as the real backup does
                return works ? await Task.Run(() => (BackupResult?)BackupService.CreateFull(r.Store, BackupService.DefaultDir(r.Store.FilePath), 10, why, null, "test")) : null;
            }
            var view = new BackupView(r.Store, r.Store.FilePath, Backup, () => "", () => "", () => { }, () => { }) { Confirm = (title, _) => title != "تطبيق الاستعادة" };
            view.Reload(); Field<DataGrid>(view, "_grid").SelectedIndex = 0;
            var button = Field<Button>(view, "_btnRestore");
            foreach (var works in new[] { false, true })
            {
                gate = new(); calls = 0;
                var task = (Task)Call(view, "RestoreSelectedAsync")!;
                Pump(() => calls == 1, "safety backup not asked");
                bool handled = false; Dispatcher.CurrentDispatcher.BeginInvoke(() => handled = true); Pump(() => handled, "messages");
                T.True(!task.IsCompleted && view.Restoring && !button.IsEnabled, "waiting with the window alive");
                T.True(((Task)Call(view, "RestoreSelectedAsync")!).IsCompleted && calls == 1, "a second press does nothing");
                gate.SetResult(works); Pump(() => task.IsCompleted, "restore never finished"); task.GetAwaiter().GetResult();
                T.Equal(works, BackupService.HasPendingRestore(r.Store.FilePath), "staged only after a safety backup");
                T.True(!view.Restoring && button.IsEnabled, "buttons are back");
            }
        }
        finally { SynchronizationContext.SetSynchronizationContext(before); }
    }

    public static void T49()
    {
        var (r, waiting) = Staged(); using var _ = r;
        File.Copy(Database(r, SqliteMigrator.LatestVersion, "other.sqlite"), PendingFile(r), true);   // sound, but not the approved one
        var note = Apply(r)!;
        T.True(note.Contains(BackupService.StagedMismatch), note);
        T.Equal(2, r.Records.Count, "the working database is unchanged");
        T.True(LocalUnsaved(r).SequenceEqual(new[] { waiting }), "and its files");
        T.True(File.Exists(PendingFile(r)) && BackupService.HasFailedRestore(r.Store.FilePath) && Apply(r) is null, "kept, and not tried again");
    }

    public static void T50()
    {
        // a recovery list that belongs to another staging
        var (r, waiting) = Staged(); using var rig = r;
        File.WriteAllText(PendingFile(r, "restore-manifest.json"), "[ ]");
        T.True(!Apply(r)!.StartsWith("تمت") && r.Records.Count == 2 && LocalUnsaved(r).SequenceEqual(new[] { waiting }), "mixed staging is refused");
        // a failing new staging leaves the good one in place
        var (second, _) = Staged(); using var rig2 = second;
        var broken = Path.Combine(second.Dir, "broken.sqlite"); File.WriteAllText(broken, "not a database");
        try { BackupService.StageRestore(broken, second.Store.FilePath); throw new Exception("staged"); } catch (Exception ex) when (ex.Message != "staged") { }
        T.True(BackupService.HasPendingRestore(second.Store.FilePath) && !Directory.Exists(Path.Combine(second.Dir, "restore.building")), "the earlier staging stands");
        // staged the old way: no approved fingerprint
        File.WriteAllText(PendingFile(second, "pending.json"), "{\"source\":\"x.zip\",\"restoreId\":\"abc\"}");
        T.True(!BackupService.HasPendingRestore(second.Store.FilePath), "not waiting to be applied");
        var note = Apply(second)!;
        T.True(!note.StartsWith("تمت") && second.Records.Count == 2 && File.Exists(second.Store.FilePath), note);
        File.Delete(PendingFile(second, "pending.json"));
        T.True(!Apply(second)!.StartsWith("تمت") && second.Records.Count == 2 && File.Exists(PendingFile(second)), "a lone staged file is reported, not applied");
        T.True(Apply(second) is null && second.Records.Count == 2, "and only once");
    }

    static void Fail(Rig r) => Apply(r, phase => { if (phase == BackupService.DatabaseSwapped) throw new IOException("injected"); });

    public static void T51()
    {
        var (r, _) = Staged(); using var rig = r;
        Fail(r);
        Save(r, T.Rec(4, 2m, 100m));   // production goes on in the database that came back
        T.True(Apply(r) is null, "the failed copy is not applied again");
        T.Equal(3, r.Records.Count, "the new record stays");
        T.True(File.Exists(PendingFile(r)) && BackupService.HasFailedRestore(r.Store.FilePath), "and the copy is kept for review");
    }

    public static void T52()
    {
        Styled();
        var before = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        try
        {
            var (r, _) = Staged(); using var rig = r;
            Fail(r);
            Save(r, T.Rec(4, 2m, 100m));
            string Id() => JsonDocument.Parse(File.ReadAllText(PendingFile(r, "pending.json"))).RootElement.GetProperty("restoreId").GetString()!;
            var first = Id(); var safeties = new List<BackupResult>();
            async Task<BackupResult?> Backup(string why)
            {
                await Task.Yield();
                safeties.Add(BackupService.CreateFull(r.Store, BackupService.DefaultDir(r.Store.FilePath), 10, why, null, "test")); return safeties[^1];
            }
            var view = new BackupView(r.Store, r.Store.FilePath, Backup, () => "", () => "", () => { }, () => { }) { Confirm = (title, _) => title != "تطبيق الاستعادة" };
            var one = (Task)Call(view, "RetryAsync")!; var two = (Task)Call(view, "RetryAsync")!;
            Pump(() => one.IsCompleted && two.IsCompleted, "retry");
            T.True(safeties.Count == 1 && BackupService.ReadManifest(safeties[0].File)!.Rows["batch_consumption"] == 3, "one new safety backup, of the present state");
            T.True(BackupService.HasPendingRestore(r.Store.FilePath) && Id() != first, "staged again under a new identity");
            using (File.Open(PendingFile(r), FileMode.Open, FileAccess.Read, FileShare.None))
                T.True(!BackupService.CancelPendingRestore(r.Store.FilePath).Ok, "a cancel that could not happen is not reported as done");
            T.True(BackupService.CancelPendingRestore(r.Store.FilePath).Ok && !File.Exists(PendingFile(r)), "cancelled");
            T.Equal(3, r.Records.Count, "the working database is untouched");
        }
        finally { SynchronizationContext.SetSynchronizationContext(before); }
    }

    public static void T53()
    {
        using var r = new Rig();
        var good = Database(r, SqliteMigrator.LatestVersion, "good.sqlite");
        T.True(BackupService.Verify(good).Ok, "a whole database: " + string.Join(";", SchemaCheck.Missing(good)));
        var bad = Path.Combine(r.Dir, "bad.sqlite"); File.Copy(good, bad);
        Sql(bad, "DROP INDEX ux_consumption_run");
        var missing = SchemaCheck.Missing(bad);
        T.True(missing.Count == 1 && missing[0].Contains("ux_consumption_run"), string.Join(";", missing));
        var v = BackupService.Verify(bad);
        T.True(!v.Ok && v.Message == SchemaCheck.Rejected, "integrity_check passes, the structure does not: " + v.Message);
        T.True(BackupService.Verify(Database(r, 12, "old.sqlite")).Ok, "a version that never had the index");
        var gap = Path.Combine(r.Dir, "gap.sqlite"); File.Copy(good, gap); Sql(gap, "DELETE FROM schema_migrations WHERE version=7");
        T.True(!BackupService.Verify(gap).Ok, "a gap in the migrations");
    }
    // ---------- 0.10.61: reports ----------
    public static void T54()
    {
        using var r = new Rig();
        var day1 = new DateTimeOffset(new DateTime(2026, 10, 1, 0, 0, 0, DateTimeKind.Local));
        void Add(int? order, int batch, int day, string status = "COMPLETE")
        {
            var at = day1.AddDays(day - 1).AddHours(8 + batch);
            int id = r.Store.SaveConsumption(T.Rec(batch, 2m, 100m + day, status, run: $"{order}-{batch}-{day}") with { StartedUtc = at, EndedUtc = at.AddMinutes(5) });
            if (order is { } o) r.Query($"PRAGMA foreign_keys=OFF; UPDATE batch_consumption SET live_batch_id={o} WHERE id={id}");
        }
        Add(1, 1, 1, "INCOMPLETE"); Add(1, 1, 46); Add(1, 2, 1); Add(2, 1, 46); Add(null, 1, 1); Add(3, 1, 20);
        var new_ = SqlitePlantStore.RelatedSegmentsSql;
        var old = new_.Replace("AND b.live_batch_id IS NOT NULL AND b.batch_no>0", "");
        List<string> Read(string sql, int column)
        {
            using var c = new SqliteConnection($"Data Source={r.Store.FilePath};Pooling=False"); c.Open();
            using var q = c.CreateCommand(); q.CommandText = sql;
            q.Parameters.AddWithValue("$f", day1.ToUniversalTime().ToString("O")); q.Parameters.AddWithValue("$t", day1.AddDays(1).ToUniversalTime().ToString("O"));
            using var x = q.ExecuteReader(); var l = new List<string>(); while (x.Read()) l.Add(Convert.ToString(x.GetValue(column))!); return l;
        }
        const string Ids = "SELECT id FROM wanted ORDER BY id";
        T.True(Read(old + Ids, 0).SequenceEqual(Read(new_ + Ids, 0)), "same records as before");
        const string Query = "SELECT * FROM batch_consumption b WHERE b.id IN (SELECT id FROM wanted) ORDER BY started_at";
        var was = Read("EXPLAIN QUERY PLAN " + old + Query, 3); var now = Read("EXPLAIN QUERY PLAN " + new_ + Query, 3);
        Console.WriteLine("  plan before: " + string.Join(" | ", was)); Console.WriteLine("  plan after:  " + string.Join(" | ", now));
        T.True(now.Any(x => x.Contains("SEARCH b") && x.Contains("ux_consumption_live_batch_segment")), "the existing index is used");
        var loaded = r.Store.LoadConsumptionForPeriodWithRelatedSegments(day1, day1.AddDays(1));
        T.True(loaded.Select(x => x.DbId).Order().Select(x => x.ToString()).SequenceEqual(Read(new_ + Ids, 0)) && loaded.Count == 4, "no duplicates, the lone record kept");
        var all = r.Records.ToDictionary(x => x.DbId);
        T.True(loaded.All(x => x.Items.SequenceEqual(all[x.DbId].Items)), "each with its own materials");
    }

    public static void T55()
    {
        Styled();
        using var r = new Rig();
        DateTime a = new(2026, 11, 1), b = new(2026, 11, 20);
        int i = 0;
        foreach (var (day, recipe) in new[] { (a, "FIRST"), (b, "SECOND") })
        {
            var at = new DateTimeOffset(DateTime.SpecifyKind(day.AddHours(9), DateTimeKind.Local));
            r.Store.SaveConsumption(T.Rec(++i, 2m, 100m, run: "p" + i) with { Recipe = recipe, StartedUtc = at, EndedUtc = at.AddMinutes(3) });
        }
        var view = new ReportsView(r.Store, new SettingsService(r.Store));
        DatePicker from = Field<DatePicker>(view, "_from"), to = Field<DatePicker>(view, "_to");
        from.SelectedDate = a; to.SelectedDate = a; view.Show("production");
        T.True(ReportService.ToCsv(view.ForOutput()!.Table).Contains("FIRST"), "first period");
        from.SelectedDate = b; to.SelectedDate = b;   // not refreshed by hand
        var output = view.ForOutput()!;
        foreach (var text in new[] { ReportService.ToCsv(output.Table), ReportService.ToHtml(output.Table, "p", output.Period) })
            T.True(text.Contains("SECOND") && !text.Contains("FIRST"), "the data of the dates shown");
        T.True(output.Period.Contains("2026-11-20") && !output.Period.Contains("2026-11-01"), output.Period);
        from.SelectedDate = b.AddDays(1);
        T.True(view.ForOutput() is null && Field<DataGrid>(view, "_grid").Items.Count == 0, "a period that cannot be: nothing to print");
        from.SelectedDate = b;
        Call(view, "ShowCompensations"); view.Refresh();
        T.True(view.ForOutput()!.Table.Title.Contains("تعويضات"), "refreshing keeps the compensation report");
    }

    public static void T56()
    {
        Styled();
        var values = new[] { "10.00", "2.00", "—", "1,250.50", "-3.00", "100.00", "5.00" };
        var rows = values.Select((v, i) => new[] { "n" + i, v, $"2026-{12 - i:00}-01 08:00" }).ToList();
        var total = new[] { "المجموع", "1,364.50", "" };
        var grid = new DataGrid();
        ReportGrid.Fill(grid, new ReportTable("t", new[] { "a", "b", "c" }, rows, total) { Kinds = "TND" });
        string[] Column(int c, ListSortDirection d) { ReportGrid.Sort(grid, c, d); return grid.Items.Cast<string[]>().Select(x => x[c]).ToArray(); }
        T.Equal("-3.00|2.00|5.00|10.00|100.00|1,250.50|—|1,364.50", string.Join("|", Column(1, ListSortDirection.Ascending)), "ascending");
        T.Equal("1,250.50|100.00|10.00|5.00|2.00|-3.00|—|1,364.50", string.Join("|", Column(1, ListSortDirection.Descending)), "descending");
        var dates = Column(2, ListSortDirection.Ascending);
        T.True(dates[0].StartsWith("2026-06") && dates[^2].StartsWith("2026-12") && ReferenceEquals(grid.Items[^1], total), "by date, totals last");
        T.Equal(8, grid.Items.Count, "the totals row once");

        using var r = new Rig();
        var start = new DateTimeOffset(new DateTime(2026, 12, 1, 9, 0, 0, DateTimeKind.Local));
        foreach (var (name, m3, i) in new[] { ("أحمد", 5m, 0), ("محمد", 12m, 1), ("خالد", 8m, 2) })
            r.Store.SaveConsumption(T.Rec(i + 1, m3, 100m, run: "s" + i) with { Customer = name, StartedUtc = start.AddMinutes(i), EndedUtc = start.AddMinutes(i + 1) });
        var view = new ReportsView(r.Store, new SettingsService(r.Store));
        Field<DatePicker>(view, "_from").SelectedDate = start.Date; Field<DatePicker>(view, "_to").SelectedDate = start.Date;
        view.Show("production");
        var g = Field<DataGrid>(view, "_grid");
        ReportGrid.Sort(g, 2, ListSortDirection.Descending);
        var shown = g.Items.Cast<string[]>().ToList();
        T.Equal("12.00|8.00|5.00", string.Join("|", shown.Take(3).Select(x => x[2])), "by quantity");
        T.Equal("محمد", view.SlipFor(shown[0])!.Customer, "its own slip");
        T.True(view.SlipFor(shown[^1]) is null && shown[^1][0] == "المجموع", "no slip for the totals");
    }

    // ---------- 0.10.61: choosing cases ----------
    public static void T57()
    {
        var known = Registry.All.Keys.ToArray();
        IReadOnlyList<string>? Pick(string v) => Selection.Resolve(v, known, out _);
        var mine = Enumerable.Range(48, 10).Select(n => $"T{n}").ToArray();
        T.True(mine.All(known.Contains) && known.Length == known.Distinct().Count(), "registered once");
        T.True(Pick("maintenance-0.10.61")!.SequenceEqual(mine), "exactly T48 to T57");
        foreach (var (version, from, to) in new[] { ("0.10.57", 1, 16), ("0.10.58", 17, 22), ("0.10.59", 23, 39), ("0.10.60", 40, 47) })
            T.True(Pick("maintenance-" + version)!.SequenceEqual(Enumerable.Range(from, to - from + 1).Select(n => $"T{n:00}")), version);
        T.True(Pick("T99") is null && Pick("") is null, "unknown and empty");
        T.True(Pick("T48")!.Count == 1 && Pick("T48,T48")!.Count == 1, "one, once");
    }
}
