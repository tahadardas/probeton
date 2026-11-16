using System.Globalization;
using Propeton.Domain;

namespace Propeton.Desktop.Views;

/// <summary>Arabic one-liner shown under each silo: how many batches the ledger balance still covers at the recent pace.</summary>
public static class StockForecastText
{
    public static string Line(SiloForecast? f)
    {
        if (f is null || f.AvgPerBatchKg <= 0) return "لا سجل صبّات كافٍ للتقدير";
        string avg = (f.AvgPerBatchKg / 1000m).ToString("0.000", CultureInfo.InvariantCulture);
        return f.BatchesLeft is 0 ? "الرصيد لا يكفي صبّة (متوسط " + avg + " طن)" : "يكفي ≈ " + f.BatchesLeft + " صبّة (متوسط " + avg + " طن)";
    }
}
