namespace Propeton.Domain;

/// <summary>A PLC bit that, when ON, means a fault. Evidence = ladder PI150-04T (== live PLC), offline only.</summary>
public sealed record PlcFaultDef(string Tag, Severity Severity, string Title, string Message, string Evidence);

/// <summary>
/// Pure: turns live PLC fault bits into Arabic alarms. Critical ones raise the siren through the existing notification pipeline.
/// A bit that was not read Fresh is simply absent from <c>bits</c> (never invented as OFF).
/// </summary>
public static class PlcFaultRules
{
    private const string Fix = " — عالج السبب ثم اضغط زر تصفير الأعطال على لوحة PLC.";
    private static PlcFaultDef T(string tag, string what, string rung) =>
        new(tag, Severity.Critical, "فصل حراري: " + what, "قاطع الحماية الحرارية فصل (" + tag + ") — المحرك متوقف. افحص الحمل الزائد/التيار وأعد تسليح القاطع" + Fix, rung);
    private static PlcFaultDef Max(string tag, string what, string rung) =>
        new(tag, Severity.Critical, "تجاوز السعة القصوى: " + what, "وزن ميزان " + what + " بلغ الحد الأقصى المضبوط في PLC — أوقف التغذية وفرّغ الميزان وتحقق من الحساس والمعايرة", rung);
    private static PlcFaultDef Dirty(string tag, string what, string rung) =>
        new(tag, Severity.Warning, "ميزان " + what + " غير فارغ قبل بدء التعبئة", "قراءة الميزان أعلى من حد البدء المسموح (" + tag + ") فتُمنع التعبئة. فرّغ الميزان أو أعد التصفير (Tare)", rung);

    public static readonly IReadOnlyList<PlcFaultDef> Defs = new PlcFaultDef[]
    {
        new("IKMPFLT", Severity.Critical, "ضغط الهواء غير كافٍ", "حساس ضغط الهواء (الدخل 0.01) مفصول — لا تعمل البوابات الهوائية. افحص الضاغط والخزان والتسريب" + Fix, "MAIN#50 LDNOT _2I → IKMPFLT; MAIN#1186; MAIN#1350"),
        new("IIPLI", Severity.Critical, "توقف طارئ على سير النقل", "حبل الطوارئ أو مفتاح سير النقل الصاعد/سير الوزن مفعّل (الدخلان 0.13 و1.00). السيور متوقفة حتى المعالجة وزر «حل التوقف» على اللوحة", "MAIN#158 → IIPLI; MAIN#1184 GIPLISL; MAIN#280/310"),
        T("TR_WB1", "محرك سير الوزن الأفقي", "MAIN#153 _16I → TR_WB1"),
        T("TR_BES", "محرك السير الصاعد (النقل)", "MAIN#161 _19I → TR_BES"),
        T("TR_CM1", "حلزونات الإسمنت 1–4 (حماية مشتركة)", "MAIN#169 _30I → TR_CM1"),
        T("TR_CM4", "مهزّ حلزون الإسمنت", "MAIN#167 _39I → TR_CM4"),
        T("TR_KT2", "مضخة الماء", "MAIN#168 _27I → TR_KT2"),
        T("TR_KT1", "مضخة تعبئة الإضافات", "MAIN#178 _21I → TR_KT1"),
        T("TR_HID", "المضخة الهيدروليكية", "MAIN#114 _9I → TR_HID"),
        T("TR_KOMP", "ضاغط الهواء", "MAIN#218 _8I → TR_KOMP"),
        T("TR_BBVIB", "مهزّ وعاء التجميع", "MAIN#144 _10I → TR_BBVIB"),
        T("TR_VIB", "مهزّات سيور الركام 1 و2", "MAIN#181 _13I → TR_VIB"),
        new("GIPLISL", Severity.Critical, "توقف سير النقل مُقفَل (GIPLISL)", "سجّل PLC توقفاً طارئاً على سير النقل وأبقاه مقفلاً: لن تعمل بوابات الركام ولا السيور حتى تضغط زر «حل التوقف» على لوحة PLC بعد معالجة السبب (حبل الطوارئ/المفتاح)", "MAIN#1184 IIPLI → SET GIPLISL; MAIN#1350 MAG1SRT; MAIN#1202 reset"),
        Max("GAGR1MX", "الركام", "MAIN#1172 AGR1LCR ≥ AGR1MAX"),
        Max("GCMMX", "الإسمنت", "MAIN#1176 CMLCR ≥ CMMAX"),
        Max("GSUMX", "الماء", "MAIN#1178 SU1LCR ≥ SUMAX"),
        Max("GKTMX", "الإضافات", "MAIN#1180 KT1LCR ≥ KTMAX"),
        Dirty("GAGR1DH", "الركام", "MAIN#484 AGR1LCR > AGBASAG"),
        Dirty("GCMDH", "الإسمنت", "MAIN#630 CMLCR > CMBASAG"),
        Dirty("GSUDH", "الماء", "MAIN#786 SU1LCR > SUBASAG"),
        Dirty("GKTDH", "الإضافات", "MAIN#838 KT1LCR > KTBASAG"),
        new("MWARN", Severity.Warning, "تحذير وزن زائد أثناء فتح البوابة", "PLC يشغّل صفارته (QSIREN): ميزان تجاوز حده الأقصى وبوابته مفتوحة. أغلق البوابة وراجع الوصفة", "MAIN#1182 → MWARN; MAIN#1426 QSIREN"),
    };

    /// <summary>Every tag the rules read; all must exist in the catalog (checked by a smoke test).</summary>
    public static IReadOnlyList<string> Tags { get; } = Defs.Select(d => d.Tag).Concat(new[] { "GEN_ARZ", "ISYSOK", "IMXUCGN" }).Concat(new[] { "GKMPFLT", "IWB1OK", "OTOONS", "MAGR1EN", "AGBASAG", "AGR1LCR" }).Distinct().ToList();

    /// <summary>Why the aggregate gates (QAGnmAC) are not opening, from the exact ladder conditions (MAIN#675 MAG1SRT, #244 MAGR1EN, #682.. gate rungs). Empty list = nothing explains it.</summary>
    public static IReadOnlyList<string> GateStallReasons(IReadOnlyDictionary<string, long> v)
    {
        bool On(string t) => v.TryGetValue(t, out var x) && x != 0;
        bool Known(string t) => v.ContainsKey(t);
        var r = new List<string>();
        if (Known("ISYSOK") && !On("ISYSOK")) r.Add("النظام غير جاهز (ISYSOK = OFF: الطاقة/الطوارئ/ضغط الهواء)");
        if (On("GIPLISL")) r.Add("توقف سير النقل مُقفَل (GIPLISL) — اضغط «حل التوقف» على لوحة PLC");
        if (On("GKMPFLT")) r.Add("ضغط الهواء غير كافٍ (GKMPFLT)");
        if (On("IWB1OK")) r.Add("سير الوزن يعمل (IWB1OK = ON) والسلم لا يفتح بوابات الركام أثناء دورانه");
        if (On("GAGR1MX")) r.Add("ميزان الركام ≥ حده الأقصى (GAGR1MX)");
        if (Known("OTOONS") && !On("OTOONS")) r.Add("وضع التشغيل ليس آلياً/الطلب محجوز (OTOONS = OFF)");
        if (On("GAGR1DH") || (Known("AGR1LCR") && Known("AGBASAG") && v["AGR1LCR"] > v["AGBASAG"]))
            r.Add($"ميزان الركام غير فارغ: يقرأ {(v.TryGetValue("AGR1LCR", out var l) ? l : 0)} وحد البدء AGBASAG (D288) = {(v.TryGetValue("AGBASAG", out var b) ? b : 0)} — السلم لا يبدأ الركام قبل أن يهبط الميزان إلى الحد (أفرغ السير/صفّر، أو ارفع AGBASAG بعد التأكد)");
        if (r.Count == 0 && Known("MAGR1EN") && !On("MAGR1EN"))
            r.Add("لم يمنح PLC تصريح بدء الركام (MAGR1EN = OFF) — تحقق أن الوصفة نُزّلت وفيها كمية ركام > 0 وأن الدورة بدأت فعلاً");
        return r;
    }

    public static IReadOnlyList<DesiredAlarm> Evaluate(IReadOnlyDictionary<string, bool> bits, bool batchActive, bool mixerBypass)
    {
        var l = new List<DesiredAlarm>();
        bool On(string t) => bits.TryGetValue(t, out var v) && v;
        foreach (var d in Defs)
            if (On(d.Tag)) l.Add(new("PLC_" + d.Tag, d.Severity, d.Title, d.Message));
        // System-ready lost without a more specific reason (air pressure has its own alarm).
        if (bits.TryGetValue("ISYSOK", out var ok) && !ok && !On("IKMPFLT"))
            l.Add(new("PLC_ISYSOK", batchActive ? Severity.Critical : Severity.Warning, "النظام غير جاهز (ISYSOK = OFF)",
                "الدخل 0.00 (الطاقة/الطوارئ) أو ضغط الهواء غير جاهز. افحص زر الطوارئ وقاطع الطاقة وتغذية لوحة التحكم" + (batchActive ? " — الصبّة الجارية ستتوقف." : ".")));
        // The mixer must report delta (IMXUCGN, input 0.05): the weigh belt, accumulating bunker and mixer door all require it.
        if (!mixerBypass && batchActive && bits.TryGetValue("IMXUCGN", out var mx) && !mx)
            l.Add(new("PLC_IMXUCGN", Severity.Warning, "الخلاط ليس في وضع المثلث (IMXUCGN = OFF)",
                "سير الوزن ووعاء التجميع وباب الخلاط لا يعملون بدونها (MAIN#1388/1392/1420). إن كان الخلاط معطلاً فعّل «المخلاط معطّل» ونفّذ الجسر/التعديل في الدليل."));
        if (mixerBypass && batchActive && bits.TryGetValue("IMXUCGN", out var mx2) && !mx2)
            l.Add(new("PLC_MIXER_BYPASS_NOT_WIRED", Severity.Warning, "تجاوز الخلاط مفعّل في البرنامج لكن PLC ما زال لا يرى الإشارة",
                "الإشارة IMXUCGN (الدخل 0.05) ما زالت OFF: الإعداد وحده لا يكفي. نفّذ جسر الدخل 0.05 أو تعديل السلم (راجع MIXER_BYPASS_LADDER_AR.md) وإلا لن تعمل السيور."));
        // Generic PLC fault horn with no specific cause known to us.
        if (On("GEN_ARZ") && !l.Any(a => a.Severity == Severity.Critical && a.Code != "PLC_GEN_ARZ"))
            l.Add(new("PLC_GEN_ARZ", Severity.Critical, "عطل عام في PLC (GEN_ARZ)", "PLC رفع إنذار الأعطال العام (بوق الأعطال) دون سبب محدد ضمن القائمة. راجع لوحة PLC وصفحة «فحص المجبل»" + Fix));
        return l;
    }
}
