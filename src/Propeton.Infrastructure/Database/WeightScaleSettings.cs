using Propeton.Domain;

namespace Propeton.Infrastructure.Database;

public static class WeightScaleSettings
{
    /// <summary>Per-scale word→kg gains from settings (plc.gain_*), with the legacy divisor as fallback.</summary>
    public static WeightScale Read(this SettingsService s) => new(s.GetDecimal("plc.gain_agg"), s.GetDecimal("plc.gain_cem"), s.GetDecimal("plc.gain_wat"), s.GetDecimal("plc.gain_add"), Math.Max(1, s.GetInt("plc.weight_divisor")));
}
