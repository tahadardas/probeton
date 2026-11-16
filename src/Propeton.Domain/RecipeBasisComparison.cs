using System.Globalization;
namespace Propeton.Domain;

public sealed record BasisRow(string Name, decimal RecipeValue, decimal PerBatchKg, decimal PerM3Kg, decimal DiffKg, decimal Ratio, int WordPerBatch, int WordPerM3);

public sealed record BasisComparison(decimal OrderM3, decimal MaxBatchM3, int BatchCount, decimal BatchM3, IReadOnlyList<BasisRow> Rows,
    decimal TotalPerBatchKg, decimal TotalPerM3Kg, decimal MaxRoundingErrorKg, string Verdict);

/// <summary>
/// Pure comparison of the two ways to read the recipe numbers, for ONE batch of an order.
/// Evidence (PI150-04T ladder): the PLC copies SAGnIST/SCMnIST/... straight into the batch target registers (XFER, no multiplication by volume),
/// so the PC must always send absolute kg for one batch. The only question is how the PC derives that number from the stored recipe.
/// </summary>
public static class RecipeBasisComparator
{
    public static BasisComparison? Compare(RecipeForm r, decimal orderM3, decimal maxBatchM3, int plcScale, out string? error)
    {
        error = null;
        var (split, e) = OrderPlanner.Split(orderM3, maxBatchM3);
        if (split is null) { error = e; return null; }
        if (plcScale < 1) { error = "معامل الوزن غير صالح"; return null; }
        var pb = OrderPlanner.ForBatch(r, split.VolumeM3, RecipeBasis.PerBatch, maxBatchM3);
        var pm = OrderPlanner.ForBatch(r, split.VolumeM3, RecipeBasis.PerM3, maxBatchM3);
        int Word(decimal kg) => (int)Math.Round(kg * plcScale, 0, MidpointRounding.AwayFromZero);
        var rows = new List<BasisRow>();
        decimal maxRound = 0;
        decimal exactF = split.VolumeM3 / maxBatchM3;
        void Add(string name, decimal rec, decimal a, decimal b)
        {
            if (rec == 0 && a == 0 && b == 0) return;
            maxRound = Math.Max(maxRound, Math.Abs(a - rec * exactF));
            rows.Add(new(name, rec, a, b, b - a, a == 0 ? 0 : Math.Round(b / a, 3), Word(a), Word(b)));
        }
        for (int i = 0; i < 4; i++) Add("ركام " + (i + 1), r.AggregatesKg[i], pb.AggregatesKg[i], pm.AggregatesKg[i]);
        for (int i = 0; i < 4; i++) Add("إسمنت " + (i + 1), r.CementKg[i], pb.CementKg[i], pm.CementKg[i]);
        Add("ماء", r.WaterKg, pb.WaterKg, pm.WaterKg);
        Add("مضاف", r.AdditiveKg, pb.AdditiveKg, pm.AdditiveKg);
        decimal ta = rows.Sum(x => x.PerBatchKg), tb = rows.Sum(x => x.PerM3Kg);
        var inv = CultureInfo.InvariantCulture;
        string verdict =
            "الدليل: الـLadder ينسخ SAGnIST/SCMnIST… إلى سجلات هدف الخلطة مباشرةً (XFER) دون ضرب بالحجم، فالمطلوب إرسال كغ مطلقة لصبّة واحدة.\n" +
            $"الأساس المعتمد (بتأكيد المهندس): أرقام الوصفة كغ لكل 1 م³؛ الصبّة {split.VolumeM3.ToString("0.###", inv)} م³ ⇒ مجموع {tb.ToString("0.#", inv)} كغ تُرسل للـPLC (كل رقم × حجم الصبّة).\n" +
            $"لو فُسِّرت الأرقام كلخلطة كاملة بسعة {maxBatchM3.ToString("0.##", inv)} م³: المجموع {ta.ToString("0.#", inv)} كغ، أي ×{(tb == 0 ? 0 : Math.Round(ta / tb, 2)).ToString("0.##", inv)} من المعتمد" +
            (Math.Abs(tb - ta) > 1 ? " — فرق كبير يظهر كزيادة/نقص فادح في الوزن." : " — فرق مهمل.") + "\n" +
            "الحكم: «لكل م³» هو الأساس الصحيح لأرقامك؛ استخدم «لكل خلطة» فقط إن كانت الأرقام فعلاً لخلطة كاملة.";
        return new BasisComparison(orderM3, maxBatchM3, split.Count, split.VolumeM3, rows, ta, tb, maxRound, verdict);
    }
}
