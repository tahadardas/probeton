using System.Globalization;
using Propeton.Domain;
using Propeton.Infrastructure.Database;

namespace Propeton.Infrastructure.Plc;

/// <summary>
/// PLC time words D208..D282 are plain binary integers (ladder MAIN#575-582: BCD(024) D208 -> D1208 every scan, then TIM D1208..).
/// Seconds -> word uses the setting plc.time_words_per_second (default 10 = TIM unit 0.1 s). The scale is NOT site-verified.
/// Words the ladder re-copies from D480/D489.. at every batch start (<see cref="PlcTimeTable.Derived"/>) travel with the recipe instead.
/// </summary>
public static class PlcTimeSync
{
    public const int FirstWord = 208, LastWord = 282;
    public const ushort MaxWordValue = 9999; // BCD(024) overflows above 9999

    public static ushort? ToWord(decimal seconds, int perSecond, out string? error)
    {
        error = null;
        if (perSecond < 1) { error = "معامل الزمن غير صالح"; return null; }
        decimal v = Math.Round(seconds * perSecond, 0, MidpointRounding.AwayFromZero);
        if (v < 0 || v > MaxWordValue) { error = $"{seconds} ث تتجاوز مدى الكلمة (0..{MaxWordValue / (decimal)perSecond} ث بهذا المعامل)"; return null; }
        return (ushort)v;
    }

    /// <summary>Null when the word exceeds 9999 (not a plausible time value).</summary>
    public static decimal? FromWord(ushort w, int perSecond) => w > MaxWordValue || perSecond < 1 ? null : w / (decimal)perSecond;

    public static int PerSecond(SettingsService s) => s.GetInt("plc.time_words_per_second");

    /// <summary>Words written directly (the ones the ladder does not overwrite per batch). Arabic error if any value cannot be encoded.</summary>
    public static (IReadOnlyList<RecipeWord>? Words, string? Error) BuildWords(SettingsService s)
    {
        int ps = PerSecond(s); var list = new List<RecipeWord>();
        foreach (var p in PlcTimeTable.All.Where(x => x.RecipeSourceWord is null))
        {
            decimal sec = s.GetDecimal(p.Key);
            var raw = ToWord(sec, ps, out var err);
            if (raw is null) return (null, $"D{p.Word} {p.Title}: {err}");
            list.Add(new RecipeWord("T" + p.Word, p.Word, raw.Value, p.Title + $" = {sec.ToString("0.##", CultureInfo.InvariantCulture)} ث", "plc.time setting; binary word; scale not site-verified"));
        }
        foreach (var l in PlcWeightLimits.All)
        {
            int v = s.GetInt(l.Key); if (v < 0) continue;   // -1 = not set: never sent
            if (v > RecipeDownloadPlan.MaxWord) return (null, $"D{l.Word} {l.Tag}: القيمة خارج 0..{RecipeDownloadPlan.MaxWord}");
            list.Add(new RecipeWord("L" + l.Tag, l.Word, v, l.Title + " = " + v, "plc.limit setting; weight-unit word; site engineer approval"));
        }
        return (list, null);
    }

    /// <summary>Recipe-parameter words (D480, D489..D492, D496..D499) derived from the time settings, to be sent with every batch.</summary>
    public static Dictionary<int, int> RecipeWordsFrom(SettingsService s)
    {
        int ps = PerSecond(s); var d = new Dictionary<int, int>();
        foreach (var p in PlcTimeTable.All.Where(x => x.RecipeSourceWord is not null))
        {
            var w = ToWord(s.GetDecimal(p.Key), ps, out _);
            if (w is not null) d[p.RecipeSourceWord!.Value] = w.Value;
        }
        return d;
    }

    /// <summary>Time words + weighing limits in one go (read only).</summary>
    public static async Task<Dictionary<int, ushort>> ReadEverythingAsync(PlcLink link, CancellationToken ct = default)
    {
        var d = await ReadAllAsync(link, ct);
        foreach (var kv in await PlcWeightLimitsIo.ReadAllAsync(link, ct)) d[kv.Key] = kv.Value;
        return d;
    }

    /// <summary>Reads D208..D282 (read-only, 3 frames).</summary>
    public static async Task<Dictionary<int, ushort>> ReadAllAsync(PlcLink link, CancellationToken ct = default)
    {
        var d = new Dictionary<int, ushort>();
        for (int start = FirstWord; start <= LastWord; start += 25)
        {
            int n = Math.Min(25, LastWord - start + 1);
            var w = await link.Reader.ReadRawAsync(HostLinkArea.Dm, start, n, ct);
            for (int i = 0; i < n; i++) d[start + i] = w[i];
        }
        return d;
    }
}
