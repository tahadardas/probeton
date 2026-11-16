namespace Propeton.Infrastructure.Plc;

public sealed record StageDef(string Id, string NameAr, string[] Bits);

/// <summary>
/// Which PLC OUTPUT bits (CIO 72.00–75.06, names from the PI150-04T symbol table / legacy INOUT list) mean "this production stage is acting now".
/// Read-only. Output names come from the program, not from site tests.
/// </summary>
public static class StageMap
{
    public const string Aggregates = "agg", Cement = "cem", Water = "wat", Additive = "add", Discharge = "dis";
    public static readonly IReadOnlyList<StageDef> All = new[]
    {
        new StageDef(Aggregates, "ركام", new[] { "QAG11AC","QAG12AC","QAG21AC","QAG22AC","QAG31AC","QAG32AC","QAG41AC","QAG42AC","QAG51AC","QAG52AC","QAG61AC","QAG62AC","QWB1ST","QWB2ST","QBESLST","QBBAC" }),
        new StageDef(Cement, "سمنت", new[] { "QCM1ST","QCM2ST","QCM3ST","QCM4ST","QCMKLAC","QCM12ST","QCM22ST","QCM32ST","QCM42ST" }),
        new StageDef(Water, "ماء", new[] { "QSU11AC","QSU12AC","QSU21AC","QSU22AC","QSUKLAC" }),
        new StageDef(Additive, "مضاف", new[] { "QKT1ST","QKT2ST","QKTKLAC" }),
        new StageDef(Discharge, "تفريغ", new[] { "QMX1AC","QMX2AC" }),
    };
    public static IEnumerable<string> AllBits => All.SelectMany(s => s.Bits).Distinct();
    /// <summary>
    /// MEASURED net weight per item = ladder *OLC words ("ölçülen", D128–D141): AGnOLC = AGR1LCR - AG1DARA written when bunker n finishes (MAIN#500/520/540/560).
    /// NOTE: AG*IST (D0–D13) are the REQUESTED amounts ("istenen", copied from the recipe MAIN#236/482) and must NOT be shown as measured.
    /// </summary>
    public static readonly string[] AggWeights = { "AG1OLC","AG2OLC","AG3OLC","AG4OLC","AG5OLC","AG6OLC" };
    public static readonly string[] CemWeights = { "CM1OLC","CM2OLC","CM3OLC","CM4OLC" };
    public static readonly string[] WatWeights = { "SU1OLC","SU2OLC" };
    public static readonly string[] AddWeights = { "KT1OLC","KT2OLC" };
    /// <summary>Live gross scale readings (load cell → analog 2001–2004 → D144/D146/D147/D148; the numbers the PLC panel shows) and the tare words used for the live net of the active item.</summary>
    public static readonly string[] LiveScale = { "AGR1LCR","CMLCR","SU1LCR","KT1LCR" };
    public static readonly string[] Tares = { "AG1DARA","DARACM1","DARASU1","DARAKT1" };
    /// <summary>Interlock bits/words of the aggregate start path (MAIN#244 MAGR1EN, #675 MAG1SRT, #682.. QAGnmAC), read to explain why gates did not open.</summary>
    public static readonly string[] StallTags = { "ISYSOK","GIPLISL","GKMPFLT","IWB1OK","GAGR1MX","GAGR1DH","OTOONS","MAGR1EN","AGBASAG","AGR1LCR" };
    public static IEnumerable<string> LiveTags => LiveScale.Concat(Tares).Concat(StallTags).Distinct();
    /// <summary>
    /// Run totals kept by the ladder (DINT, same units as the *OLC words): each time an item is finalised for a cycle the ladder adds its OLC to *TOP
    /// (MAIN _612M/_731M/_767M/_788M) and clears them only at reset (MAIN#46 BSET AG1IST..D59). Used to split a multi-cycle run into per-cycle consumption.
    /// </summary>
    public static readonly string[] AggTops = { "AG1TOP","AG2TOP","AG3TOP","AG4TOP","AG5TOP","AG6TOP" };
    public static readonly string[] CemTops = { "CM1TOP","CM2TOP","CM3TOP","CM4TOP" };
    public static readonly string[] WatTops = { "SU1TOP","SU2TOP" };
    public static readonly string[] AddTops = { "KT1TOP","KT2TOP" };
    /// <summary>Between-batch compensation words (read only): HATA/INC/TARD per item + the ladder's coefficients D314..D321.</summary>
    public static readonly string[] CompTags = Enumerable.Range(1, 4).SelectMany(k => new[] { $"AG{k}HATA", $"AG{k}INC", $"AG{k}TARD", $"CM{k}HATA", $"CM{k}INC", $"CM{k}TARD" })
        .Concat(Enumerable.Range(1, 2).SelectMany(k => new[] { $"SU{k}HATA", $"SU{k}INC", $"SU{k}TARD", $"KT{k}HATA", $"KT{k}INC", $"KT{k}TARD" }))
        .Concat(new[] { "AGHTBOL", "AGHTCRP", "CMHTBOL", "CMHTCRP", "SUHTBOL", "SUHTCRP", "KTHTBOL", "KTHTCRP" }).ToArray();
    public static IEnumerable<string> AllTopTags => AggTops.Concat(CemTops).Concat(WatTops).Concat(AddTops);
    /// <summary>Mixer cycle counter (D165): 1 at run start, +1 after each cycle is discharged into the mixer (MAIN _849M). The PLC ends the run when it exceeds ANAPER (D15 = D31).</summary>
    public const string CycleTag = "MXPER";
    /// <summary>Per-scale cycle counters of the run (read only): aggregates D160, cement D162, water D163, additive D164. Each is +1 when that scale STARTS weighing a cycle
    /// (MAIN#238/#312/#390/#416) and ends one above the cycle count, so scales that weigh ahead of the mixer show a higher number than the mixer's cycle.</summary>
    public static readonly string[] ScaleCycleTags = { "AGR1PER", "CMPER", "SUPER", "KATPER" };
    public static IEnumerable<string> AllWeightTags => AggWeights.Concat(CemWeights).Concat(WatWeights).Concat(AddWeights);
}
