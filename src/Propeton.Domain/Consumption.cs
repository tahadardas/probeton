namespace Propeton.Domain;

public sealed record ConsumptionItem(string Group, string Material, decimal? TargetKg, decimal ActualKg)
{
    /// <summary>Cement that was weighed but whose silo is not known (a silo change without a weight read). It counts in the total and in no silo.</summary>
    public const string UnallocatedCement = "سمنت غير موزع";
}

/// <summary>One finished (or interrupted) batch with what was required and what the PLC weighed.</summary>
/// <summary>What storing a record did. Only <see cref="Inserted"/> and <see cref="Updated"/> change what the database holds.</summary>
public enum SaveOutcome { Inserted, Duplicate, Updated, KeptExisting, Conflict, Failed }

public sealed record ConsumptionRecord(
    int DbId, int? LiveBatchId, int BatchNo, DateTimeOffset StartedUtc, DateTimeOffset? EndedUtc, string Status,
    string Recipe, decimal VolumeM3, string Customer, string Site, string Truck, string Driver, string OrderNo,
    int WeightDivisor, IReadOnlyList<ConsumptionItem> Items)
{
    /// <summary>Identity of the tracked run this record came from; null on records of older versions.</summary>
    public string? RunKey { get; init; }
    /// <summary>Seconds of each batch of a merged pour (filled by the reports only; not stored).</summary>
    public IReadOnlyList<double>? BatchSeconds { get; init; }
    /// <summary>Finished batches of a merged pour (null on a stored record). Its VolumeM3 is the volume of these only.</summary>
    public int? DoneBatches { get; init; }
    public decimal Actual(string group) => Items.Where(i => i.Group == group).Sum(i => i.ActualKg);
    public decimal? Target(string group) { var t = Items.Where(i => i.Group == group && i.TargetKg is not null).ToList(); return t.Count == 0 ? null : t.Sum(i => i.TargetKg!.Value); }
}

/// <summary>Context of the batch being observed (null fields = batch started from the PLC panel, not from this program).</summary>
public sealed record BatchContext(int? LiveBatchId, int BatchNo, string Recipe, decimal VolumeM3, string Customer, string Site, string Truck, string Driver, string OrderNo,
    decimal[]? AggTarget, decimal[]? CemTarget, decimal? WaterTarget, decimal? AdditiveTarget, int Cycles = 1);
