namespace Propeton.Domain;

public enum WeightKind { Aggregate, Cement, Water, Additive }

/// <summary>
/// PLC weight words are in the HMI's own units (kg = word × gain, e.g. aggregate 0.28125: AGBASAG 231 = 65 kg, a 432 kg load reads 1536).
/// Gain 0 = not calibrated for that scale: fall back to the legacy integer divisor for reading and the legacy multiplier for writing.
/// </summary>
public sealed record WeightScale(decimal Agg, decimal Cem, decimal Wat, decimal Add, int Divisor)
{
    public static WeightScale Legacy(int divisor = 1) => new(0, 0, 0, 0, Math.Max(1, divisor));
    public decimal Configured(WeightKind k) => k switch { WeightKind.Aggregate => Agg, WeightKind.Cement => Cem, WeightKind.Water => Wat, _ => Add };
    public bool Has(WeightKind k) => Configured(k) > 0;
    /// <summary>Word → kg.</summary>
    public decimal ToKg(WeightKind k, decimal units) => Has(k) ? units * Configured(k) : units / Divisor;
    /// <summary>kg → word, or null when this scale has no gain (caller uses the legacy multiplier).</summary>
    public decimal? ToUnits(WeightKind k, decimal kg) => Has(k) ? Math.Round(kg / Configured(k), 0, MidpointRounding.AwayFromZero) : null;
    /// <summary>Kind from a PLC tag name (AG*, CM*/DARACM*, SU*/DARASU*, KT*/DARAKT*).</summary>
    public static WeightKind KindOf(string tag)
    {
        var t = (tag ?? "").Trim().ToUpperInvariant(); if (t.StartsWith("DARA", StringComparison.Ordinal)) t = t[4..];
        return t.StartsWith("CM", StringComparison.Ordinal) ? WeightKind.Cement : t.StartsWith("SU", StringComparison.Ordinal) ? WeightKind.Water : t.StartsWith("KT", StringComparison.Ordinal) ? WeightKind.Additive : WeightKind.Aggregate;
    }
}
