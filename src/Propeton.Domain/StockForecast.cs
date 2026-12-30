using System.Globalization;

namespace Propeton.Domain;

/// <summary>How long a silo's ledger balance lasts at the recent pace of use. Estimate only: the ledger is opening + purchases - poured, not a sensor reading.</summary>
public sealed record SiloForecast(int Silo, decimal BalanceKg, decimal AvgPerBatchKg, int? BatchesLeft, bool InUse);

public static class StockForecast
{
    public const int RecentBatches = 40;

    /// <summary>Average cement poured from each silo per batch that used it, over the most recent completed batches (newest first is not required).</summary>
    public static decimal[] AveragePerBatch(IEnumerable<ConsumptionRecord> records)
    {
        var recent = records.Where(r => r.EndedUtc is not null && r.Status.StartsWith("COMPLETE", StringComparison.Ordinal) && r.Status != "COMPLETE_UNWATCHED" && r.Items.All(i => i.Material != ConsumptionItem.UnallocatedCement)).OrderByDescending(r => r.StartedUtc).Take(RecentBatches).ToList();
        var sum = new decimal[CementStock.SiloCount]; var n = new int[CementStock.SiloCount];
        foreach (var rec in recent)
        {
            var per = CementStock.Consumed(new[] { rec });
            for (int i = 0; i < CementStock.SiloCount; i++) if (per[i] > 0) { sum[i] += per[i]; n[i]++; }
        }
        return Enumerable.Range(0, CementStock.SiloCount).Select(i => n[i] == 0 ? 0m : sum[i] / n[i]).ToArray();
    }

    public static IReadOnlyList<SiloForecast> Compute(IReadOnlyList<SiloBalance> balances, decimal[] avgPerBatch) =>
        balances.Select(b =>
        {
            decimal avg = b.Silo - 1 < avgPerBatch.Length ? avgPerBatch[b.Silo - 1] : 0;
            bool inUse = avg > 0 || b.ConsumedKg > 0 || b.OpeningKg + b.PurchasedKg > 0;
            int? left = avg > 0 ? (b.BalanceKg <= 0 ? 0 : (int)Math.Floor(b.BalanceKg / avg)) : null;
            return new SiloForecast(b.Silo, b.BalanceKg, avg, left, inUse);
        }).ToList();

    /// <summary>Low-stock warnings (one per silo, auto-clearing). Silos with no history at all are ignored so an unused silo never nags.</summary>
    public static IReadOnlyList<DesiredAlarm> Alarms(IEnumerable<SiloForecast> forecasts, int lowBatches, decimal lowKg)
    {
        var l = new List<DesiredAlarm>();
        foreach (var f in forecasts.Where(x => x.InUse))
        {
            string code = "STOCK_LOW_" + f.Silo.ToString(CultureInfo.InvariantCulture); string t = (f.BalanceKg / 1000m).ToString("0.00", CultureInfo.InvariantCulture);
            if (f.BalanceKg <= 0 && f.AvgPerBatchKg > 0)
                l.Add(new(code, Severity.Warning, $"رصيد الإسمنت في الصومعة {f.Silo} نفد حسب الدفتر", $"الرصيد {t} طن. إن كانت الصومعة ممتلئة فعلاً فسجّل فاتورة التوريد، وإلا فاطلب إسمنتاً قبل الإنتاج."));
            else if (f.BatchesLeft is { } n && lowBatches > 0 && n <= lowBatches)
                l.Add(new(code, Severity.Warning, $"الإسمنت في الصومعة {f.Silo} يكفي لحوالي {n} صبّة فقط", $"الرصيد {t} طن بمعدل {(f.AvgPerBatchKg).ToString("0", CultureInfo.InvariantCulture)} كغ للصبّة. رصيد الدفتر تقديري وليس قراءة حسّاس."));
            else if (lowKg > 0 && f.BalanceKg > 0 && f.BalanceKg <= lowKg)
                l.Add(new(code, Severity.Warning, $"رصيد الإسمنت في الصومعة {f.Silo} منخفض", $"الرصيد {t} طن (أقل من حد التنبيه {(lowKg / 1000m).ToString("0.#", CultureInfo.InvariantCulture)} طن)."));
        }
        return l;
    }
}
