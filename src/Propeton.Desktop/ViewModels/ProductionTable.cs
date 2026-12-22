using Propeton.Domain;

namespace Propeton.Desktop.ViewModels;

/// <summary>One row of the production table (same columns as the legacy screen: required / measured / total / difference / per unit).</summary>
public sealed record TableRow(string Key, string Name, decimal PerUnit, decimal Required, decimal Measured, decimal Total)
{
    public decimal Diff => Measured - Required;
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
    /// <summary>True while a batch is armed but no weighing output has run yet: the final *OLC words may still hold the previous batch.</summary>
    public bool MaybeStale { get; init; }
    /// <summary>m³ of the order already produced (finished batches only, including the finished cycles of a running multi-cycle run).</summary>
    public decimal ProducedM3 { get; init; }
    public CompInfo? Comp { get; init; }
    public TimesInfo? Times { get; init; }
    /// <summary>Batch number each scale is working on now (aggregate, cement, water, additive) from the PLC's own counters; null when no run is on.</summary>
    public IReadOnlyList<int>? ScaleCycles { get; init; }
    public static readonly string[] Keys = { "AGG1", "AGG2", "AGG3", "AGG4", "CEM1", "CEM2", "CEM3", "CEM4", "WAT", "ADD" };
    public static readonly string[] Names = { "رمل", "مازار", "فولي", "عدسي", "سمنت 1", "سمنت 2", "سمنت 3", "سمنت 4", "ماء", "مضاف" };

    /// <summary>Maps a stored consumption item to a table key (null when it has none).</summary>
    public static string? KeyOf(ConsumptionItem i) => i.Group switch
    {
        "AGG" or "CEM" when int.TryParse(i.Material.Split(' ').Last(), out var n) && n is >= 1 and <= 4 => i.Group + n,
        "WAT" => "WAT", "ADD" => "ADD", _ => null
    };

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
        return new(rows, batchNo, batchCount, batchM3, orderM3, reqTotal, meaTotal, m3PerHour, hasOrder);
    }
}
