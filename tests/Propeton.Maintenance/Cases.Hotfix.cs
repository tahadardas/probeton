using Propeton.Desktop.ViewModels;
using Propeton.Domain;

static partial class Cases
{
    // ---------- 0.10.58 ----------
    public static void T17()
    {
        using var s = new Scales(); var wall = At; T.Set(s.Rig.Vm, "ScaleWallClock", (Func<DateTimeOffset>)(() => wall));
        s.Draw(800, At);
        s.Now += 4_000; wall = At.AddSeconds(4);
        T.Equal(800, s.Draw(300, At.AddSeconds(-35)), "a sample 35 s older is not shown");
        T.True(s.Note.Contains("4 ث"), "nor does it reset the age: " + s.Note);
    }

    public static void T18()
    {
        using var s = new Scales(); var wall = At; T.Set(s.Rig.Vm, "ScaleWallClock", (Func<DateTimeOffset>)(() => wall));
        s.Draw(800, At);
        s.Now += 1_000; wall = At.AddHours(-1);   // one second passed, the computer's clock went back an hour
        T.Equal(800, s.Draw(300, At), "a sample from before the change is not trusted");
        s.Now += 1_000; wall = wall.AddSeconds(1);
        T.Equal(810, s.Draw(810, wall), "new samples are followed after the change");
        T.True(!s.Note.Contains("الركام"), "and are live: " + s.Note);
        T.Equal(810, s.Draw(300, wall.AddSeconds(-35)), "an older sample is still refused");
        T.Equal(0, s.Rig.Vm.StaleScales.Split('،').Count(x => x.Contains("السمنت") && x.Contains("منذ")), "the cement scale borrowed nothing");
    }

    public static void T39()
    {
        using var s = new Scales(); var wall = At; T.Set(s.Rig.Vm, "ScaleWallClock", (Func<DateTimeOffset>)(() => wall));
        s.Draw(800, At);
        s.Now += 1_000; wall = At.AddSeconds(1); var stamp = wall.AddSeconds(1);   // stamped slightly ahead of the clock
        s.Draw(810, stamp);
        s.Now += 4_000; wall = At.AddSeconds(5);                                   // the same reading drawn again
        T.Equal(810, s.Draw(810, stamp), "value");
        T.True(s.Note.Contains("4 ث"), "one sample is new only once, so its age runs: " + s.Note);
    }

    public static void T19()
    {
        using var r = new Rig();
        Save(r, T.Rec(1, 2m, 200m, "INCOMPLETE"));
        T.Equal(SaveOutcome.Conflict, Save(r, T.Rec(1, 2m, 260m) with { Recipe = "R2" }), "another recipe");
        var kept = r.Records.Single();
        T.True(kept.Recipe == "R1" && kept.Status == "INCOMPLETE" && kept.VolumeM3 == 2m, "the stored record stands");
        T.Equal(200m, Kg(r), "its materials too");
        T.Equal(1L, r.Count("SELECT COUNT(*) FROM audit_events WHERE event_type='BATCH_CONSUMPTION_CONFLICT' AND details LIKE '%\"Recipe\":\"R2\"%' AND details LIKE '%\"ActualKg\":260%'"), "the refused record is kept whole");
    }

    public static void T20()
    {
        using var r = new Rig();
        Save(r, T.Rec(1, 2.5m, 90m, "INCOMPLETE"));
        T.Equal(SaveOutcome.Updated, Save(r, T.Rec(1, 2m, 200m)), "same recipe, finished");
        T.Equal(2m, M3(r), "volume"); T.Equal(200m, Kg(r), "materials"); T.Equal(1, r.Records.Count, "records");
    }

    public static void T21()
    {
        var run = new RunSummary(new[] { 1 }, new[] { 3 }, "INCOMPLETE") { Conflicts = new[] { 2 } };
        var text = run.Describe();
        T.True(run.IsPartial && text.Contains("متعارضة للجبلة رقم 2") && text.Contains("المراجعة"), "warns and names the batch: " + text);
        T.True(!text.Contains("اكتمل") && !text.Contains("تم إنتاج") && !text.Contains("✓"), "claims nothing about production: " + text);
        T.True(text.Contains("بانتظار إعادة الحفظ: 3"), "the waiting record is still named: " + text);
        var two = new RunSummary(Array.Empty<int>(), Array.Empty<int>(), "") { Conflicts = new[] { 2, 4 } }.Describe();
        T.True(two.Contains("للجبلات رقم 2، 4"), "several: " + two);
    }

    public static void T22()
    {
        var known = Enumerable.Range(1, 22).Select(n => $"T{n:00}").ToArray();
        string? Pick(string value) => Selection.Resolve(value, known, out _) is { } p ? string.Join(" ", p) : null;
        T.Equal("T17", Pick("T17"), "one");
        T.Equal("T19 T17", Pick("T19, T17,T19"), "a list, each once");
        T.True(Pick("T99") is null && Pick("T17,T99") is null, "an unknown number refuses the whole list");
        T.True(Pick("") is null && Pick("T17,") is null, "empty is refused");
        T.Equal("T08 T09 T10", Pick("scale-freshness"), "old group");
        T.True(Selection.Groups["maintenance-0.10.57"].SequenceEqual(known.Take(16)), "the old release group has no new case");
        T.True(Selection.Groups["maintenance-0.10.58"].SequenceEqual(known.Skip(16)), "the new one has only the new cases");
    }
}
