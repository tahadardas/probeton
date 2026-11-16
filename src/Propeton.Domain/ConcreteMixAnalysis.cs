using System.Globalization;

namespace Propeton.Domain;

/// <summary>Reference limits (advisory only — never blocks saving). Sources: EN 206 Table F.1 (recommended values; national annexes differ),
/// EN 206 slump classes S1–S5, ACI 211.1 Table (non-air-entrained mixing water), ASTM C138 (density/yield).</summary>
public static class ConcreteReference
{
    public sealed record Exposure(string Code, decimal? MaxWc, int? MinCementKgM3, string MinClass);
    public static readonly IReadOnlyList<Exposure> Exposures = new Exposure[]
    {
        new("X0", null, null, "C12/15"), new("XC1", 0.65m, 260, "C20/25"), new("XC2", 0.60m, 280, "C25/30"), new("XC3", 0.55m, 280, "C30/37"),
        new("XC4", 0.50m, 300, "C30/37"), new("XD1", 0.55m, 300, "C30/37"), new("XD2", 0.55m, 300, "C35/45"), new("XD3", 0.45m, 320, "C35/45"),
        new("XS1", 0.50m, 300, "C30/37"), new("XS2", 0.45m, 320, "C35/45"), new("XS3", 0.45m, 340, "C35/45"),
    };
    public static Exposure? FindExposure(string? code) => Exposures.FirstOrDefault(e => string.Equals(e.Code, code?.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>EN 206 slump class → (min, max) mm; S5 open-ended.</summary>
    public static readonly IReadOnlyDictionary<string, (int Min, int Max)> SlumpClasses = new Dictionary<string, (int, int)>(StringComparer.OrdinalIgnoreCase)
    { ["S1"] = (10, 40), ["S2"] = (50, 90), ["S3"] = (100, 150), ["S4"] = (160, 210), ["S5"] = (220, 400) };

    static readonly int[] Sizes = { 10, 12, 19, 25, 38, 50, 75 }; // nominal 9.5/12.5/19/25/37.5/50/75
    // ACI 211.1 non-air-entrained, kg/m³ : slump 25–50, 75–100, 150–175
    static readonly int[][] Water = { new[] { 207, 199, 190, 179, 166, 154, 130 }, new[] { 228, 216, 205, 193, 181, 169, 145 }, new[] { 243, 228, 216, 202, 190, 178, 160 } };
    /// <summary>Approximate mixing water (kg/m³) for the slump class and max aggregate (mm); null when outside table.</summary>
    public static int? AciWater(string slumpClass, int maxAggMm)
    {
        int row = slumpClass.ToUpperInvariant() switch { "S1" => 0, "S2" => 0, "S3" => 1, "S4" => 2, "S5" => 2, _ => -1 };
        if (row < 0 || maxAggMm <= 0) return null;
        int col = Array.FindIndex(Sizes, s => maxAggMm <= s); if (col < 0) col = Sizes.Length - 1;
        return Water[row][col];
    }
}

public enum MixStatus { Info, Ok, Warn, Bad }
public sealed record MixMetric(string Name, string Value, string Reference, MixStatus Status, string Note);

public sealed record MixInput(decimal CementKg, decimal WaterKg, decimal SandKg, decimal CoarseKg, decimal AdditiveKg, decimal BatchM3,
    string Exposure = "", string SlumpClass = "", int MaxAggMm = 0);

/// <summary>Pure calculator: derives technical parameters from a recipe (kg per batch) and a batch volume (m³).
/// Densities assumed (typical, advisory): cement 3.15, aggregate 2.65, water 1.0 t/m³; additive volume ignored (≤ ~1%).</summary>
public static class ConcreteMixAnalysis
{
    public const decimal SgCement = 3.15m, SgAgg = 2.65m;
    static string N(decimal v, int d = 2) => v.ToString("0." + new string('0', d), CultureInfo.InvariantCulture);

    public static IReadOnlyList<MixMetric> Analyze(MixInput m)
    {
        var l = new List<MixMetric>();
        if (m.BatchM3 <= 0) { l.Add(new("حجم الخلطة", "—", "", MixStatus.Bad, "أدخل حجم الخلطة (م³) لحساب الكميات لكل م³")); return l; }
        decimal agg = m.SandKg + m.CoarseKg, k = 1m / m.BatchM3;
        decimal c = m.CementKg * k, w = m.WaterKg * k, a = agg * k, total = (m.CementKg + m.WaterKg + agg + m.AdditiveKg) * k;
        l.Add(new("إسمنت لكل م³", N(c, 0) + " كغ/م³", "", MixStatus.Info, ""));
        l.Add(new("ماء لكل م³", N(w, 0) + " كغ/م³", "", MixStatus.Info, ""));
        l.Add(new("ركام لكل م³", N(a, 0) + " كغ/م³", "", MixStatus.Info, ""));
        l.Add(new("الكثافة النظرية", N(total, 0) + " كغ/م³", "2200–2600 (ASTM C138 / عادي)", total is >= 2200 and <= 2600 ? MixStatus.Ok : MixStatus.Warn,
            total is >= 2200 and <= 2600 ? "ضمن المعتاد للخرسانة العادية" : "خارج المعتاد: راجع الكميات أو حجم الخلطة"));

        var ex = ConcreteReference.FindExposure(m.Exposure);
        if (c <= 0) { l.Add(new("نسبة ماء/إسمنت", "—", "", MixStatus.Bad, "لا يوجد إسمنت")); return l; }
        decimal wc = w / c;
        string wcRef = ex?.MaxWc is { } mx ? $"≤ {N(mx)} ({ex.Code}, EN 206 F.1)" : "—";
        var wcSt = ex?.MaxWc is { } mx2 ? (wc <= mx2 ? MixStatus.Ok : wc <= mx2 + 0.02m ? MixStatus.Warn : MixStatus.Bad) : MixStatus.Info;
        l.Add(new("نسبة ماء/إسمنت (w/c)", N(wc), wcRef, wcSt, wcSt == MixStatus.Bad ? "أعلى من الحد المسموح لفئة التعرض" : ""));
        if (ex?.MinCementKgM3 is { } mc) l.Add(new("أدنى محتوى إسمنت", N(c, 0) + " كغ/م³", $"≥ {mc} ({ex.Code})", c >= mc ? MixStatus.Ok : c >= mc - 10 ? MixStatus.Warn : MixStatus.Bad, c >= mc ? "" : "أقل من الحد الأدنى لفئة التعرض (EN 206 يسمح −10 كغ للمطابقة)"));
        if (ex != null) l.Add(new("أدنى صنف مقاومة", ex.MinClass, "EN 206 F.1", MixStatus.Info, "يُقارَن يدوياً مع كود الخلطة"));
        l.Add(new("ماء/ركام", N(a > 0 ? w / a : 0, 3), "≈ 0.07–0.10 عادي", a > 0 && w / a is >= 0.06m and <= 0.12m ? MixStatus.Ok : MixStatus.Warn, ""));
        l.Add(new("ركام/إسمنت", N(m.CementKg > 0 ? agg / m.CementKg : 0, 2), "≈ 4–7 عادي", m.CementKg > 0 && agg / m.CementKg is >= 3.5m and <= 8m ? MixStatus.Ok : MixStatus.Warn, ""));
        if (agg > 0) { decimal fine = m.SandKg / agg * 100; l.Add(new("نسبة الرمل من الركام", N(fine, 1) + " %", "≈ 35–50 %", fine is >= 30 and <= 55 ? MixStatus.Ok : MixStatus.Warn, "")); }
        if (m.CementKg > 0 && m.AdditiveKg > 0) { decimal ap = m.AdditiveKg / m.CementKg * 100; l.Add(new("المضاف % من الإسمنت", N(ap) + " %", "≈ 0.3–2.0 % (EN 934-2 ≤ 5 %)", ap <= 5 ? (ap is >= 0.2m and <= 2.5m ? MixStatus.Ok : MixStatus.Warn) : MixStatus.Bad, ap > 5 ? "يتجاوز حد EN 206 للمضافات" : "")); }
        // absolute volume → entrapped air estimate
        decimal vol = (c / SgCement + w + a / SgAgg) / 1000m; // m³ per m³
        decimal air = (1m - vol) * 100;
        l.Add(new("هواء/فراغ تقديري", N(air, 1) + " %", "1–3 % بلا مواد هوائية", air is >= 0 and <= 4 ? MixStatus.Ok : MixStatus.Warn, "مبني على كثافات نموذجية (إسمنت 3.15، ركام 2.65) — تقريبي"));
        if (ConcreteReference.SlumpClasses.TryGetValue(m.SlumpClass ?? "", out var sc) && ConcreteReference.AciWater(m.SlumpClass!, m.MaxAggMm) is { } aci)
        {
            decimal diff = w - aci;
            l.Add(new("الماء مقابل ACI 211.1", N(w, 0) + " كغ/م³", $"≈ {aci} (هبوط {sc.Min}–{sc.Max} مم، ركام {m.MaxAggMm} مم)", Math.Abs(diff) <= 25 ? MixStatus.Ok : MixStatus.Warn,
                diff > 25 ? "الماء أعلى من المقدّر: تحقق من وجود ملدّن/رطوبة الركام" : diff < -25 ? "الماء أقل من المقدّر: يلزم ملدّن عادةً" : ""));
        }
        return l;
    }
}
