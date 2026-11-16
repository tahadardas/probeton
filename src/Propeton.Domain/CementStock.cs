namespace Propeton.Domain;

public sealed record CementPurchaseLine(int Silo, decimal Kg);

/// <summary>One purchase invoice; its quantity may be split over several silos.</summary>
public sealed record CementPurchase(int Id, DateTime Date, string DocNo, string Supplier, string Note, IReadOnlyList<CementPurchaseLine> Lines)
{
    public decimal TotalKg => Lines.Sum(l => l.Kg);
    public decimal ForSilo(int silo) => Lines.Where(l => l.Silo == silo).Sum(l => l.Kg);
}

public sealed record SiloBalance(int Silo, decimal OpeningKg, decimal PurchasedKg, decimal ConsumedKg)
{
    /// <summary>Can be negative: more cement left the silo than the ledger says went in.</summary>
    public decimal BalanceKg => OpeningKg + PurchasedKg - ConsumedKg;
}

/// <summary>Physical level switches of a cement silo (ladder: ICMnMAX 65.02.., ICMnMIN 65.03..). null = no fresh reading. Polarity is taken from the ladder names and is NOT yet verified in the field.</summary>
public sealed record SiloSensor(int Silo, bool? Max, bool? Min);

public static class CementStock
{
    public static readonly string[] LevelTags = { "ICM1MAX", "ICM1MIN", "ICM2MAX", "ICM2MIN", "ICM3MAX", "ICM3MIN", "ICM4MAX", "ICM4MIN" };
    public const int SiloCount = 4;
    public const decimal MaxInvoiceKg = 500_000m;

    /// <summary>Per-silo cement poured (kg) — the CEM n items of the recorded batches (cement n = silo n).</summary>
    public static decimal[] Consumed(IEnumerable<ConsumptionRecord> records)
    {
        var r = new decimal[SiloCount];
        foreach (var rec in records)
            foreach (var it in rec.Items)
                if (it.Group == "CEM" && int.TryParse(it.Material.Split(' ').Last(), out var n) && n is >= 1 and <= SiloCount) r[n - 1] += it.ActualKg;
        return r;
    }

    /// <summary>Opening + purchases (dated on/after <paramref name="start"/>) − consumption (records starting on/after it).</summary>
    public static IReadOnlyList<SiloBalance> Compute(decimal[] openingKg, IEnumerable<CementPurchase> purchases, IEnumerable<ConsumptionRecord> records, DateTime start)
    {
        var bought = new decimal[SiloCount];
        foreach (var p in purchases.Where(p => p.Date.Date >= start.Date))
            foreach (var l in p.Lines) if (l.Silo is >= 1 and <= SiloCount) bought[l.Silo - 1] += l.Kg;
        var used = Consumed(records.Where(r => r.StartedUtc.ToLocalTime().Date >= start.Date));
        return Enumerable.Range(1, SiloCount).Select(s => new SiloBalance(s, s <= openingKg.Length ? openingKg[s - 1] : 0, bought[s - 1], used[s - 1])).ToList();
    }

    /// <summary>Arabic error or null. Pure.</summary>
    public static string? Validate(string docNo, decimal[] kgPerSilo)
    {
        if (kgPerSilo.Length != SiloCount) return "بنية الفاتورة غير صحيحة";
        if (kgPerSilo.Any(k => k < 0)) return "الكميات لا تكون سالبة";
        if (kgPerSilo.Sum() <= 0) return "أدخل كمية في سيلو واحد على الأقل";
        if (kgPerSilo.Sum() > MaxInvoiceKg) return "كمية الفاتورة أكبر من المعقول (حد " + (MaxInvoiceKg / 1000m) + " طن)";
        if (docNo.Trim().Length > 40) return "رقم الفاتورة حتى 40 محرفاً";
        return null;
    }
}
