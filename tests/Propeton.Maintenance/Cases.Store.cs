using Propeton.Domain;
using Propeton.Desktop.ViewModels;

static partial class Cases
{
    static decimal M3(Rig r) => r.Records.Sum(x => x.VolumeM3);
    static decimal Kg(Rig r) => r.Records.Sum(x => x.Items.Sum(i => i.ActualKg));
    static SaveOutcome Save(Rig r, ConsumptionRecord rec) { r.Store.StoreBatch(rec, out SaveOutcome o); return o; }

    // a combined crash record, then the trusted per-batch records of the same run
    public static void T01()
    {
        using var r = new Rig();
        var combined = T.Rec(1, 4m, 400m, "INCOMPLETE_CRASH_MULTI");
        Save(r, combined);
        Save(r, T.Rec(1, 2m, 200m, "INCOMPLETE_MULTI"));   // fewer kg than the combined one: still its replacement
        Save(r, T.Rec(2, 2m, 200m));
        T.Equal(4m, M3(r), "volume"); T.Equal(400m, Kg(r), "weights"); T.Equal(2, r.Records.Count, "records");
        // and the other way round: a combined record arriving after the split is not booked as batch 1
        T.Equal(SaveOutcome.KeptExisting, Save(r, combined), "late combined");
        T.Equal(4m, M3(r), "volume after late combined");
    }

    public static void T02()
    {
        using var r = new Rig();
        Save(r, T.Rec(1, 2m, 200m));
        Save(r, T.Rec(2, 2.5m, 80m, "INCOMPLETE_CRASH"));
        T.Equal(SaveOutcome.Updated, Save(r, T.Rec(2, 2m, 200m)), "the finished middle batch");
        Save(r, T.Rec(3, 2m, 200m));
        T.Equal(6m, M3(r), "volume"); T.Equal(600m, Kg(r), "weights"); T.Equal(3, r.Records.Count, "records");
    }

    public static void T03()
    {
        using var r = new Rig();
        Save(r, T.Rec(1, 2m, 200m));
        T.Equal(SaveOutcome.Duplicate, Save(r, T.Rec(1, 2m, 200m)), "identical record");
        T.Equal(2m, M3(r), "volume"); T.Equal(200m, Kg(r), "weights"); T.Equal(1, r.Records.Count, "records");
    }

    public static void T04()
    {
        using var r = new Rig();
        Save(r, T.Rec(1, 2m, 200m));
        T.Equal(SaveOutcome.Conflict, Save(r, T.Rec(1, 3m, 200m)), "same weights, another volume");
        T.Equal(2m, M3(r), "the stored volume stands");
        T.Equal(1L, r.Count("SELECT COUNT(*) FROM audit_events WHERE event_type='BATCH_CONSUMPTION_CONFLICT' AND details LIKE '%\"VolumeM3\":3%'"), "the refused record is kept whole");
    }

    static RunSummary Persist(Rig r, params ConsumptionRecord[] recs) { T.Call(r.Vm, "PersistRun", new object[] { recs }); return r.Vm.LastRun; }

    public static void T05()
    {
        using var r = new Rig();
        Save(r, T.Rec(2, 2m, 150m));
        var run = Persist(r, T.Rec(1, 2m, 200m), T.Rec(2, 2m, 200m), T.Rec(3, 2m, 200m));
        T.True(run.IsPartial && !run.Saved.Contains(2) && run.Saved.Count == 2, "batch 2 must not count as saved (saved " + string.Join(",", run.Saved) + ")");
        T.True(run.Describe().Contains("متعارضة") && run.Describe().Contains("2"), "message names the batch: " + run.Describe());
        T.True(r.Vm.CommandMessage.StartsWith("⚠") && !r.Vm.CommandMessage.Contains("✓"), "no success message: " + r.Vm.CommandMessage);
        T.Equal(550m, Kg(r), "stored weights");
        T.Equal(0, r.Files.Unsaved.Count, "a contradiction is not retried");
    }

    public static void T06()
    {
        using var r = new Rig();
        Persist(r, T.Rec(1, 2m, 200m));
        var run = Persist(r, T.Rec(1, 2m, 200m));
        T.True(!run.IsPartial && run.Saved.Count == 1, "a duplicate is a saved batch");
        T.Equal(200m, Kg(r), "weights"); T.Equal(1, r.Records.Count, "records");
    }

    public static void T07()
    {
        using var r = new Rig();
        r.Query("CREATE TRIGGER refuse BEFORE INSERT ON batch_consumption BEGIN SELECT RAISE(ABORT,'disk busy'); END");
        var run = Persist(r, T.Rec(1, 2m, 200m));
        T.True(run.IsPartial && run.Pending.Contains(1) && r.Files.Unsaved.Count == 1, "kept in a file while the database refuses");
        r.Query("DROP TRIGGER refuse");
        r.Vm.RestoreRecoveryRetryOnly(); r.Vm.RestoreRecoveryRetryOnly();
        T.True(!r.Vm.LastRun.IsPartial && r.Vm.LastRun.Saved.SequenceEqual(new[] { 1 }), "LastRun follows the retry: " + r.Vm.LastRun.Describe());
        T.Equal(200m, Kg(r), "weights counted once"); T.Equal(0, r.Files.Unsaved.Count, "nothing left");
    }
}
