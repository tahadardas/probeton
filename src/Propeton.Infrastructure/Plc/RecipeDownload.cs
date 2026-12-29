using System.Globalization;
using Propeton.Domain;
using Propeton.Infrastructure.Database;

namespace Propeton.Infrastructure.Plc;

/// <summary>One DM word of the per-batch recipe download, with its evidence.</summary>
public sealed record RecipeWord(string Tag, int Word, int Value, string Meaning, string Source);

public sealed record RecipeDownloadParams(int Scale, IReadOnlyDictionary<int, int> ParamWords, WeightScale? Gains = null, int Passes = 1)
{
    /// <summary>Legacy defaults (Probeton PARECORD: mix 20, discharge 20, stepped open 2/2, accumulating bunker 12). Others 0. Units NOT verified on site.</summary>
    public static readonly IReadOnlyDictionary<int, int> LegacyDefaults = new Dictionary<int, int>
    {
        [480] = 0, [482] = 0, [483] = 0, [484] = 0, [485] = 0, [486] = 0, [487] = 0,
        [489] = 20, [490] = 20, [491] = 2, [492] = 2, [496] = 12, [497] = 0, [498] = 0, [499] = 0, [502] = 0
    };
    public static string SettingKey(int word) => "recipe.plc_param.d" + word.ToString(CultureInfo.InvariantCulture);
}

/// <summary>
/// The legacy Probeton "URTBAS" register set: values the PC writes into the PLC before each batch (the ladder clears them at MAIN#47).
/// Only these DM words, within these ranges, may be written besides the named commands. D27 (SKT3IST) is deliberately not writable. D31 (SANAPER = number of weighing passes) MUST be >= 1: the ladder copies it to AGANPER (D14) and sets _601M (aggregate group done) when AGR1PER > AGANPER, so 0 skips all weighing (verified live 2026-11-09).
/// </summary>
public static class RecipeDownloadPlan
{
    public const int MaxWord = 32767;
    private static readonly (string Tag, int Word, string Meaning)[] Param =
    {
        ("SAGECSR",480,"تأخير تفريغ الركام"),("SAG1HAS",482,"ركام 1 وزن دقيق"),("SAG2HAS",483,"ركام 2 وزن دقيق"),("SAG3HAS",484,"ركام 3 وزن دقيق"),
        ("SAG4HAS",485,"ركام 4 وزن دقيق"),("SAG5HAS",486,"ركام 5 وزن دقيق"),("SAG6HAS",487,"ركام 6 وزن دقيق"),
        ("SMXKRSR",489,"زمن خلط الخلاط"),("SMXBOSR",490,"زمن تفريغ الخلاط"),("SMXACSR",491,"فتح تدريجي: تطبيق"),("SMXBKSR",492,"فتح تدريجي: انتظار"),
        ("SBBBOSR",496,"زمن تفريغ حاوية التجميع"),("SCMGCSR",497,"تأخير تفريغ الإسمنت"),("SSUGCSR",498,"تأخير تفريغ الماء"),("SKTGCSR",499,"تأخير تفريغ المضاف"),("PERMKUP",502,"وحدة/Per")
    };

    /// <summary>Words the plan may write, with allowed value range. Everything else is refused by the guard.</summary>
    public static IReadOnlyDictionary<int, (ushort Min, ushort Max)> WordRanges { get; } = BuildRanges();
    /// <summary>Everything a control session may write besides registered commands: recipe words, and the four silo-redirect words as 0/1 only.</summary>
    public static IReadOnlyDictionary<int, (ushort Min, ushort Max)> GuardRanges { get; } = WordRanges
        .Concat(Enumerable.Range(CementRedirect.FirstWord, 4).Select(w => KeyValuePair.Create(w, ((ushort)0, (ushort)1))))
        // cut one material (GateCut): SKIP only 1, HATA only cleared, INC restored to the value read before the cut.
        // The aggregates' HATA (D678..D681, signed) may also take a value: compensation of an excess, only on the operator's word, read back.
        .Concat(GateCut.All.SelectMany(c => new[] { KeyValuePair.Create(c.Skip, ((ushort)1, (ushort)1)), KeyValuePair.Create(c.Hata, ((ushort)0, c.Hata is >= 678 and <= 681 ? ushort.MaxValue : (ushort)0)), KeyValuePair.Create(c.Inc, ((ushort)0, ushort.MaxValue)) }))
        .ToDictionary(x => x.Key, x => x.Value);
    private static Dictionary<int, (ushort, ushort)> BuildRanges()
    {
        var d = new Dictionary<int, (ushort, ushort)>();
        foreach (var w in new[] { 16, 17, 18, 19, 20, 21, 22, 23, 24, 25, 26, 28, 30 }) d[w] = (0, (ushort)MaxWord);
        d[31] = (1, 99); // SANAPER: number of cycles (batches) the PLC runs per START; the ladder repeats weighing/mixing/discharge with the same weights until MXPER > ANAPER (MAIN#545)
        foreach (var p in Param) d[p.Word] = (0, (ushort)MaxWord);
        for (int w = PlcTimeSync.FirstWord; w <= PlcTimeSync.LastWord; w++) d[w] = (0, PlcTimeSync.MaxWordValue); // time parameters (binary, ladder converts to BCD)
        foreach (var l in PlcWeightLimits.All) d[l.Word] = (0, (ushort)MaxWord); // weighing thresholds (BASAG/SONAG/VKNAG): site-engineer edits with confirmation, read-back verified
        return d;
    }

    public static string FineKey(int aggregate) => "recipe.fine_kg.ag" + aggregate.ToString(CultureInfo.InvariantCulture);
    public static RecipeDownloadParams ParamsFrom(SettingsService s, int? cycles = null)
    {
        var map = new Dictionary<int, int>();
        var fromTimes = PlcTimeSync.RecipeWordsFrom(s); // D480/D489..D499 are re-copied into D208..D240 by the ladder: single source = plc.time.* settings
        foreach (var p in Param) map[p.Word] = fromTimes.TryGetValue(p.Word, out var tv) ? tv : s.GetInt(RecipeDownloadParams.SettingKey(p.Word));
        // Fine-weighing value per aggregate (legacy "Hassas Tartım", RDEFAULT/PARECORD = 200 kg): the ladder copies D482..D487 into AGnHAS at every start (MAIN#236)
        // and closes gate 1 at target-HAS, gate 2 at target (MAIN#251/253). Sending 0 keeps BOTH gates open up to the target -> overweight aggregates.
        var gains = s.Read(); int legacyScale = s.GetInt("recipe.plc_weight_scale");
        for (int i = 0; i < 6; i++)
        {
            decimal kg = s.GetInt(FineKey(i + 1));
            map[482 + i] = (int)Math.Clamp(gains.ToUnits(WeightKind.Aggregate, kg) ?? Math.Round(kg * legacyScale, 0, MidpointRounding.AwayFromZero), 0, MaxWord);
        }
        return new(s.GetInt("recipe.plc_weight_scale"), map, s.Read(), Math.Clamp(cycles ?? s.GetInt("recipe.plc_passes"), 1, 99));
    }

    /// <summary>Returns the ordered words, or an Arabic error. Pure.</summary>
    public static (IReadOnlyList<RecipeWord>? Words, string? Error) Build(RecipeForm r, int batchNo, RecipeDownloadParams p, TagCatalog cat)
    {
        if (RecipeFormRules.Validate(r) is { } e) return (null, e);
        if (p.Scale < 1) return (null, "معامل الوزن غير صالح");
        const string src = "legacy URTBAS register; ladder clears at MAIN#47; words = kg / per-scale gain (verified from PLC parameters 65/55/27/3000 kg)";
        var w = new List<RecipeWord>();
        string? err = null;
        void Add(string tag, int word, decimal raw, string meaning, bool scale)
        {
            decimal v = raw;
            if (scale) v = p.Gains?.ToUnits(WeightScale.KindOf(tag.Replace("SAG", "AG").Replace("SCM", "CM").Replace("SSU", "SU").Replace("SKT", "KT")), raw) ?? Math.Round(raw * p.Scale, 0, MidpointRounding.AwayFromZero);
            if (v < 0 || v > MaxWord) { err ??= $"القيمة {v} للوسم {tag} خارج 0..{MaxWord} (راجع معامل الوزن)"; return; }
            w.Add(new RecipeWord(tag, word, (int)v, meaning, src));
        }
        for (int i = 0; i < 6; i++) Add("SAG" + (i + 1) + "IST", 16 + i, i < 4 ? r.AggregatesKg[i] : 0, "ركام " + (i + 1) + " (كغ)", true);
        for (int i = 0; i < 4; i++) Add("SCM" + (i + 1) + "IST", 22 + i, r.CementKg[i], "إسمنت " + (i + 1) + " (كغ)", true);
        Add("SSU1IST", 26, r.WaterKg, "ماء (كغ)", true);
        Add("SKT1IST", 28, r.AdditiveKg, "مضاف (كغ)", true);
        Add("SURTNO", 30, batchNo, "رقم الصبّة", false);
        Add("SANAPER", 31, Math.Clamp(p.Passes, 1, 99), "عدد الدورات/الخلطات في هذا البدء (يجب ≥ 1)", false);
        foreach (var q in Param) Add(q.Tag, q.Word, p.ParamWords.TryGetValue(q.Word, out var pv) ? pv : RecipeDownloadParams.LegacyDefaults[q.Word], q.Meaning, false);
        if (err is not null) return (null, err);
        foreach (var x in w)
        {
            if (!cat.TryGet(x.Tag, out var t) || t.Address.Area != PlcArea.Dm || t.Address.IsBit || t.Address.Word != x.Word)
                return (null, $"الوسم {x.Tag} لا يطابق D{x.Word} في الكتالوج");
            if (!WordRanges.ContainsKey(x.Word)) return (null, $"D{x.Word} خارج قائمة السماح");
        }
        return (w, null);
    }
}

public sealed record RecipeDownloadResult(bool Ok, string Detail, int Written, IReadOnlyList<string> Lines);

public static class RecipeDownloader
{
    /// <summary>Writes every word once (never resends after a timeout), reads each back, and aborts at the first mismatch. Does NOT send START.</summary>
    public static async Task<RecipeDownloadResult> RunAsync(PlcLink link, IReadOnlyList<RecipeWord> words, CancellationToken ct = default)
    {
        var lines = new List<string>(); int n = 0;
        if (!link.WritesAllowed) return new(false, "الوضع قراءة فقط", 0, lines);
        foreach (var x in words)
        {
            try
            {
                await link.WriteWordAsync(x.Word, (ushort)x.Value, ct);
                n++;
                int back = await link.ReadWordAsync(x.Word, ct);
                if (back != x.Value) { lines.Add($"D{x.Word} {x.Tag}: كُتب {x.Value} وقُرئ {back} ✗"); return new(false, $"عدم تطابق عند D{x.Word}؛ توقّف قبل البدء", n, lines); }
                lines.Add($"D{x.Word} {x.Tag} = {x.Value} ✓");
            }
            catch (TimeoutException) { lines.Add($"D{x.Word} {x.Tag}: انتهت المهلة — النتيجة غير معروفة (لا إعادة إرسال)"); return new(false, $"مهلة عند D{x.Word}؛ تحقّق بالقراءة قبل أي إجراء", n, lines); }
            catch (Exception ex) when (ex is HostLinkException or InvalidOperationException or IOException)
            { lines.Add($"D{x.Word} {x.Tag}: {PlcErrorTranslator.Short(ex.Message)}"); return new(false, PlcErrorTranslator.Short(ex.Message), n, lines); }
        }
        return new(true, $"كُتبت {n} كلمة وتحقّقت بالقراءة", n, lines);
    }
}
