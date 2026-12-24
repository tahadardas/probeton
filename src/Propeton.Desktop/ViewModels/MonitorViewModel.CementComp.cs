using System.Globalization;
using System.IO;
using Propeton.Domain;
using Propeton.Infrastructure.Database;
using Propeton.Infrastructure.Diagnostics;
using Propeton.Infrastructure.Plc;

namespace Propeton.Desktop.ViewModels;

public sealed partial class MonitorViewModel
{
    private const string CementCapOriginalKey = SettingsCatalog.CementCapOriginalKey;

    /// <summary>MAIN#636..642: at every START the ladder cuts the learned cement compensation CMnINC (D374..D377) down to CnINCSNR (D566..D569), so the first
    /// batch of every run got the difference as extra cement. Just before START the cap of each silo in use is raised to what was learned, read back, and never
    /// beyond the machine's own cap plus the configured maximum. Returns an Arabic error (START must not be sent) or null.</summary>
    private async Task<string?> KeepCementCompensationAsync(RecipeForm batch)
    {
        if (_link is null || !_settings.GetBool("production.keep_cement_compensation")) return null;
        var scale = _settings.Read();
        decimal maxKg = _settings.GetInt("production.cement_comp_max_raise_kg");
        int maxRaise = (int)(scale.ToUnits(WeightKind.Cement, maxKg) ?? maxKg * Math.Max(1, _settings.GetInt("plc.weight_divisor")));
        var originals = _settings.Get(CementCapOriginalKey).Split(',', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Split('='))
            .Where(p => p.Length == 2).ToDictionary(p => int.Parse(p[0], CultureInfo.InvariantCulture), p => int.Parse(p[1], CultureInfo.InvariantCulture));
        try
        {
            for (int i = 0; i < 4 && i < batch.CementKg.Length; i++)
            {
                if (batch.CementKg[i] <= 0) continue;
                int word = 566 + i;
                int learned = unchecked((short)await _link.ReadWordAsync(374 + i)), cap = unchecked((short)await _link.ReadWordAsync(word));
                if (cap < 0 || learned <= cap) continue;
                if (!originals.TryGetValue(word, out var original))
                {
                    originals[word] = original = cap;   // kept BEFORE the first write, so the machine's own value is never lost
                    if (_settings.Set(CementCapOriginalKey, string.Join(",", originals.Select(x => x.Key.ToString(CultureInfo.InvariantCulture) + "=" + x.Value.ToString(CultureInfo.InvariantCulture))), "cement-comp") is { } failed)
                        return "تعذّر حفظ حد التعويض الأصلي: " + failed;
                }
                int target = Math.Min(learned, Math.Min(original + maxRaise, RecipeDownloadPlan.MaxWord));
                if (target <= cap) continue;
                await _link.WriteWordAsync(word, (ushort)target);
                if (await _link.ReadWordAsync(word) != target) return $"D{word}: القراءة لا تطابق المكتوب";
                SerialDiag.Log("CEMENT_CAP_RAISED", new Dictionary<string, object?> { ["word"] = word, ["from"] = cap, ["to"] = target, ["learned"] = learned, ["original"] = original });
            }
        }
        catch (Exception ex) when (ex is HostLinkException or TimeoutException or IOException or InvalidOperationException)
        { return "تعذّر ضبط حد تعويض الإسمنت: " + PlcErrorTranslator.Short(ex.Message); }
        return null;
    }
}
