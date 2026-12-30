using System.Globalization;
namespace Propeton.Domain;

/// <summary>One material of an interrupted batch: target, what the scale reached (peak), and the proposed remainder.</summary>
public sealed record RecoveryLine(string Key, string Name, decimal Target, decimal Delivered, decimal Remaining);

public sealed record RecoveryPlan(ConsumptionRecord Source, IReadOnlyList<RecoveryLine> Lines, IReadOnlyList<string> Warnings)
{
    public decimal TotalRemaining => Lines.Sum(l => l.Remaining);
}

/// <summary>
/// Pure: from an interrupted batch (INCOMPLETE consumption record) proposes the quantities still to be dispensed. The technician reviews/edits them and
/// approves; nothing here talks to the PLC. "Delivered" is the PEAK weight each scale reached, so it can include material still on the scale.
/// </summary>
public static class BatchRecovery
{
    public static string? KeyOf(ConsumptionItem i)
    {
        string suffix = i.Material.Length > 0 && char.IsDigit(i.Material[^1]) ? i.Material[^1].ToString() : "";
        return i.Group switch { "AGG" when suffix is "1" or "2" or "3" or "4" => "AGG" + suffix, "CEM" when suffix is "1" or "2" or "3" or "4" => "CEM" + suffix, "WAT" => "WAT", "ADD" => "ADD", _ => null };
    }

    public static bool IsInterrupted(ConsumptionRecord r) => r.Status.StartsWith("INCOMPLETE", StringComparison.Ordinal) && !r.Status.EndsWith("_PANEL", StringComparison.Ordinal)
        && !r.Status.EndsWith("_MULTI", StringComparison.Ordinal);   // a stopped multi-cycle run cannot be re-fed as one pass (its remainder is several mixer loads)

    public static RecoveryPlan? Plan(ConsumptionRecord r, out string? error)
    {
        error = null;
        if (!IsInterrupted(r)) { error = "السجل ليس خلطة متوقفة من البرنامج."; return null; }
        var lines = new List<RecoveryLine>(); var warn = new List<string>();
        foreach (var it in r.Items)
        {
            if (KeyOf(it) is not { } key || it.TargetKg is not { } t) continue;
            decimal rem = Math.Max(0, Math.Round(t - it.ActualKg, 1, MidpointRounding.AwayFromZero));
            lines.Add(new(key, it.Material, t, it.ActualKg, rem));
            if (it.ActualKg > t) warn.Add($"{it.Material}: نزل أكثر من الهدف بـ {(it.ActualKg - t).ToString("0.#", CultureInfo.InvariantCulture)} كغ — المتبقي صفر.");
        }
        if (r.Items.Any(i => i.Material == ConsumptionItem.UnallocatedCement) && lines.Where(l => l.Key.StartsWith("CEM", StringComparison.Ordinal)).ToList() is { Count: > 0 } cem)
        {   // the total still owed is known, which silo already gave what is not: it is offered once, on the silo with the largest share
            decimal left = Math.Max(0, Math.Round(cem.Sum(l => l.Target) - r.Actual("CEM"), 1, MidpointRounding.AwayFromZero));
            var main = cem.MaxBy(l => l.Target)!;
            foreach (var l in cem) lines[lines.IndexOf(l)] = l with { Remaining = l == main ? left : 0 };
            warn.Add($"توزيع الإسمنت على السايلوات غير مؤكد: المتبقي الإجمالي {left.ToString("0.#", CultureInfo.InvariantCulture)} كغ وُضع على {main.Name}. تحقق من السايلو قبل الاعتماد.");
        }
        if (lines.Count == 0) { error = "لا توجد أهداف معروفة لهذه الخلطة (بدأت من لوحة الـPLC)؛ لا يمكن حساب المتبقي."; return null; }
        if (lines.All(l => l.Remaining <= 0)) { error = "كل المواد بلغت أهدافها؛ لا متبقي لإعادة تفعيله."; return null; }
        if (lines.All(l => l.Delivered <= 0)) warn.Add("لم يُسجَّل نزول أي مادة: الخلطة بكاملها متبقية.");
        if (r.Status == "INCOMPLETE_CRASH") warn.Add("سُجّلت آخر قراءة قبل توقف البرنامج فجأة؛ قد يكون الـPLC تابع التحميل بعدها. تحقق من الواقع قبل الاعتماد.");
        warn.Add("«نزل» = أعلى وزن بلغه كل ميزان. قد يشمل مادة ما زالت على الميزان ولم تصل الخلاط؛ تحقق فعلياً من الميزان والخلاط وعدّل الكمية.");
        return new RecoveryPlan(r, lines, warn);
    }

    /// <summary>Absolute kg for the completion batch from the technician-approved quantities (key → kg). Returns an Arabic error when invalid.</summary>
    public static (RecipeForm? Batch, string? Error) ToBatch(RecoveryPlan p, IReadOnlyDictionary<string, decimal> approved)
    {
        decimal Get(string k) => approved.TryGetValue(k, out var v) ? v : 0m;
        foreach (var kv in approved) if (kv.Value < 0) return (null, "الكميات لا تكون سالبة.");
        var agg = new decimal[4]; var cem = new decimal[4];
        for (int i = 0; i < 4; i++) { agg[i] = Get("AGG" + (i + 1)); cem[i] = Get("CEM" + (i + 1)); }
        var b = new RecipeForm(0, 1, "تكملة " + p.Source.Recipe, "RECOV", agg, cem, Get("WAT"), Get("ADD"), 0);
        if (b.TotalKg <= 0) return (null, "لا توجد كمية للتنزيل.");
        if (RecipeFormRules.Validate(b) is { } e) return (null, e);
        return (b, null);
    }
}
