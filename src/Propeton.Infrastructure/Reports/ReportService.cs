using System.Globalization;
using System.Net;
using System.Text;
using Propeton.Domain;

namespace Propeton.Infrastructure.Reports;

public sealed record ReportTable(string Title, string[] Headers, IReadOnlyList<string[]> Rows, string[]? Totals = null)
{
    /// <summary>What each column holds, for sorting on screen: N number, R duration, D time, T text. Empty: not said.</summary>
    public string Kinds { get; init; } = "";
}

public enum GroupBy { Day, Month, Year, Recipe, Customer, Site, Truck, Driver }

/// <summary>Pure report builders over consumption records (testable, no UI, no database).</summary>
public static class ReportService
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private static string N(decimal v, int d = 1) => v.ToString("N" + d, Inv);
    private static string Dt(DateTimeOffset t) => t.ToLocalTime().ToString("yyyy-MM-dd HH:mm", Inv);
    private static string Clock(DateTimeOffset? t) => t is { } v ? v.ToLocalTime().ToString("HH:mm", Inv) : "—";
    /// <summary>mm:ss, or h:mm:ss from one hour up.</summary>
    public static string Dur(double sec) { var t = TimeSpan.FromSeconds(Math.Max(0, Math.Round(sec))); return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes:00}:{t.Seconds:00}"; }
    private static double Seconds(ConsumptionRecord x) => x.EndedUtc is { } e ? Math.Max(0, (e - x.StartedUtc).TotalSeconds) : 0;
    private static string Took(ConsumptionRecord x) => x.EndedUtc is null ? "—" : Dur(Seconds(x));
    private static string PerBatch(ConsumptionRecord x) => x.BatchSeconds is { Count: > 0 } b ? string.Join("، ", b.Select((s, i) => $"{i + 1}: {Dur(s)}")) : Took(x);
    private static bool Done(ConsumptionRecord x) => x.Status.StartsWith("COMPLETE", StringComparison.Ordinal);
    // A merged pour stands for several batches; a stored record is one.
    private static int Batches(ConsumptionRecord x) => x.BatchSeconds?.Count ?? 1;
    private static int Finished(ConsumptionRecord x) => x.DoneBatches ?? (Done(x) ? 1 : 0);
    private static decimal Poured(ConsumptionRecord x) => x.DoneBatches is null && !Done(x) ? 0 : x.VolumeM3;
    public static string StatusAr(string s) => s switch
    {
        "COMPLETE" => "مكتملة", "COMPLETE_UNWATCHED" => "مكتملة، لكن الأوزان المسجلة ناقصة (البرنامج لم يقرأ الميزان أثناء جزء من التشغيل)", "COMPLETE_ESTIMATED" => "مكتملة (توزيع الأوزان على الخلطات تقديري)", "INCOMPLETE" => "غير مكتملة", "COMPLETE_PANEL" => "مكتملة (من لوحة PLC)", "INCOMPLETE_PANEL" => "غير مكتملة (من لوحة PLC)",
        "INCOMPLETE_CRASH" => "غير مكتملة (انقطع البرنامج أثناءها)", "INCOMPLETE_MULTI" or "INCOMPLETE_CRASH_MULTI" => "غير مكتملة (دورات متتالية)", _ => s
    };
    private static string Pct(decimal? target, decimal actual) => target is { } t && t > 0 ? N((actual - t) / t * 100m, 1) + "%" : "—";

    /// <summary>One pour (صبّة = a whole customer order, e.g. 10 m³ = 5 batches) from its per-batch records: volumes and weights are summed, a batch finished in several segments counts once.</summary>
    public static IReadOnlyList<ConsumptionRecord> MergeByPour(IReadOnlyList<ConsumptionRecord> r)
    {
        var res = new List<ConsumptionRecord>();
        foreach (var g in r.GroupBy(x => x.LiveBatchId is { } id ? "L" + id.ToString(Inv) : "R" + x.DbId.ToString(Inv)).OrderBy(g => g.Min(x => x.StartedUtc)))
        {
            var segs = g.OrderBy(x => x.StartedUtc).ToList(); var first = segs[0];
            var batches = segs.GroupBy(x => x.BatchNo > 0 ? x.BatchNo : -x.DbId).ToList();
            var finished = batches.Where(b => b.Any(Done)).ToList();
            decimal vol = finished.Sum(b => b.Max(x => x.VolumeM3));   // a stopped batch is not poured concrete
            var items = new Dictionary<(string, string), (decimal? T, decimal A)>(); var order = new List<(string, string)>();
            foreach (var b in batches)
            {
                var per = new Dictionary<(string, string), (decimal? T, decimal A)>();
                foreach (var it in b.SelectMany(x => x.Items))
                {
                    var k = (it.Group, it.Material); per.TryGetValue(k, out var cur);
                    per[k] = (it.TargetKg is { } tk ? Math.Max(cur.T ?? 0, tk) : cur.T, cur.A + it.ActualKg);
                }
                foreach (var (k, v) in per)
                {
                    if (!items.TryGetValue(k, out var cur)) order.Add(k);
                    items[k] = (v.T is null ? cur.T : (cur.T ?? 0) + v.T, cur.A + v.A);
                }
            }
            bool allComplete = finished.Count == batches.Count;
            string Pick(Func<ConsumptionRecord, string> f) => segs.Select(f).FirstOrDefault(s => !string.IsNullOrWhiteSpace(s)) ?? "";
            res.Add(first with
            {
                BatchNo = batches.Count, EndedUtc = segs.Max(x => x.EndedUtc), Status = allComplete ? segs.Any(x => x.Status == "COMPLETE_UNWATCHED") ? "COMPLETE_UNWATCHED" : segs.Any(x => x.Status == "COMPLETE_ESTIMATED") ? "COMPLETE_ESTIMATED" : "COMPLETE" : "INCOMPLETE", VolumeM3 = vol,
                Recipe = Pick(x => x.Recipe), Customer = Pick(x => x.Customer), Site = Pick(x => x.Site), Truck = Pick(x => x.Truck), Driver = Pick(x => x.Driver), OrderNo = Pick(x => x.OrderNo),
                Items = order.Select(k => new ConsumptionItem(k.Item1, k.Item2, items[k].T, items[k].A)).ToList(),
                DoneBatches = finished.Count,
                BatchSeconds = batches.OrderBy(b => b.Min(x => x.StartedUtc)).Select(b => b.Sum(Seconds)).ToList()
            });
        }
        return res;
    }

    /// <summary>For reports over time: one record per batch, its segments resolved first and dated by the batch's start, so an order that
    /// runs past midnight is split between the days. Only batches starting in [fromInclusive, toExclusive) are kept.</summary>
    public static IReadOnlyList<ConsumptionRecord> MergeByBatch(IReadOnlyList<ConsumptionRecord> r, DateTimeOffset fromInclusive, DateTimeOffset toExclusive) =>
        r.GroupBy(x => x.LiveBatchId is { } id && x.BatchNo > 0 ? (id, x.BatchNo) : (-1, x.DbId))
            .SelectMany(g => MergeByPour(g.ToList()))
            .Where(x => x.StartedUtc >= fromInclusive && x.StartedUtc < toExclusive)
            .OrderBy(x => x.StartedUtc).ToList();

    /// <summary>The counters of the engine behind the totals, for the line under a report. A record is a batch or a merged pour.</summary>
    public static (int Batches, int Finished, decimal M3) Counts(IReadOnlyList<ConsumptionRecord> r) => (r.Sum(Batches), r.Sum(Finished), r.Sum(Poured));

    private static decimal Mat(ConsumptionRecord x, string name) => x.Items.Where(i => i.Material == name).Sum(i => i.ActualKg);

    /// <summary>تقرير التجهيز: one row per pour (صبّة) — date, grade (recipe), m³, sand, gravel, lentil, mazar, water, total aggregate, cement.</summary>
    public static ReportTable Production(IReadOnlyList<ConsumptionRecord> r)
    {
        // aggregate bins in the plant: 1 = رمل (sand), 2 = مازار, 3 = فولي (gravel / بحص), 4 = عدسي (lentil)
        var rows = r.Select(x => new[] { Dt(x.StartedUtc), x.Recipe, N(x.VolumeM3, 2), N(Mat(x, "ركام 1")), N(Mat(x, "ركام 3")), N(Mat(x, "ركام 4")), N(Mat(x, "ركام 2")), N(x.Actual("WAT")), N(x.Actual("AGG")), N(x.Actual("CEM")), Clock(x.EndedUtc), Took(x), PerBatch(x) }).ToList();
        return new("تقرير التجهيز (صبّة)", new[] { "التاريخ والبدء", "العيار", "الكمية م³", "رمل كغ", "بحص (فولي) كغ", "عدسية كغ", "مازار كغ", "مياه كغ", "مجموع الركام كغ", "اسمنت كغ", "الانتهاء", "زمن الخلطات مجتمعة", "زمن كل خلطة" }, rows,
            new[] { "المجموع", r.Count + " صبّة", N(r.Sum(x => x.VolumeM3), 2), N(r.Sum(x => Mat(x, "ركام 1"))), N(r.Sum(x => Mat(x, "ركام 3"))), N(r.Sum(x => Mat(x, "ركام 4"))), N(r.Sum(x => Mat(x, "ركام 2"))), N(r.Sum(x => x.Actual("WAT"))), N(r.Sum(x => x.Actual("AGG"))), N(r.Sum(x => x.Actual("CEM"))), "", Dur(r.Sum(Seconds)), "" }) { Kinds = "DTNNNNNNNNDRT" };
    }

    /// <summary>تقرير المواد المصروفة: what was actually weighed per batch (kg).</summary>
    public static ReportTable Dispensed(IReadOnlyList<ConsumptionRecord> r)
    {
        string[] G = { "AGG", "CEM", "WAT", "ADD" };
        var rows = r.Select(x => new[] { Dt(x.StartedUtc), x.Recipe, N(x.VolumeM3, 2), N(x.Actual("AGG")), N(x.Actual("CEM")), N(x.Actual("WAT")), N(x.Actual("ADD")), N(G.Sum(x.Actual)), StatusAr(x.Status), Clock(x.EndedUtc), Took(x) }).ToList();
        return new("تقرير المواد المصروفة (كغ)", new[] { "التاريخ والبدء", "الوصفة", "م³", "ركام", "سمنت", "ماء", "مضاف", "المجموع", "الحالة", "الانتهاء", "المدة" }, rows,
            new[] { "المجموع", "", N(r.Sum(x => x.VolumeM3), 2), N(r.Sum(x => x.Actual("AGG"))), N(r.Sum(x => x.Actual("CEM"))), N(r.Sum(x => x.Actual("WAT"))), N(r.Sum(x => x.Actual("ADD"))), N(r.Sum(x => G.Sum(x.Actual))), "", "", Dur(r.Sum(Seconds)) }) { Kinds = "DTNNNNNNTDR" };
    }

    /// <summary>تقرير عن المواد المطلوبة والمعطى: required vs given per material per batch.</summary>
    public static ReportTable RequiredVsGiven(IReadOnlyList<ConsumptionRecord> r)
    {
        var rows = new List<string[]>();
        foreach (var x in r) foreach (var i in x.Items)
            rows.Add(new[] { Dt(x.StartedUtc), x.Recipe, i.Material, i.TargetKg is null ? "—" : N(i.TargetKg.Value), N(i.ActualKg), i.TargetKg is null ? "—" : N(i.ActualKg - i.TargetKg.Value), Pct(i.TargetKg, i.ActualKg) });
        return new("تقرير المواد المطلوبة والمعطى (كغ)", new[] { "التاريخ", "الوصفة", "المادة", "المطلوب", "المعطى", "الفرق", "الفرق %" }, rows) { Kinds = "DTTNNNN" };
    }

    /// <summary>مجموع التجهيز grouped by day/recipe/customer/site/truck/driver.</summary>
    public static ReportTable ProductionTotals(IReadOnlyList<ConsumptionRecord> r, GroupBy by)
    {
        string Key(ConsumptionRecord x) => by switch
        {
            GroupBy.Day => x.StartedUtc.ToLocalTime().ToString("yyyy-MM-dd", Inv), GroupBy.Month => x.StartedUtc.ToLocalTime().ToString("yyyy-MM", Inv), GroupBy.Year => x.StartedUtc.ToLocalTime().ToString("yyyy", Inv), GroupBy.Recipe => x.Recipe, GroupBy.Customer => x.Customer, GroupBy.Site => x.Site, GroupBy.Truck => x.Truck, _ => x.Driver
        };
        var rows = r.GroupBy(x => Key(x) is { Length: > 0 } k ? k : "—").OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => new[] { g.Key, g.Sum(Batches).ToString(Inv), N(g.Sum(x => x.VolumeM3), 2), N(g.Sum(x => x.Actual("AGG"))), N(g.Sum(x => x.Actual("CEM"))), N(g.Sum(x => x.Actual("WAT"))), N(g.Sum(x => x.Actual("ADD"))), Dur(g.Sum(Seconds)) }).ToList();
        string head = by switch { GroupBy.Day => "اليوم", GroupBy.Month => "الشهر", GroupBy.Year => "السنة", GroupBy.Recipe => "الوصفة", GroupBy.Customer => "المشتري", GroupBy.Site => "الموقع", GroupBy.Truck => "الشاحنة", _ => "السائق" };
        return new("مجموع التجهيز", new[] { head, "الخلطات", "م³", "ركام كغ", "سمنت كغ", "ماء كغ", "مضاف كغ", "زمن الإنتاج" }, rows,
            new[] { "المجموع", r.Sum(Batches).ToString(Inv), N(r.Sum(x => x.VolumeM3), 2), N(r.Sum(x => x.Actual("AGG"))), N(r.Sum(x => x.Actual("CEM"))), N(r.Sum(x => x.Actual("WAT"))), N(r.Sum(x => x.Actual("ADD"))), Dur(r.Sum(Seconds)) }) { Kinds = "TNNNNNNR" };
    }

    /// <summary>Manual compensations. «المؤكد كتابته» is what the PLC gave back after the write; the effect is what the next batch was recorded to weigh.
    /// <paramref name="batches"/> are the stored per-batch records, not merged pours.</summary>
    public static ReportTable Compensations(IReadOnlyList<CompensationOp> ops, IReadOnlyList<ConsumptionRecord> batches, IReadOnlyDictionary<string, string>? reviewed = null)
    {
        string[] names = { "رمل", "مازار", "فولي", "عدسي" };
        string State(string s) => s switch { "Verified" => "تأكدت الكتابة", "Unknown" => "نتيجة مجهولة — راجع", "Cancelled" => "لم يُرسل", "Rejected" => "رُفض", "Writing" => "قيد الكتابة", _ => "لم يُرسل بعد" };
        // the next batch of the same order, recorded after the compensation; panel runs have nothing to match by
        ConsumptionRecord? Next(CompensationOp o) => o.OrderId is { } id ? batches.LastOrDefault(b => b.LiveBatchId == id && b.BatchNo == o.BatchNo + 1 && b.EndedUtc >= o.CreatedUtc) : null;
        string Weight(CompensationOp o) => Next(o)?.Items.FirstOrDefault(i => i.Material == "ركام " + o.Material) is { } item ? N(item.ActualKg) + (item.TargetKg is { } t ? " من " + N(t) : "") : "—";
        // what was not confirmed either way is not a zero
        string Left(CompensationOp o) => o.Status switch
        {
            "Verified" => o.AppliedKg is { } a ? N(o.DetectedKg - a) : "غير مؤكد", "Cancelled" or "Rejected" => N(o.DetectedKg),
            "Writing" => "قيد التحقق", "Pending" => "بانتظار التنفيذ", _ => "غير مؤكد"
        };
        var rows = ops.Select(o => new[] { Dt(o.CreatedUtc), o.OrderId?.ToString(Inv) ?? "—", o.BatchNo.ToString(Inv), o.Material is >= 1 and <= 4 ? names[o.Material - 1] : o.Material.ToString(Inv),
            N(o.DetectedKg), N(o.RequestedKg), o.Status == "Verified" && o.AppliedKg is { } a ? N(a) : "—", (o.BatchNo + 1).ToString(Inv), Left(o), o.Operator, State(o.Status), Weight(o), Next(o) is { } n ? StatusAr(n.Status) : "—",
            o.RunId.Length >= 8 ? o.RunId[..8] : "—", reviewed is not null && reviewed.TryGetValue(o.OperationId, out var who) ? who : "—" }).ToList();
        return new("تعويضات زيادة الحصويات (كغ) — «المتبقي» حسابي من الكمية المؤكد كتابتها، لا من الميزان", new[] { "التاريخ والوقت", "الطلبية", "خلطة الزيادة", "المادة", "الزيادة المكتشفة", "المطلوب تعويضه", "المؤكد كتابته", "خلطة التعويض", "المتبقي الحسابي", "المشغل", "الحالة", "وزن المادة المسجل في خلطة التعويض", "جودة ذلك الوزن", "هوية التشغيل", "راجعها" }, rows) { Kinds = "DNNTNNNNNTTNTTT" };
    }

    public static bool IsComplete(ConsumptionRecord x) => x.Status.StartsWith("COMPLETE", StringComparison.Ordinal);

    /// <summary>Poured cubic metres per day / month / year. Only COMPLETE batches count towards m³; incomplete ones are shown separately.</summary>
    public static ReportTable PouredVolume(IReadOnlyList<ConsumptionRecord> r, GroupBy by)
    {
        string Key(ConsumptionRecord x) { var t = x.StartedUtc.ToLocalTime(); return by switch { GroupBy.Month => t.ToString("yyyy-MM", Inv), GroupBy.Year => t.ToString("yyyy", Inv), _ => t.ToString("yyyy-MM-dd", Inv) }; }
        var rows = r.GroupBy(Key).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g =>
        {
            decimal m3 = g.Sum(Poured);
            return new[] { g.Key, g.Sum(Finished).ToString(Inv), N(m3, 2), g.Sum(x => Batches(x) - Finished(x)).ToString(Inv), Dur(g.Where(x => Finished(x) > 0).Sum(Seconds)) };
        }).ToList();
        string head = by switch { GroupBy.Month => "الشهر", GroupBy.Year => "السنة", _ => "اليوم" };
        string title = by switch { GroupBy.Month => "الأمتار المكعبة المصبوبة — شهري", GroupBy.Year => "الأمتار المكعبة المصبوبة — سنوي", _ => "الأمتار المكعبة المصبوبة — يومي" };
        return new(title, new[] { head, "الخلطات المكتملة", "م³ المصبوب", "خلطات غير مكتملة (غير محسوبة)", "زمن الإنتاج" }, rows,
            new[] { "المجموع", r.Sum(Finished).ToString(Inv), N(r.Sum(Poured), 2), r.Sum(x => Batches(x) - Finished(x)).ToString(Inv), Dur(r.Where(x => Finished(x) > 0).Sum(Seconds)) }) { Kinds = "TNNNR" };
    }

    /// <summary>مجموع المواد المصروفة: per material across the period.</summary>
    public static ReportTable MaterialTotals(IReadOnlyList<ConsumptionRecord> r)
    {
        var all = r.SelectMany(x => x.Items.Select(i => (x, i))).GroupBy(t => t.i.Material).OrderBy(g => g.Key, StringComparer.Ordinal).ToList();
        // The difference compares only weights that had a required value: a panel batch (no required weight) is listed apart, not counted as excess.
        // Cement whose silo is unknown still belongs to the cement that was asked for: it is compared in the total, and no single silo is.
        static decimal Targeted(IEnumerable<ConsumptionItem> i) => i.Where(x => x.TargetKg is not null || x.Material == ConsumptionItem.UnallocatedCement).Sum(x => x.ActualKg);
        static decimal Free(IEnumerable<ConsumptionItem> i) => i.Where(x => x.TargetKg is null && x.Material != ConsumptionItem.UnallocatedCement).Sum(x => x.ActualKg);
        var rows = all.Select(g =>
        {
            var items = g.Select(t => t.i).ToList(); decimal? tgt = items.Any(i => i.TargetKg is not null) ? items.Sum(i => i.TargetKg ?? 0) : null;
            return new[] { g.Key, g.Sum(t => Batches(t.x)).ToString(Inv), tgt is null ? "—" : N(tgt.Value), N(items.Sum(i => i.ActualKg)), tgt is null || Split(g.Select(t => t.x), g.First().i) ? "—" : N(Targeted(items) - tgt.Value), Split(g.Select(t => t.x), g.First().i) ? "—" : Pct(tgt, Targeted(items)), N(Free(items)) };
        }).ToList();
        var every = all.SelectMany(g => g.Select(t => t.i)).ToList(); decimal? want = every.Any(i => i.TargetKg is not null) ? every.Sum(i => i.TargetKg ?? 0) : null;
        return new("مجموع المواد المصروفة (كغ)", new[] { "المادة", "الخلطات", "المطلوب", "المعطى", "الفرق", "الفرق %", "معطى بلا مطلوب" }, rows,
            new[] { "المجموع", "", want is null ? "—" : N(want.Value), N(every.Sum(i => i.ActualKg)), want is null ? "—" : N(Targeted(every) - want.Value), Pct(want, Targeted(every)), N(Free(every)) }) { Kinds = "TNNNNNN" };
    }

    /// <summary>A silo row of a pour whose cement split is unknown: its difference from the recipe would be an invention.</summary>
    private static bool Split(IEnumerable<ConsumptionRecord> records, ConsumptionItem item) => item.Group == "CEM" && records.Any(r => r.Items.Any(i => i.Material == ConsumptionItem.UnallocatedCement));

    /// <summary>One batch as a printable consumption slip.</summary>
    public static ReportTable BatchSlip(ConsumptionRecord x)
    {
        var rows = x.Items.Select(i => new[] { i.Material, i.TargetKg is null ? "—" : N(i.TargetKg.Value), N(i.ActualKg), i.TargetKg is null || Split(new[] { x }, i) ? "—" : N(i.ActualKg - i.TargetKg.Value), Split(new[] { x }, i) ? "—" : Pct(i.TargetKg, i.ActualKg) }).ToList();
        string title = $"صبّة {(x.BatchNo > 0 ? x.BatchNo.ToString(Inv) : "—")} — {x.Recipe} — {N(x.VolumeM3, 2)} م³ — {Dt(x.StartedUtc)} إلى {Clock(x.EndedUtc)} — زمن الخلطات مجتمعة {Took(x)}" + (x.BatchSeconds is { Count: > 1 } ? $" ({PerBatch(x)})" : "") + $" — {StatusAr(x.Status)}"
            + (x.Customer.Length > 0 ? " — " + x.Customer : "") + (x.Site.Length > 0 ? " — " + x.Site : "") + (x.Truck.Length > 0 ? " — " + x.Truck : "") + (x.Driver.Length > 0 ? " — " + x.Driver : "");
        decimal? req = x.Items.Any(i => i.TargetKg is not null) ? x.Items.Sum(i => i.TargetKg ?? 0) : null;
        decimal given = x.Items.Where(i => i.TargetKg is not null || i.Material == ConsumptionItem.UnallocatedCement).Sum(i => i.ActualKg);
        return new(title, new[] { "المادة", "المطلوب كغ", "المعطى كغ", "الفرق كغ", "الفرق %" }, rows,
            new[] { "المجموع", req is null ? "—" : N(req.Value), N(x.Items.Sum(i => i.ActualKg)), req is null ? "—" : N(given - req.Value), Pct(req, given) });
    }

    public static string ToCsv(ReportTable t)
    {
        static string Q(string s) => "\"" + s.Replace("\"", "\"\"") + "\"";
        var sb = new StringBuilder(); sb.AppendLine(Q(t.Title)); sb.AppendLine(string.Join(",", t.Headers.Select(Q)));
        foreach (var r in t.Rows) sb.AppendLine(string.Join(",", r.Select(Q)));
        if (t.Totals is not null) sb.AppendLine(string.Join(",", t.Totals.Select(Q)));
        return sb.ToString();
    }

    public static string ToHtml(ReportTable t, string plant, string period)
    {
        string E(string s) => WebUtility.HtmlEncode(s);
        var sb = new StringBuilder("<!DOCTYPE html><html dir=\"rtl\" lang=\"ar\"><head><meta charset=\"utf-8\"><title>" + E(t.Title) + "</title><style>body{font-family:Segoe UI,Tahoma,sans-serif;margin:24px;color:#14283C}h1{font-size:22px;margin:0}h2{font-size:13px;color:#667;font-weight:normal;margin:4px 0 14px}table{border-collapse:collapse;width:100%;font-size:13px}th,td{border:1px solid #9fb2c4;padding:5px 8px;text-align:right}th{background:#e4edf5}tr.t td{font-weight:bold;background:#f3f6f9}@media print{body{margin:8mm}}</style></head><body>");
        sb.Append("<h1>" + E(t.Title) + "</h1><h2>" + E(plant) + " — " + E(period) + " — طُبع " + DateTime.Now.ToString("yyyy-MM-dd HH:mm", Inv) + "</h2><table><tr>");
        foreach (var h in t.Headers) sb.Append("<th>" + E(h) + "</th>"); sb.Append("</tr>");
        foreach (var r in t.Rows) { sb.Append("<tr>"); foreach (var c in r) sb.Append("<td>" + E(c) + "</td>"); sb.Append("</tr>"); }
        if (t.Totals is not null) { sb.Append("<tr class=\"t\">"); foreach (var c in t.Totals) sb.Append("<td>" + E(c) + "</td>"); sb.Append("</tr>"); }
        return sb.Append("</table></body></html>").ToString();
    }
}
