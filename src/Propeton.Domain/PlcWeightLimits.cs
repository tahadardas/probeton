namespace Propeton.Domain;

/// <summary>One weighing threshold word of the ladder. Units = the scale's own word units (converted to kg with the configured gain).</summary>
public sealed record WeightLimit(string Tag, int Word, string Title, string Meaning, WeightKind Kind)
{
    public string Key => "plc.limit." + Tag.ToLowerInvariant();
}

/// <summary>
/// Thresholds the ladder compares the scale against (LOADING_SEQUENCE_AR steps 4/8/10): BASAG = scale must be at or below it before the next weighing starts,
/// VKNAG = discharge vibration starts when the scale falls to it, SONAG = discharge counts as finished at it (then the "after discharge" wait).
/// </summary>
public static class PlcWeightLimits
{
    public static readonly IReadOnlyList<WeightLimit> All = new WeightLimit[]
    {
        new("AGBASAG", 288, "ركام: حد الميزان الفارغ قبل الوزن", "لا يبدأ وزن الركام (ولا تفتح البوابات) إلا إذا كان الميزان عند هذا الحد أو أقل", WeightKind.Aggregate),
        new("AGSONAG", 289, "ركام: حد انتهاء التفريغ", "يُعدّ تفريغ الركام منتهياً عند هذا الوزن", WeightKind.Aggregate),
        new("CMBASAG", 290, "سمنت: حد الميزان الفارغ قبل الوزن", "لا يبدأ وزن السمنت إلا والميزان عند هذا الحد أو أقل", WeightKind.Cement),
        new("CMSONAG", 291, "سمنت: حد انتهاء التفريغ", "يُعدّ تفريغ السمنت منتهياً عند هذا الوزن", WeightKind.Cement),
        new("SUBASAG", 292, "ماء: حد الميزان الفارغ قبل الوزن", "لا يبدأ وزن الماء إلا والميزان عند هذا الحد أو أقل", WeightKind.Water),
        new("SUSONAG", 293, "ماء: حد انتهاء التفريغ", "يُعدّ تفريغ الماء منتهياً عند هذا الوزن", WeightKind.Water),
        new("KTBASAG", 294, "مضاف: حد الميزان الفارغ قبل الوزن", "لا يبدأ وزن المضاف إلا والميزان عند هذا الحد أو أقل", WeightKind.Additive),
        new("KTSONAG", 295, "مضاف: حد انتهاء التفريغ", "يُعدّ تفريغ المضاف منتهياً عند هذا الوزن", WeightKind.Additive),
        new("AGVKNAG", 327, "ركام: حد بدء الاهتزاز أثناء التفريغ", "يبدأ اهتزاز تفريغ الركام عند هذا الوزن (حسب اسم الوسم)", WeightKind.Aggregate),
        new("WBVKNAG", 328, "سير الوزن: حد بدء الاهتزاز", "حسب اسم الوسم: عتبة اهتزاز سير الوزن", WeightKind.Aggregate),
        new("CMVKNAG", 329, "سمنت: حد بدء الاهتزاز أثناء التفريغ", "يبدأ اهتزاز بوابة السمنت عند هذا الوزن أو أقل", WeightKind.Cement),
        Cap(1, 566), Cap(2, 567), Cap(3, 568), Cap(4, 569),
    };

    // MAIN#636..642: at every START the ladder cuts the learned cement compensation (CMnINC) down to CnINCSNR.
    private static WeightLimit Cap(int silo, int word) => new("C" + silo + "INCSNR", word, "سمنت سايلو " + silo + ": أقصى تعويض يبقى عند «البدء»",
        "عند كل «بدء» يُخفَّض التعويض المتعلَّم (الإسمنت الساقط بعد وقوف البريمة) إلى هذا الحد. إن كان الحد أصغر من الساقط فعلاً زادت الخلطة الأولى بالفرق. المعامل: الكيلوغرام ÷ معامل ميزان الإسمنت (مع 0.046875 يساوي 17 كغ نحو 363 وحدة). ارفعه بمقدار الزيادة فقط", WeightKind.Cement);


    public static bool IsLimit(int word) => All.Any(l => l.Word == word);
    public static WeightLimit? ByWord(int word) => All.FirstOrDefault(l => l.Word == word);
    public static WeightLimit? ByKey(string key) => All.FirstOrDefault(l => l.Key == key);
}
