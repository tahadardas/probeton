using Propeton.Domain;
using Propeton.Infrastructure.Plc;

namespace Propeton.Desktop.ViewModels;

/// <summary>One row of the production table (same columns as the legacy screen: required / measured / total / difference / per unit).</summary>
public sealed record TableRow(string Key, string Name, decimal PerUnit, decimal Required, decimal Measured, decimal Total)
{
    public decimal Diff => Measured - Required;
    /// <summary>A material not weighed yet is not short: there is no difference to show.</summary>
    public bool Weighed => Measured > 0;
}

/// <summary>Everything the production screen shows besides the plant drawing. Pure data, built from PLC readings + the active order.</summary>
/// <summary>Between-batch compensation kept by the ladder: HATA = last batch error (actual - target), INC = accumulated correction, TARD = target actually used (already corrected). Read-only, kg.</summary>
public sealed record CompRow(string Name, decimal LastErr, decimal Carry, decimal Target);
/// <summary>Batch timing for the production screen: when the current batch started (null = none running) and the seconds of the batches already finished in this run.</summary>
public sealed record TimesInfo(DateTimeOffset? CurrentStart, IReadOnlyList<double> Done, bool Running)
{
    /// <summary>First start and last finish of the customer order's batches (null = run started from the PLC panel).</summary>
    public DateTimeOffset? OrderStart { get; init; }
    public DateTimeOffset? OrderEnd { get; init; }
}
public sealed record CompInfo(IReadOnlyList<CompRow> Rows, string Params);

public sealed record ProductionTable(IReadOnlyList<TableRow> Rows, int BatchNo, int BatchCount, decimal BatchM3, decimal OrderM3,
    decimal TotalRequired, decimal TotalMeasured, decimal M3PerHour, bool HasOrder)
{
    /// <summary>Rows whose live weight could not be read and has no earlier reading of the same batch: shown as a dash, not as zero.</summary>
    public IReadOnlySet<string> Unavailable { get; init; } = new HashSet<string>();
    /// <summary>The signals the table needs were not all read: what it shows is the last good picture, not the present one.</summary>
    public bool Stale { get; init; }
    // Footer of the table: each column is the sum of the rows above it.
    public decimal BatchRequired => Rows.Sum(r => r.Required);
    public decimal BatchMeasured => Rows.Sum(r => r.Measured);
    public decimal BatchDiff => Rows.Where(r => r.Weighed).Sum(r => r.Diff);
    /// <summary>True while a batch is armed but no weighing output has run yet: the final *OLC words may still hold the previous batch.</summary>
    public bool MaybeStale { get; init; }
    /// <summary>m³ of the order produced so far: batches in the mixer, plus (while loading) the share of the run already weighed.</summary>
    public decimal ProducedM3 { get; init; }
    public CompInfo? Comp { get; init; }
    public TimesInfo? Times { get; init; }
    /// <summary>Batch number each scale is working on now (aggregate, cement, water, additive) from the PLC's own counters; null when no run is on.</summary>
    public IReadOnlyList<int>? ScaleCycles { get; init; }
    /// <summary>Cement in the total that belongs to no silo row.</summary>
    public decimal Unallocated { get; init; }
    public const string UnallocatedKey = "CEMX";
    public static readonly string[] Keys = { "AGG1", "AGG2", "AGG3", "AGG4", "CEM1", "CEM2", "CEM3", "CEM4", "WAT", "ADD" };
    public static readonly string[] Names = { "رمل", "مازار", "فولي", "عدسي", "سمنت 1", "سمنت 2", "سمنت 3", "سمنت 4", "ماء", "مضاف" };

    /// <summary>Maps a stored consumption item to a table key (null when it has none).</summary>
    public static string? KeyOf(ConsumptionItem i) => i.Group switch
    {
        "CEM" when i.Material == ConsumptionItem.UnallocatedCement => UnallocatedKey,
        "AGG" or "CEM" when int.TryParse(i.Material.Split(' ').Last(), out var n) && n is >= 1 and <= 4 => i.Group + n,
        "WAT" => "WAT", "ADD" => "ADD", _ => null
    };

    /// <summary>
    /// «مقاس» per material from one set of readings: while its gate or screw runs, the live net of the scale (reading minus the scale's one tare);
    /// after that the finished weight (*OLC), or the live net while the PLC has not stored it yet. <paramref name="gated"/> remembers which item each scale weighed last, so the number does not drop to
    /// zero in the seconds between its gate closing and the PLC storing the finished weight. Water and additive are two items on one scale each:
    /// the finished first one and the live second one are added.
    /// </summary>
    public static Dictionary<string, decimal> Measure(Func<string, decimal> kg, Func<string, bool> on, IDictionary<string, int> gated, bool running)
    {
        var m = new Dictionary<string, decimal>();
        decimal Net(string lcr, string dara) => Math.Max(0, kg(lcr) - kg(dara));
        void Scale(string key, string lcr, string dara, int items, Func<int, bool> open, Func<int, decimal> done, Action<int, decimal> put)
        {
            if (!running) gated.Remove(key);
            bool anyOpen = false;
            for (int i = 1; i <= items; i++) if (open(i)) { gated[key] = i; anyOpen = true; }
            bool netUsed = false;
            for (int i = 1; i <= items; i++)
            {
                decimal v = done(i);
                if (!netUsed && (open(i) || (v <= 0 && !anyOpen && running && gated.TryGetValue(key, out var last) && last == i))) { v = Net(lcr, dara); netUsed = true; }
                put(i, v);
            }
        }
        Scale("AGG", "AGR1LCR", "AG1DARA", 4, k => on($"QAG{k}1AC") || on($"QAG{k}2AC"), k => kg(StageMap.AggWeights[k - 1]), (k, v) => m["AGG" + k] = v);
        Scale("CEM", "CMLCR", "DARACM1", 4, k => on($"QCM{k}ST"), k => kg(StageMap.CemWeights[k - 1]), (k, v) => m["CEM" + k] = v);
        decimal wat = 0, add = 0;
        Scale("WAT", "SU1LCR", "DARASU1", 2, k => on($"QSU{k}1AC") || on($"QSU{k}2AC"), k => kg(StageMap.WatWeights[k - 1]), (_, v) => wat += v);
        Scale("ADD", "KT1LCR", "DARAKT1", 2, k => on($"QKT{k}ST"), k => kg(StageMap.AddWeights[k - 1]), (_, v) => add += v);
        m["WAT"] = wat; m["ADD"] = add;
        return m;
    }

    /// <summary>The table as it is printed: every number rounded first, so «فرق» and the totals agree with the digits above them.</summary>
    public ProductionTable Shown(int decimals)
    {
        var rows = Rows.Select(r =>
        {
            int d = r.Key == "ADD" ? Math.Max(decimals, 1) : decimals;
            decimal R(decimal v) => Math.Round(v, d, MidpointRounding.AwayFromZero);
            return r with { Required = R(r.Required), Measured = R(r.Measured), Total = R(r.Total) };
        }).ToList();
        return this with { Rows = rows, TotalMeasured = rows.Sum(r => r.Total) + Unallocated };
    }

    public static ProductionTable Build(RecipeForm? batch, decimal batchM3, decimal orderM3, int batchNo, int batchCount, bool hasOrder,
        IReadOnlyDictionary<string, decimal> measured, IReadOnlyDictionary<string, decimal> cumulativeDone, bool addLive, decimal m3PerHour)
    {
        decimal Req(int i) => batch is null ? 0 : i < 4 ? batch.AggregatesKg[i] : i < 8 ? batch.CementKg[i - 4] : i == 8 ? batch.WaterKg : batch.AdditiveKg;
        var rows = new List<TableRow>();
        decimal reqTotal = 0, meaTotal = 0, v = batchM3 <= 0 ? 1 : batchM3;
        for (int i = 0; i < Keys.Length; i++)
        {
            decimal req = Req(i), mea = measured.TryGetValue(Keys[i], out var m) ? m : 0, done = cumulativeDone.TryGetValue(Keys[i], out var d) ? d : 0;
            decimal total = done + (addLive ? mea : 0);
            rows.Add(new(Keys[i], Names[i], req / v, req, mea, total));
            reqTotal += req * Math.Max(1, batchCount); meaTotal += total;
        }
        decimal loose = cumulativeDone.GetValueOrDefault(UnallocatedKey);
        return new(rows, batchNo, batchCount, batchM3, orderM3, reqTotal, meaTotal + loose, m3PerHour, hasOrder) { Unallocated = loose };
    }
}
