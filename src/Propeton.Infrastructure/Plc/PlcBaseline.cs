using System.Globalization;
using Propeton.Domain;
using Propeton.Infrastructure.Database;

namespace Propeton.Infrastructure.Plc;

/// <summary>
/// The PLC's own values (time words D208..D282 + weighing limits) as first read from the machine, kept in the settings DB ("plc.baseline_json", format "word=value,...")
/// so any changed field can be put back to what the machine originally had. Saved automatically before the first write and on demand.
/// </summary>
public static class PlcBaseline
{
    public const string Key = "plc.baseline_json";

    public static Dictionary<int, int> Load(SettingsService s)
    {
        var d = new Dictionary<int, int>(); var t = s.Get(Key);
        if (string.IsNullOrWhiteSpace(t)) return d;
        foreach (var p in t.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var kv = p.Split('=');
            if (kv.Length == 2 && int.TryParse(kv[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var w) && int.TryParse(kv[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var v)) d[w] = v;
        }
        return d;
    }

    public static string? Save(SettingsService s, IReadOnlyDictionary<int, ushort> words, string actor = "local") =>
        s.Set(Key, string.Join(",", words.OrderBy(k => k.Key).Select(k => k.Key.ToString(CultureInfo.InvariantCulture) + "=" + k.Value.ToString(CultureInfo.InvariantCulture))), actor);

    /// <summary>The original value of one setting as field text (seconds for time words, the signed word for limits), or null when no baseline exists for it.</summary>
    public static string? OriginalText(SettingsService s, string settingKey)
    {
        var b = Load(s); if (b.Count == 0) return null;
        if (settingKey.StartsWith("plc.time.d", StringComparison.Ordinal) && int.TryParse(settingKey.AsSpan(10), NumberStyles.Integer, CultureInfo.InvariantCulture, out var w) && b.TryGetValue(w, out var raw) && raw is >= 0 and <= ushort.MaxValue)
            return PlcTimeSync.FromWord((ushort)raw, PlcTimeSync.PerSecond(s))?.ToString("0.##", CultureInfo.InvariantCulture);
        if (PlcWeightLimits.ByKey(settingKey) is { } l && b.TryGetValue(l.Word, out var lv)) return unchecked((short)lv).ToString(CultureInfo.InvariantCulture);
        return null;
    }
}
