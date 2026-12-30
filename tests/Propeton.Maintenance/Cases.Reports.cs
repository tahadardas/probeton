using Propeton.Desktop.Views;
using Propeton.Domain;
using Propeton.Infrastructure.Reports;

static partial class Cases
{
    // ---------- 0.10.59: reports over time ----------
    static DateTimeOffset Local(int y, int mo, int d, int h, int mi) => new(new DateTime(y, mo, d, h, mi, 0, DateTimeKind.Local));
    static ConsumptionRecord Pour(int id, int batch, DateTimeOffset start, string status = "COMPLETE", int order = 5) =>
        new(id, order, batch, start, start.AddMinutes(5), status, "R1", 2m, "c", "s", "t", "d", "1", 1, new[] { new ConsumptionItem("AGG", "ركام 1", 100m, 100m) });
    static DateTimeOffset Day(int y, int mo, int d) => Local(y, mo, d, 0, 0);
    static string[] Column(ReportTable t, int c) => t.Rows.Select(r => r[c]).ToArray();

    public static void T30()
    {
        var all = new[] { Pour(1, 1, Local(2026, 12, 1, 23, 50)), Pour(2, 2, Local(2026, 12, 1, 23, 56)), Pour(3, 3, Local(2026, 12, 2, 0, 3)),
            Pour(4, 4, Local(2026, 12, 2, 0, 9)), Pour(5, 5, Local(2026, 12, 2, 0, 15)) };
        var period = ReportService.MergeByBatch(all, Day(2026, 12, 1), Day(2026, 12, 3));
        var m3 = ReportService.PouredVolume(period, GroupBy.Day);
        T.True(Column(m3, 2).SequenceEqual(new[] { "4.00", "6.00" }), "4 then 6: " + string.Join("/", Column(m3, 2)));
        T.Equal("10.00", m3.Totals![2], "period");
        T.True(Column(ReportService.ProductionTotals(period, GroupBy.Day), 2).SequenceEqual(new[] { "4.00", "6.00" }), "the totals report agrees");
        T.Equal("6.00", ReportService.PouredVolume(ReportService.MergeByBatch(all, Day(2026, 12, 2), Day(2026, 12, 3)), GroupBy.Day).Totals![2], "the day alone equals the day within the period");
        T.True(ReportService.ToCsv(m3).Contains("\"6.00\"") && ReportService.ToHtml(m3, "p", "d").Contains(">6.00<"), "export and print show the same");
        T.Equal(1, ReportService.MergeByPour(all).Count, "the order report still shows one pour");
    }

    public static void T31()
    {
        var all = new[] { Pour(1, 1, Local(2026, 12, 31, 23, 50)), Pour(2, 2, Local(2026, 12, 31, 23, 56)), Pour(3, 3, Local(2027, 1, 1, 0, 3)) };
        var batches = ReportService.MergeByBatch(all, Day(2026, 12, 1), Day(2027, 2, 1));
        foreach (var by in new[] { GroupBy.Month, GroupBy.Year })
        {
            var t = ReportService.PouredVolume(batches, by);
            T.True(Column(t, 2).SequenceEqual(new[] { "4.00", "2.00" }), by + ": " + string.Join("/", Column(t, 2)));
            T.Equal("6.00", t.Totals![2], "total");
        }
    }

    public static void T32()
    {
        // batch 1 finished; batch 2 stopped, finished the next day; batch 3 stopped for good
        var rows = new[] { Pour(1, 1, Local(2026, 12, 1, 22, 0)), Pour(2, 2, Local(2026, 12, 1, 23, 0), "INCOMPLETE"),
            Pour(3, 2, Local(2026, 12, 2, 7, 0)), Pour(4, 3, Local(2026, 12, 2, 8, 0), "INCOMPLETE") };
        using var r = new Rig();
        foreach (var x in rows) r.Store.SaveConsumption(x with { DbId = 0, LiveBatchId = null, RunKey = null });
        var loaded = r.Store.LoadConsumption(DateTimeOffset.MinValue, DateTimeOffset.MaxValue).Select(x => x with { LiveBatchId = 5 }).ToList();
        var whole = ReportService.MergeByBatch(loaded, Day(2026, 12, 1), Day(2026, 12, 3));
        T.Equal(3, whole.Count, "three batches");
        var first = ReportService.PouredVolume(ReportService.MergeByBatch(loaded, Day(2026, 12, 1), Day(2026, 12, 2)), GroupBy.Day);
        T.Equal("4.00", first.Totals![2], "the completed batch belongs to the day it started, once");
        T.True(ReportService.MergeByBatch(loaded, Day(2026, 12, 2), Day(2026, 12, 3)).Count == 1, "and not again the next day");
        var total = ReportService.PouredVolume(whole, GroupBy.Day);
        T.True(total.Totals![2] == "4.00" && Column(total, 2).Sum(decimal.Parse) == 4m, "days add up to the period");
        T.Equal(400m, whole.Sum(x => x.Actual("AGG")), "material of every segment once, stopped ones included");
        T.Equal(whole.Sum(x => x.Actual("AGG")), ReportsView.Records(r.Store, "ptotals", true, GroupBy.Day, Day(2026, 12, 1), Day(2026, 12, 3)).Sum(x => x.Actual("AGG")), "the screen loads the same");
    }
}
