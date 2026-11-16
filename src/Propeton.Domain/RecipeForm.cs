namespace Propeton.Domain;

/// <summary>Legacy "الخلطة" recipe: four aggregates, cement per silo (4), water, additive. Values are kg per batch as shown on the XP screen.</summary>
public sealed record RecipeForm(int Id, int Number, string Name, string Code,
    decimal[] AggregatesKg, decimal[] CementKg, decimal WaterKg, decimal AdditiveKg, decimal AdditivePct, decimal YieldM3 = 0)
{
    public decimal TotalKg => AggregatesKg.Sum() + CementKg.Sum() + WaterKg + AdditiveKg;
    public static RecipeForm Empty(int number) => new(0, number, "", "", new decimal[4], new decimal[4], 0, 0, 0);
}

public static class RecipeFormRules
{
    public const decimal MaxKg = 99999m;
    /// <summary>Returns an Arabic error or null. Pure; the store re-checks uniqueness.</summary>
    public static string? Validate(RecipeForm r)
    {
        if (r.Number < 1 || r.Number > 9999) return "رقم الخلطة يجب أن يكون بين 1 و9999";
        if (string.IsNullOrWhiteSpace(r.Name)) return "اسم الخلطة مطلوب";
        if (string.IsNullOrWhiteSpace(r.Code)) return "كود الخلطة مطلوب";
        if (r.AggregatesKg.Length != 4 || r.CementKg.Length != 4) return "بنية الخلطة غير صحيحة";
        foreach (var v in r.AggregatesKg.Concat(r.CementKg).Append(r.WaterKg).Append(r.AdditiveKg))
            if (v < 0 || v > MaxKg) return "الكميات يجب أن تكون بين 0 و" + MaxKg.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (r.YieldM3 < 0 || r.YieldM3 > 20) return "حجم الخلطة بين 0 و20 م³";
        if (r.Name.Trim().Length > 20 || r.Code.Trim().Length > 20) return "الاسم والكود حتى 20 محرفاً (حد النظام القديم)";
        if (r.AdditivePct < 0 || r.AdditivePct > 100) return "نسبة المضاف بين 0 و100";
        return null;
    }
}

public sealed record SiloSlot(int Silo, string Mode, bool Selected);

public static class CementSiloPolicy
{
    public static IReadOnlyList<int> RequiredBy(RecipeForm recipe) => Enumerable.Range(1, 4).Where(i => recipe.CementKg[i - 1] > 0).ToArray();

    public static string? Validate(RecipeForm recipe, IReadOnlySet<int> selected)
    {
        var blocked = RequiredBy(recipe).Where(i => !selected.Contains(i)).ToArray();
        return blocked.Length == 0 ? null : "الوصفة تطلب إسمنتاً من سايلو غير محدد: " + string.Join("، ", blocked.Select(i => "سايلو " + i));
    }
}

/// <summary>Tells the PLC which cement silo to draw from, by the only evidence-backed means: the per-silo target words SCM1IST..SCM4IST (D22..D25)
/// each feed their own silo's weighing target (ladder MAIN#326 XFER SCM1IST→CM1IST), so a silo draws only when its word is non-zero.
/// One selected silo ⇒ the whole cement quantity goes to that silo, the others get 0. Several selected ⇒ the recipe's own split is kept but
/// must lie inside the selection. None selected (with cement in the recipe) ⇒ refused. No other PLC write is introduced.</summary>
public static class CementSiloRouting
{
    public static (RecipeForm? Batch, string? Error) Route(RecipeForm b, IReadOnlySet<int> selected)
    {
        var total = b.CementKg.Sum();
        if (total <= 0) return (b, null);
        if (selected.Count == 0) return (null, "لا يوجد سايلو إسمنت محدد؛ حدده من شاشة اختيار سيلوهات الإسمنت");
        if (selected.Count == 1)
        {
            int s = selected.First(); if (s < 1 || s > 4) return (null, "سايلو غير صالح");
            var c = new decimal[4]; c[s - 1] = total;
            return (b with { CementKg = c }, null);
        }
        var err = CementSiloPolicy.Validate(b, selected);
        return (err is null ? b : null, err);
    }
}
