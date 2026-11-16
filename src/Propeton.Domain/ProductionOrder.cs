using System.Globalization;

namespace Propeton.Domain;

/// <summary>طلبية إنتاج كما في شاشة Probeton: كمية بالمتر المكعب + خلطة + بيانات الزبون/الموقع/الشاحنة/السائق.</summary>
public sealed record ProductionOrder(decimal QuantityM3, string Customer, string Site, string Truck, string Driver,
    string Service1 = "", string Service2 = "", decimal ExtraWaterKg = 0, string OrderNo = "", decimal CapacityM3 = 0);
// CapacityM3: mixer capacity chosen for this order (legacy screen «سعة الخلاطة»); 0 = use production.batch_capacity_m3. Never above production.max_batch_m3.

public enum RecipeBasis { PerM3, PerBatch }

public sealed record BatchSplit(int Count, decimal VolumeM3);

public static class OrderPlanner
{
    /// <summary>Equal batches, each at most <paramref name="maxBatchM3"/>. Returns null + Arabic error when invalid.</summary>
    public static (BatchSplit? Split, string? Error) Split(decimal quantityM3, decimal maxBatchM3)
    {
        if (maxBatchM3 <= 0) return (null, "سعة الخلطة غير مضبوطة (الإعدادات › الإنتاج)");
        if (quantityM3 <= 0) return (null, "أدخل المقدار بالمتر المكعب");
        if (quantityM3 > 500) return (null, "المقدار أكبر من 500 م³");
        int n = (int)Math.Ceiling(quantityM3 / maxBatchM3);
        if (n > 100) return (null, "عدد الخلطات يتجاوز 100");
        return (new BatchSplit(n, Math.Round(quantityM3 / n, 3, MidpointRounding.AwayFromZero)), null);
    }

    /// <summary>
    /// Recipe weights for ONE batch of <paramref name="volumeM3"/>. PerM3: recipe values are kg per 1 m³ (Probeton "لكل وحدة").
    /// PerBatch: recipe values are kg for a full batch of <paramref name="maxBatchM3"/>, scaled by volume.
    /// </summary>
    public static RecipeForm ForBatch(RecipeForm r, decimal volumeM3, RecipeBasis basis, decimal maxBatchM3)
    {
        decimal f = basis == RecipeBasis.PerM3 ? volumeM3 : volumeM3 / maxBatchM3;
        decimal S(decimal v) => Math.Round(v * f, 1, MidpointRounding.AwayFromZero);
        return r with { AggregatesKg = r.AggregatesKg.Select(S).ToArray(), CementKg = r.CementKg.Select(S).ToArray(), WaterKg = S(r.WaterKg), AdditiveKg = S(r.AdditiveKg) };
    }
    public static string Fmt(decimal v) => v.ToString("0.##", CultureInfo.InvariantCulture);
}
