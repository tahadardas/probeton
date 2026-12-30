using System.Globalization;
namespace Propeton.Domain;

public enum SettingKind { Bool, Int, Decimal, Text, Choice }
/// <summary>Normal = freely editable. Sensitive = editable but audited and shown with a warning. Locked = value fixed by safety policy (shown, never editable).</summary>
public enum SettingRisk { Normal, Sensitive, Locked }

public sealed record SettingDefinition(
    string Key, string Category, string Title, string Description, SettingKind Kind, string Default,
    decimal? Min = null, decimal? Max = null, string Unit = "", IReadOnlyList<string>? Choices = null,
    SettingRisk Risk = SettingRisk.Normal, string? LockReason = null);

public static partial class SettingsCatalog
{
    public const string General = "عام", Production = "الإنتاج", Weighing = "الوزن والتفاوت", Silos = "السيلوهات والمواد",
        Comm = "الاتصال بالـPLC", Mixer = "الخلاط", Notif = "الإشعارات والتنبيهات", Display = "العرض", Backup = "النسخ الاحتياطي", Security = "الأمان", PlcTimes = "أزمنة PLC";
    private const string NotCommissioned = "مقفل حتى اجتياز FAT/SAT وتأكيد مهندس الموقع — لا يمكن تفعيله من البرنامج.";

    private static SettingDefinition B(string k,string c,string t,string d,bool v,SettingRisk r=SettingRisk.Normal,string? lr=null)=>new(k,c,t,d,SettingKind.Bool,v?"true":"false",Risk:r,LockReason:lr);
    private static SettingDefinition I(string k,string c,string t,string d,int v,int min,int max,string u="",SettingRisk r=SettingRisk.Normal)=>new(k,c,t,d,SettingKind.Int,v.ToString(CultureInfo.InvariantCulture),min,max,u,Risk:r);
    private static SettingDefinition D(string k,string c,string t,string d,string v,decimal min,decimal max,string u="",SettingRisk r=SettingRisk.Normal)=>new(k,c,t,d,SettingKind.Decimal,v,min,max,u,Risk:r);
    private static SettingDefinition T(string k,string c,string t,string d,string v,SettingRisk r=SettingRisk.Normal)=>new(k,c,t,d,SettingKind.Text,v,Risk:r);
    private static SettingDefinition C(string k,string c,string t,string d,string v,string[] ch,SettingRisk r=SettingRisk.Normal,string? lr=null)=>new(k,c,t,d,SettingKind.Choice,v,Choices:ch,Risk:r,LockReason:lr);

    public static readonly IReadOnlyList<SettingDefinition> All = Core().Concat(PlcTimeSettings()).Concat(FeatureSettings()).ToArray();

    /// <summary>One editable setting per PLC time word (D208..D282, seconds). Values are converted to plain binary words by PlcTimeSync (the ladder converts them to BCD itself).</summary>
    private static IEnumerable<SettingDefinition> PlcTimeSettings()
    {
        yield return I("plc.time_words_per_second",PlcTimes,"معامل كلمة الزمن (كلمة/ثانية)","كلمة PLC (عدد صحيح عادي، يحوّله السلم إلى BCD لمؤقت TIM) = ثوانٍ × المعامل. 10 = وحدة TIM القياسية 0.1 ث (مرجَّح). غير متحقق ميدانياً: اضغط «قراءة من PLC» وقارن مع شاشة Probeton القديمة قبل أول إرسال.",10,1,100,"",SettingRisk.Sensitive);
        foreach (var p in PlcTimeTable.All)
            yield return D(p.Key,PlcTimes,$"D{p.Word} — {p.Title}",$"{p.BitHint}.{DerivedNote(p)} اسم Probeton: {p.LegacyName.Replace("( sn )","").Trim()}. زر ↺ يرجع إلى القيمة الأصلية المحفوظة من الـPLC (وإن لم تُحفظ بعد فالافتراضية).",p.DefaultSeconds.ToString(CultureInfo.InvariantCulture),0m,999.9m,"ث",SettingRisk.Sensitive);
        foreach (var l in PlcWeightLimits.All)
            yield return I(l.Key,PlcTimes,$"D{l.Word} {l.Tag} — {l.Title}",l.Meaning+". القيمة بوحدة كلمة الميزان (ليست كغ). -1 = غير مضبوط فلا تُرسل. اقرأ القيمة من الـPLC أولاً ثم عدّل. زر ↺ يرجع إلى الأصلية.",-1,-1,32767,"وحدة الميزان",SettingRisk.Sensitive);
        yield return T(CementCapOriginalKey,PlcTimes,"حدود تعويض الإسمنت الأصلية (داخلي)","قيم D566..D569 كما كانت قبل أن يرفعها البرنامج أول مرة.","");
        yield return T(PlcBaselineKey,PlcTimes,"القيم الأصلية المحفوظة من الـPLC (داخلي)","تُحفظ تلقائياً عند أول قراءة أو قبل أول إرسال، وتدخل في النسخ الاحتياطي.","");
    }

    public const string PlcBaselineKey = "plc.baseline_json";
    public const string CementCapOriginalKey = "plc.cement_cap_original";
    private static string DerivedNote(PlcTimeParam p) => p.RecipeSourceWord is int w ? " يُرسل مع كل صبّة (السلم ينسخه من D" + w + ")." : "";

    private static SettingDefinition[] Core() => new SettingDefinition[]
    {
        T("general.company",General,"اسم الشركة","من INI [Sirket] Adi=PI150B 1 — يظهر في التقارير والشريط السفلي.","PI150B 1") ,
        T("general.plant_name",General,"اسم المجبل","اسم المحطة المعروض في الشاشة الرئيسية.","Propeton Next"),
        B("startup.show_connection_screen",General,"إظهار شاشة إعداد الاتصال عند التشغيل","تظهر قبل شاشة الإنتاج؛ يمكن فتحها لاحقاً من قائمة 8. أدوات.",true),
        C("general.language",General,"لغة الواجهة","الواجهة القديمة تدعم التركية/الإنجليزية/الروسية/العربية؛ العربية مفعلة حالياً.","ar",new[]{"ar","tr","en","ru"}),

        B("production.confirm_before_discharge",Production,"تصديق التفريغ يدوياً","مفعّل: يظهر زر «تصديق التفريغ» عند جاهزية الـPLC (MHAZIR 59.07) ولا يُفتح باب الخلاط حتى تضغطه. معطّل: يُرسل D623=1 تلقائياً مرة واحدة لكل صبّة. بدون أحدهما لا ينفتح باب الخلاط في وضع الحاسوب.",true,SettingRisk.Sensitive),
        D("production.max_batch_m3",Production,"أقصى حجم للخلطة","قيمة بداية — اضبطها حسب سعة الخلاط الفعلية.","3.0",0.5m,12m,"م³",SettingRisk.Sensitive),
        D("production.batch_capacity_m3",Production,"سعة الخلاطة الافتراضية للطلبية","كما في شاشة Probeton «سعة الخلاطة» (TESIS.MIX_KAPA = 2.00). تُعرض في نافذة بدء الإنتاج ويمكن تغييرها لكل طلبية (1 أو 1.5 أو 2 أو 2.5…) ولا تتجاوز «أقصى حجم للخلطة».","2.0",0.1m,12m,"م³",SettingRisk.Sensitive),
        I("production.mix_time_s",Production,"زمن الخلط","قيمة بداية قابلة للتعديل — القيمة الفعلية تُؤكَّد من المجبل.",45,5,600,"ث"),
        I("production.discharge_time_s",Production,"زمن التفريغ","قيمة بداية قابلة للتعديل.",30,5,300,"ث"),
        B("production.auto_next_batch",Production,"الانتقال التلقائي للخلطة التالية","مفعّل (افتراضي): بعد انتهاء الخلطة يُصفَّر الـPLC تلقائياً (بعد مهلة قصيرة) ثم تُنزَّل الوصفة وتبدأ الخلطة التالية من الطلبية دون ضغط أي زر؛ وإلا يُسأل المشغّل في كل مرة.",true),
        I("production.auto_reset_delay_s",Production,"مهلة قبل التصفير التلقائي","بعد أن يعلن الـPLC انتهاء الخلطة ينتظر البرنامج هذه المدة (ثوانٍ) لاستقرار السير والخلاط ثم يرسل التصفير تلقائياً للانتقال للدفعة التالية.",6,2,60,"ث"),
        B("production.multi_cycle",Production,"تشغيل الطلبية بدورات متتالية داخل الـPLC","مفعّل (افتراضي): يرسل البرنامج عدد الخلطات إلى D31 (SANAPER) ويبدأ مرة واحدة، فيعدّ الـPLC الدورات 1،2،3… بنفسه ويتابع الوزن والخلط بلا تصفير بين الخلطات، ثم يُصفَّر ويوقف السيور في النهاية. معطّل: يعود البرنامج إلى خلطة واحدة لكل بدء (تصفير بين كل خلطة).",true,SettingRisk.Sensitive),
        I("production.max_cycles_per_run",Production,"أقصى عدد خلطات في بدء واحد","الطلبية الأكبر تُقسَّم إلى عدة دفعات متتالية، يُصفَّر الـPLC بين الدفعة والتي تليها.",20,1,99,"خلطة",SettingRisk.Sensitive),
        B("production.keep_cement_compensation",Production,"منع زيادة الإسمنت في أول خلطة","مفعّل (افتراضي): السلّم يقصّ تعويض الإسمنت المتعلَّم عند كل «بدء» إلى حد D566..D569 فتنزل أول خلطة زائدة. قبل البدء يرفع البرنامج حد السايلو المستعمل إلى القيمة المتعلَّمة ويتحقق بالقراءة، دون تجاوز السقف أدناه.",true,SettingRisk.Sensitive),
        I("production.cement_comp_max_raise_kg",Production,"أقصى رفع لحد تعويض الإسمنت","لا يرفع البرنامج الحد أكثر من هذا فوق قيمته الأصلية في الـPLC، حمايةً من تعويض خاطئ كبير.",30,0,100,"كغ",SettingRisk.Sensitive),
        B("production.auto_reset_at_end",Production,"تصفير تلقائي عند نهاية الطلبية","بعد اكتمال آخر خلطة يرسل البرنامج التصفير (بعد المهلة أعلاه) فتتوقف السيور ويعود الـPLC خاملاً وتختفي رسالة النجاح.",true),
        B("production.completion_chime",Production,"نغمة نجاح عند اكتمال الصبّة","تشغّل من حاسوب المشغّل مرة واحدة بعد حفظ اكتمال الصبّة. زمور الموقع الفيزيائي يبقى منطق PLC مستقلاً.",true),
        D("production.agg_split_1",Production,"نسبة الركام: صومعة 1 (رمل)","نسب مشتقة من وصفة الشاشة القديمة 100 (755/320/470/350) — يجب أن يكون المجموع 100%.","39.8",0m,100m,"%"),
        D("production.agg_split_2",Production,"نسبة الركام: صومعة 2 (مازار)","","16.9",0m,100m,"%"),
        D("production.agg_split_3",Production,"نسبة الركام: صومعة 3 (فولي)","","24.8",0m,100m,"%"),
        D("production.agg_split_4",Production,"نسبة الركام: صومعة 4 (عدسي)","","18.5",0m,100m,"%"),

        D("weighing.tol_aggregate_pct",Weighing,"تفاوت الركام المسموح","فرق أكبر من هذه النسبة يُصدر تنبيهاً.","2.0",0m,20m,"%"),
        D("weighing.tol_cement_pct",Weighing,"تفاوت الإسمنت المسموح","","1.0",0m,20m,"%"),
        D("weighing.tol_water_pct",Weighing,"تفاوت الماء المسموح","","1.0",0m,20m,"%"),
        D("weighing.tol_additive_pct",Weighing,"تفاوت المضاف المسموح","","3.0",0m,30m,"%"),
        I("weighing.decimals",Weighing,"عدد الخانات العشرية للوزن","في شاشة الإنتاج.",0,0,2,""),
        I("safety.pause_over_kg",Weighing,"تجاوز الوزن المطلوب لإظهار التنبيه (كغ)","إذا زاد أي مقاس عن المطلوب بهذا القدر يظهر تنبيه فقط؛ البرنامج لا يوقف المجبل ولا يرسل طلب انتظار تلقائياً. الزيادة العادية في النهاية بضعة كيلوغرامات، فلا تضبطه على صفر. القيمة تفترض صحة plc.weight_divisor.",20,1,500,"كغ"),
        I("safety.agg_excess_kg",Weighing,"إيقاف المجبل عند تخطي مجموع وزن الحصويات بـ (كغ)","يُقرأ من ميزان الحصى مباشرة أثناء التوزين: إذا زاد ما في الميزان على مجموع المطلوب بهذا القدر يظهر تنبيه ويوقف المجبل (انتظار). وما ينزل بعد انتهاء الوزن ولا يحسبه الـPLC يُسجَّل في التقرير ويمكن طلب تعويضه. 0 = إيقاف هذه الحماية.",150,0,5000,"كغ",SettingRisk.Sensitive),
        B("safety.agg_excess_hold",Weighing,"أوقف المجبل فعلاً عند هذا التخطي","مفعّل (بطلبك): يُرسل طلب انتظار، ويكمل من حيث توقف بعد قرارك. إيقافه يُبقي التنبيه فقط. ليس بديلاً عن زر الطوارئ.",true,SettingRisk.Sensitive),
        I("safety.alarm_over_kg",Weighing,"تجاوز الوزن المطلوب لإطلاق الصفارة (كغ)","عند هذا التجاوز تُطلق الصفارة وتظهر نافذة تحدد البنكر/المادة (تنبيه فقط، بلا إيقاف تلقائي؛ الإيقاف بقرار المشغّل من زر النافذة). ليست بديلاً عن زر الطوارئ الفعلي.",50,1,1000,"كغ"),
        I("safety.tol_agg1_kg",Weighing,"حد التنبيه: رمل (كغ)","إذا نزل رمل أكثر من المطلوب بهذا القدر يظهر تنبيه باسم المادة؛ المجبل لا يتوقف. 0 = استعمل الحد العام. الصفارة عند مرتين ونصف هذا الحد تقريباً.",100,0,10000,"كغ",SettingRisk.Sensitive),
        I("safety.tol_agg2_kg",Weighing,"حد التنبيه: مازار (كغ)","إذا نزل مازار أكثر من المطلوب بهذا القدر يظهر تنبيه باسم المادة؛ المجبل لا يتوقف. 0 = استعمل الحد العام. الصفارة عند مرتين ونصف هذا الحد تقريباً.",100,0,10000,"كغ",SettingRisk.Sensitive),
        I("safety.tol_agg3_kg",Weighing,"حد التنبيه: فولي (كغ)","إذا نزل فولي أكثر من المطلوب بهذا القدر يظهر تنبيه باسم المادة؛ المجبل لا يتوقف. 0 = استعمل الحد العام. الصفارة عند مرتين ونصف هذا الحد تقريباً.",100,0,10000,"كغ",SettingRisk.Sensitive),
        I("safety.tol_agg4_kg",Weighing,"حد التنبيه: عدسي (كغ)","إذا نزل عدسي أكثر من المطلوب بهذا القدر يظهر تنبيه باسم المادة؛ المجبل لا يتوقف. 0 = استعمل الحد العام. الصفارة عند مرتين ونصف هذا الحد تقريباً.",100,0,10000,"كغ",SettingRisk.Sensitive),
        I("safety.tol_cem_kg",Weighing,"حد التنبيه: الإسمنت (كغ)","إذا نزل الإسمنت أكثر من المطلوب بهذا القدر يظهر تنبيه باسم المادة؛ المجبل لا يتوقف. 0 = استعمل الحد العام. الصفارة عند مرتين ونصف هذا الحد تقريباً.",10,0,10000,"كغ",SettingRisk.Sensitive),
        I("safety.tol_wat_kg",Weighing,"حد التنبيه: الماء (كغ)","إذا نزل الماء أكثر من المطلوب بهذا القدر يظهر تنبيه باسم المادة؛ المجبل لا يتوقف. 0 = استعمل الحد العام. الصفارة عند مرتين ونصف هذا الحد تقريباً.",5,0,10000,"كغ",SettingRisk.Sensitive),
        I("safety.tol_add_kg",Weighing,"حد التنبيه: المضاف (كغ)","إذا نزل المضاف أكثر من المطلوب بهذا القدر يظهر تنبيه باسم المادة؛ المجبل لا يتوقف. 0 = استعمل الحد العام. الصفارة عند مرتين ونصف هذا الحد تقريباً.",0,0,10000,"كغ",SettingRisk.Sensitive),
        B("safety.gate_watch",Weighing,"تفعيل كشف بوابة الركام المعلّقة (إشعارات)","مُطفأ: لا تظهر إشعارات «بوابة الركام معلّقة/عالقة». شغّله فقط إن أردت هذا الكشف.",false),
        B("cement.airshock.enabled",Weighing,"صدمة هواء الإسمنت (هزّ السايلو)","مفعّل: يدفع الـPLC الهواء بشكل متقطع أثناء سحب الإسمنت (زمناها D264/D265 في أزمنة الـPLC). مطفأ: يكتب البرنامج زمن التشغيل D264=0 ويحفظ القديم ليعيده عند التفعيل. يعمل فقط والبرنامج متصل ومعتمد للتحكم.",true),
        B("cement.airshock.only_when_stuck",Weighing,"صدمة الهواء فقط عندما يعلق الإسمنت","مفعّل: تبقى الصدمة متوقفة، وتعمل عندما يكتشف البرنامج أن الحلزون يدور والميزان لا يزيد (مهلة كشف التوقف)، ثم تتوقف بعد عودة النزول. يحتاج أن يبقى البرنامج متصلاً.",false),
        I("cement.airshock.saved_word",Weighing,"زمن صدمة الهواء المحفوظ (يديره البرنامج)","قيمة D264 التي كانت في الـPLC قبل أن يطفئها البرنامج؛ 0 = لا شيء محفوظ. لا تغيّرها يدوياً.",0,0,9999),
        I("safety.cement_stall_seconds",Weighing,"مهلة كشف توقف نزول الإسمنت (ثانية)","إذا كان حلزون السايلو يعمل ولم يزد وزن ميزان الإسمنت خلال هذه المدة تظهر نافذة «السايلو فرغ أو مشكلة بالتوزين» مع أزرار تحويل السيلو.",15,5,120,"ث"),
        I("safety.cement_stall_kg",Weighing,"أدنى زيادة تعني أن الإسمنت ينزل (كغ)","تُحسب خلال مهلة الكشف.",10,1,200,"كغ"),
        I("safety.gate_stuck_seconds",Weighing,"مهلة كشف بوابة ركام معلّقة (ثانية)","إذا أُمرت البوابة بالفتح ولم يزد وزن الميزان خلال هذه المدة يظهر إنذار حرج وصفارة (لا حساس موضع في السلم؛ الكشف من الميزان).",5,2,60,"ث",SettingRisk.Sensitive),
        I("safety.gate_min_rise_kg",Weighing,"أدنى زيادة وزن تعني أن البوابة تعمل (كغ)","تُحسب منذ لحظة الفتح. ارفعها إن كان البنكر يُنزل ببطء شديد في آخر الوزن.",3,1,200,"كغ",SettingRisk.Sensitive),
        I("safety.gate_leak_kg",Weighing,"زيادة بعد الإغلاق تعني بوابة عالقة مفتوحة (كغ)","إذا ارتفع الميزان بعد إغلاق كل البوابات بأكثر من هذا يظهر إنذار حرج.",10,2,200,"كغ",SettingRisk.Sensitive),
        B("safety.lock_unresolved_start",Weighing,"قفل البدء غير المحسوم","إذا فشل تنزيل الوصفة أو طلب البدء أو لم تُعرف نتيجته، لا يعيد البرنامج المحاولة وحده بل يسأل المشغّل. تعطيله يعيد الإرسال تلقائياً وقد يبدأ المجبل دون قصد.",true,SettingRisk.Sensitive),
        B("safety.realarm_on_escalation",Weighing,"إنذار جديد إذا ازدادت الزيادة بعد الإقرار","بعد إقرار تنبيه الوزن يعود الإنذار إذا وصلت الزيادة المستوى الحرج.",false,SettingRisk.Sensitive),
        B("safety.hold_next_until_saved",Weighing,"لا خلطة تالية قبل حفظ سجل السابقة","إذا تعذّر حفظ استهلاك خلطة تُحفظ في ملف ويُعاد الحفظ، ويتوقف الانتقال للخلطة التالية حتى ينجح.",false,SettingRisk.Sensitive),
        B("safety.confirm_close_during_batch",Weighing,"تأكيد إغلاق البرنامج أثناء الإنتاج","إغلاق البرنامج والمجبل يعمل قد يسجّل الخلطة مرتين ويضيّع الطلبية.",false,SettingRisk.Sensitive),
        B("safety.confirm_recovery_physical",Weighing,"تأكيد فعلي قبل إكمال خلطة متوقفة","يُطلب تأكيد أن المجبل لم يُكمل الخلطة قبل تنزيل الكميات المتبقية.",false,SettingRisk.Sensitive),
        B("safety.confirm_cancel_order",Weighing,"تأكيد إلغاء الطلبية","سؤال ثانٍ قبل إلغاء الطلبية.",false,SettingRisk.Sensitive),
        B("safety.auth_plc_times",Weighing,"اعتماد المهندس لإرسال أزمنة الـPLC","لا تُكتب الأزمنة في الـPLC دون اعتماد المهندس.",false,SettingRisk.Sensitive),
        B("safety.require_control_actions",Weighing,"صلاحية التحكم لتحويل السيلو وإكمال الخلطة","يقتصر تحويل السيلو وإكمال خلطة متوقفة على مستخدم لديه صلاحية التحكم.",false,SettingRisk.Sensitive),
        B("safety.guard_panel_runs",Weighing,"مراقبة زيادة الوزن لخلطات اللوحة","تُقارَن الأوزان مع القيم المطلوبة الموجودة في الـPLC نفسه للخلطات التي لم تبدأ من البرنامج.",true),
        B("safety.resume_after_restart",Weighing,"استئناف الطلبية بعد إعادة تشغيل البرنامج","تُحفظ الطلبية والخلطة الجارية في ملف وتُستعاد عند الفتح؛ ولا يبدأ شيء دون سؤالك.",true),
        B("safety.restore_requires_control",Weighing,"صلاحية التحكم لاستعادة نسخة احتياطية","لا يستعيد نسخة احتياطية إلا من يملك صلاحية التحكم.",false,SettingRisk.Sensitive),
        B("safety.auto_recover_stuck_start",Weighing,"تصفير تلقائي لطلب بدء عالق","إذا بقي طلب البدء في الـPLC دون أن تبدأ الخلطة، ولا شيء يتحرك ولا وزن، يُصفَّر الـPLC مرة واحدة ثم تُسأل. لا يبدأ شيء وحده.",true),
        I("safety.stuck_start_seconds",Weighing,"مهلة اعتبار طلب البدء عالقاً (ثانية)","المدة قبل التصفير التلقائي.",20,5,300),
        B("safety.siren",Weighing,"الصفارة عند تجاوز الوزن","",true),
        I("weighing.stable_time_ms",Weighing,"زمن ثبات الميزان","مدة ثبات القراءة قبل اعتمادها.",1500,200,10000,"م.ث"),

        I("silo.count",Silos,"عدد صوامع الإسمنت","الواجهة القديمة تعرض 4.",4,1,6,""),
        I("silo.active",Silos,"صومعة الإسمنت المستخدمة","صومعة الإسمنت الافتراضية للعرض.",1,1,6,""),
        B("silo.level_alarm",Silos,"إنذار عند وصول حساس الحد الأدنى لسيلو الإسمنت","قطبية حساسات ICMnMIN/MAX مأخوذة من أسماء السلم ولم تُتحقق ميدانياً. فعّله بعد أن تتأكد أن الحساس يعمل كما تتوقع (وإلا قد يظهر إنذار دائم).",false),
        I("silo.capacity_t",Silos,"سعة سيلو الإسمنت (طن)","تُستعمل لرسم مستوى السيلو في صفحة رصيد السيلوهات.",95,10,500,"طن"),
        I("silo.low_pct",Silos,"حد انخفاض مستوى الصومعة","تنبيه عند الانخفاض عن هذه النسبة (عند توفر القراءة).",15,0,100,"%"),

        C("plc.mode",Comm,"وضع الاتصال","ReadOnly = قراءة فقط. Control = قراءة + أوامر مسجّلة بالاسم (لا عنوان حر) بعد اعتماد المهندس. لا يوجد محاكي في المسار التشغيلي.","Control",new[]{"ReadOnly","Control"},SettingRisk.Sensitive),
        I("recipe.plc_passes",Comm,"عدد دورات الوزن (SANAPER D31)","يُرسل مع كل وصفة إلى D31. إن كان 0 يعتبر السلم مجموعة الركام منتهية فوراً فلا تفتح البوابات ولا يجري وزن (ثُبت بقراءة حية). القيمة العادية 1. (عند تفعيل «الدورات المتتالية» يُرسل البرنامج عدد خلطات الطلبية بدل هذه القيمة.)",1,1,9,"",SettingRisk.Sensitive),
        I("recipe.plc_weight_scale",Comm,"معامل وزن الوصفة إلى كلمة PLC","كلمة PLC = كغ × المعامل. الوحدة لم تُتحقق ميدانياً (1 = كغ). يُراجعه المهندس قبل أول إرسال.",1,1,1000,"",SettingRisk.Sensitive),
        I("recipe.plc_param.d480",Comm,"كلمة معلمات D480 (تنزيل الوصفة)","مُهمَل: يُشتق من «أزمنة PLC» (الإعداد plc.time) ويُرسل مع كل صبّة.",0,0,32767,"",SettingRisk.Sensitive),
        I("recipe.plc_param.d482",Comm,"كلمة معلمات D482 (تنزيل الوصفة)","مُهمَل: استُبدل بإعداد «الوزن الدقيق للركام» (بالكيلوغرام) في قسم الوزن.",0,0,32767,"",SettingRisk.Sensitive),
        I("recipe.plc_param.d483",Comm,"كلمة معلمات D483 (تنزيل الوصفة)","مُهمَل: استُبدل بإعداد «الوزن الدقيق للركام» (بالكيلوغرام) في قسم الوزن.",0,0,32767,"",SettingRisk.Sensitive),
        I("recipe.plc_param.d484",Comm,"كلمة معلمات D484 (تنزيل الوصفة)","مُهمَل: استُبدل بإعداد «الوزن الدقيق للركام» (بالكيلوغرام) في قسم الوزن.",0,0,32767,"",SettingRisk.Sensitive),
        I("recipe.plc_param.d485",Comm,"كلمة معلمات D485 (تنزيل الوصفة)","مُهمَل: استُبدل بإعداد «الوزن الدقيق للركام» (بالكيلوغرام) في قسم الوزن.",0,0,32767,"",SettingRisk.Sensitive),
        I("recipe.plc_param.d486",Comm,"كلمة معلمات D486 (تنزيل الوصفة)","مُهمَل: استُبدل بإعداد «الوزن الدقيق للركام» (بالكيلوغرام) في قسم الوزن.",0,0,32767,"",SettingRisk.Sensitive),
        I("recipe.plc_param.d487",Comm,"كلمة معلمات D487 (تنزيل الوصفة)","مُهمَل: استُبدل بإعداد «الوزن الدقيق للركام» (بالكيلوغرام) في قسم الوزن.",0,0,32767,"",SettingRisk.Sensitive),
        I("recipe.plc_param.d489",Comm,"كلمة معلمات D489 (تنزيل الوصفة)","مُهمَل: يُشتق من «أزمنة PLC» (الإعداد plc.time) ويُرسل مع كل صبّة.",20,0,32767,"",SettingRisk.Sensitive),
        I("recipe.plc_param.d490",Comm,"كلمة معلمات D490 (تنزيل الوصفة)","مُهمَل: يُشتق من «أزمنة PLC» (الإعداد plc.time) ويُرسل مع كل صبّة.",20,0,32767,"",SettingRisk.Sensitive),
        I("recipe.plc_param.d491",Comm,"كلمة معلمات D491 (تنزيل الوصفة)","مُهمَل: يُشتق من «أزمنة PLC» (الإعداد plc.time) ويُرسل مع كل صبّة.",2,0,32767,"",SettingRisk.Sensitive),
        I("recipe.plc_param.d492",Comm,"كلمة معلمات D492 (تنزيل الوصفة)","مُهمَل: يُشتق من «أزمنة PLC» (الإعداد plc.time) ويُرسل مع كل صبّة.",2,0,32767,"",SettingRisk.Sensitive),
        I("recipe.plc_param.d496",Comm,"كلمة معلمات D496 (تنزيل الوصفة)","مُهمَل: يُشتق من «أزمنة PLC» (الإعداد plc.time) ويُرسل مع كل صبّة.",12,0,32767,"",SettingRisk.Sensitive),
        I("recipe.plc_param.d497",Comm,"كلمة معلمات D497 (تنزيل الوصفة)","مُهمَل: يُشتق من «أزمنة PLC» (الإعداد plc.time) ويُرسل مع كل صبّة.",0,0,32767,"",SettingRisk.Sensitive),
        I("recipe.plc_param.d498",Comm,"كلمة معلمات D498 (تنزيل الوصفة)","مُهمَل: يُشتق من «أزمنة PLC» (الإعداد plc.time) ويُرسل مع كل صبّة.",0,0,32767,"",SettingRisk.Sensitive),
        I("recipe.plc_param.d499",Comm,"كلمة معلمات D499 (تنزيل الوصفة)","مُهمَل: يُشتق من «أزمنة PLC» (الإعداد plc.time) ويُرسل مع كل صبّة.",0,0,32767,"",SettingRisk.Sensitive),
        I("recipe.plc_param.d502",Comm,"كلمة معلمات D502 (تنزيل الوصفة)","قيمة تُرسل مع كل صبّة. الافتراضي من Probeton القديم؛ الوحدة غير متحققة.",0,0,32767,"",SettingRisk.Sensitive),
        I(PlcTimeTable.LegacyTimesMigrationKey,General,"ترحيل أزمنة Probeton القديم","داخلي: 1 بعد ضبط زمن الخلط وتفريغ الحاوية وتأخيرات التفريغ على قيم البرنامج القديم مرة واحدة.",0,0,1,"",SettingRisk.Sensitive),
        B("weighing.auto_fine_tune",Weighing,"ضبط تلقائي للوزن الدقيق للركام من آخر زيادة","بعد كل خلطة يرفع «الوزن الدقيق» لكل ركام بمقدار آخر زيادة ملاحظة (محدود، يستقر تلقائياً). الإسمنت والماء لا وزن دقيق لهما في الـPLC.",true),
        I("recipe.fine_kg.ag1",Weighing,"الوزن الدقيق — رمل (كغ)","قبل بلوغ الهدف بهذا المقدار يغلق الـPLC البوابة الأولى ويكمل ببوابة واحدة (تدفق أبطأ = زيادة أقل). قيمة Probeton القديم 200 كغ. 0 = البوابتان معاً حتى الهدف (يسبب زيادة الوزن). تُرسل مع كل بدء (D482).",250,0,2000,"كغ",SettingRisk.Sensitive),
        I("recipe.fine_kg.ag2",Weighing,"الوزن الدقيق — مازار (كغ)","قبل بلوغ الهدف بهذا المقدار يغلق الـPLC البوابة الأولى ويكمل ببوابة واحدة (تدفق أبطأ = زيادة أقل). قيمة Probeton القديم 200 كغ. 0 = البوابتان معاً حتى الهدف (يسبب زيادة الوزن). تُرسل مع كل بدء (D483).",250,0,2000,"كغ",SettingRisk.Sensitive),
        I("recipe.fine_kg.ag3",Weighing,"الوزن الدقيق — فولي (كغ)","قبل بلوغ الهدف بهذا المقدار يغلق الـPLC البوابة الأولى ويكمل ببوابة واحدة (تدفق أبطأ = زيادة أقل). قيمة Probeton القديم 200 كغ. 0 = البوابتان معاً حتى الهدف (يسبب زيادة الوزن). تُرسل مع كل بدء (D484).",250,0,2000,"كغ",SettingRisk.Sensitive),
        I("recipe.fine_kg.ag4",Weighing,"الوزن الدقيق — عدسي (كغ)","قبل بلوغ الهدف بهذا المقدار يغلق الـPLC البوابة الأولى ويكمل ببوابة واحدة (تدفق أبطأ = زيادة أقل). قيمة Probeton القديم 200 كغ. 0 = البوابتان معاً حتى الهدف (يسبب زيادة الوزن). تُرسل مع كل بدء (D485).",250,0,2000,"كغ",SettingRisk.Sensitive),
        I("recipe.fine_kg.ag5",Weighing,"الوزن الدقيق — ركام 5 (كغ)","قبل بلوغ الهدف بهذا المقدار يغلق الـPLC البوابة الأولى ويكمل ببوابة واحدة (تدفق أبطأ = زيادة أقل). قيمة Probeton القديم 200 كغ. 0 = البوابتان معاً حتى الهدف (يسبب زيادة الوزن). تُرسل مع كل بدء (D486).",250,0,2000,"كغ",SettingRisk.Sensitive),
        I("recipe.fine_kg.ag6",Weighing,"الوزن الدقيق — ركام 6 (كغ)","قبل بلوغ الهدف بهذا المقدار يغلق الـPLC البوابة الأولى ويكمل ببوابة واحدة (تدفق أبطأ = زيادة أقل). قيمة Probeton القديم 200 كغ. 0 = البوابتان معاً حتى الهدف (يسبب زيادة الوزن). تُرسل مع كل بدء (D487).",250,0,2000,"كغ",SettingRisk.Sensitive),
        C("recipe.weights_basis",Production,"أساس كميات الخلطة","PerM3 = أرقام الوصفة كغ لكل 1 م³ (الأساس المعتمد بتأكيد المهندس)؛ يضرب البرنامج بحجم كل صبّة ويرسل للـPLC كغ مطلقة لصبّة واحدة (الـLadder لا يضرب بالحجم). PerBatch = كغ لخلطة كاملة بسعة «أقصى حجم للخلطة». راجع صفحة «مقارنة أساس الوصفة».","PerM3",new[]{"PerM3","PerBatch"},SettingRisk.Sensitive),
        I("plc.weight_divisor",Comm,"قاسم قراءات الوزن الحي","الأوزان الحية تُقرأ من كلمات AG*IST/CM*IST/SU*IST/KT*IST (D0–D13) وتُقسم على هذا الرقم. الوحدة غير متحققة ميدانياً (1 = كغ).",1,1,1000,"",SettingRisk.Sensitive),
        I("plc.weight_div_agg",Comm,"قاسم قراءة ميزان الركام الحية","0 = استعمل القاسم العام. قراءة الحقل العلوي = كلمة الميزان (AGR1LCR D144) ÷ هذا الرقم؛ اضبطه ليطابق رقم شاشة HMI (مثلاً 10 إذا كانت الكلمة بعُشر الكيلوغرام).",0,0,1000,"",SettingRisk.Sensitive),
        I("plc.weight_div_cem",Comm,"قاسم قراءة ميزان الإسمنت الحية","0 = استعمل القاسم العام. قراءة الحقل العلوي = كلمة الميزان (CMLCR D146) ÷ هذا الرقم؛ اضبطه ليطابق رقم شاشة HMI (مثلاً 10 إذا كانت الكلمة بعُشر الكيلوغرام).",0,0,1000,"",SettingRisk.Sensitive),
        I("plc.weight_div_wat",Comm,"قاسم قراءة ميزان الماء الحية","0 = استعمل القاسم العام. قراءة الحقل العلوي = كلمة الميزان (SU1LCR D147) ÷ هذا الرقم؛ اضبطه ليطابق رقم شاشة HMI (مثلاً 10 إذا كانت الكلمة بعُشر الكيلوغرام).",0,0,1000,"",SettingRisk.Sensitive),
        I("plc.weight_div_add",Comm,"قاسم قراءة ميزان المضاف الحية","0 = استعمل القاسم العام. قراءة الحقل العلوي = كلمة الميزان (KT1LCR D148) ÷ هذا الرقم؛ اضبطه ليطابق رقم شاشة HMI (مثلاً 10 إذا كانت الكلمة بعُشر الكيلوغرام).",0,0,1000,"",SettingRisk.Sensitive),
        D("plc.gain_agg",Comm,"معامل عرض ميزان الركام","معامل عرض فقط: الرقم المعروض في الحقل العلوي = كلمة الميزان × هذا المعامل (كغ حقيقي كما تعرضه شاشة HMI). 0 = استعمل القاسم. لا يغيّر الكميات المرسلة للـPLC.","0.28125",0m,100m,"كغ/وحدة"),
        D("plc.gain_cem",Comm,"معامل عرض ميزان الإسمنت","معامل عرض فقط: الرقم المعروض في الحقل العلوي = كلمة الميزان × هذا المعامل (كغ حقيقي كما تعرضه شاشة HMI). 0 = استعمل القاسم. لا يغيّر الكميات المرسلة للـPLC.","0.046875",0m,100m,"كغ/وحدة"),
        D("plc.gain_wat",Comm,"معامل عرض ميزان الماء","معامل عرض فقط: الرقم المعروض في الحقل العلوي = كلمة الميزان × هذا المعامل (كغ حقيقي كما تعرضه شاشة HMI). 0 = استعمل القاسم. لا يغيّر الكميات المرسلة للـPLC.","0.028125",0m,100m,"كغ/وحدة"),
        D("plc.gain_add",Comm,"معامل عرض ميزان المضاف","معامل عرض فقط: الرقم المعروض في الحقل العلوي = كلمة الميزان × هذا المعامل (كغ حقيقي كما تعرضه شاشة HMI). 0 = استعمل القاسم. لا يغيّر الكميات المرسلة للـPLC.","0",0m,100m,"كغ/وحدة"),
        T("plc.tag.agg_weight",Comm,"وسم الوزن الحالي للركام (اسم من الكتالوج)","فارغ = غير معرّف؛ لا يُخمَّن. يحدّده المهندس بعد التحقق.","",SettingRisk.Sensitive),
        T("plc.tag.cement_weight",Comm,"وسم الوزن الحالي للإسمنت","فارغ = غير معرّف.","",SettingRisk.Sensitive),
        T("plc.tag.water_weight",Comm,"وسم الوزن الحالي للماء","فارغ = غير معرّف.","",SettingRisk.Sensitive),
        T("plc.tag.additive_weight",Comm,"وسم الوزن الحالي للمضاف","فارغ = غير معرّف.","",SettingRisk.Sensitive),
        C("plc.reference_profile",Comm,"ملف برنامج PLC المرجعي (للعرض)","04T هو المرجع المطلوب للتجربة؛ هذا لا يعني أنه المحمّل في المتحكم الفعلي.","PI150-04T",new[]{"PI150-01T","PI150-02T","PI150-03T","PI150-04T"},SettingRisk.Sensitive),
        T("plc.live_program_sha",Comm,"بصمة SHA-256 للبرنامج المحمّل فعلياً","تُسجَّل عند اعتماد المهندس للتحكم الفعلي؛ فارغة = غير معروف.","",SettingRisk.Sensitive),
        T("plc.com_port",Comm,"منفذ COM","من ملف INI القديم: Port=6. يتصل البرنامج بهذا المنفذ عند التشغيل.","COM6",SettingRisk.Sensitive),
        B("plc.start_abort_samples",Comm,"تسجيل تشخيصي لإلغاء البدء","معطّل (افتراضي). للتشخيص فقط: في أول 30 ثانية بعد كل بدء يقرأ البرنامج قراءات إضافية تبطئ التحديث، ليُعرف ما طلب التصفير إن ألغى الـPLC البدء من نفسه. الإلغاء نفسه يُكتشف ويُسجَّل سواء فُعّل أم لا.",false),
        C("plc.baud",Comm,"سرعة النقل","من ملف CXP: 19200.","19200",new[]{"9600","19200","38400","57600"},SettingRisk.Sensitive),
        C("plc.parity",Comm,"التماثل","من CXP: Even.","E",new[]{"N","E","O"},SettingRisk.Sensitive),
        C("plc.data_bits",Comm,"بتات البيانات","من CXP: 7.","7",new[]{"7","8"},SettingRisk.Sensitive),
        C("plc.stop_bits",Comm,"بتات التوقف","من CXP: 2.","2",new[]{"1","2"},SettingRisk.Sensitive),
        I("plc.unit_no",Comm,"رقم الوحدة (Unit No)","من INI: Adres=00.",0,0,31,"",SettingRisk.Sensitive),
        I("plc.poll_ms",Comm,"فترة المسح","الفترة بين قراءات الـPLC (قراءة الأوزان والمخارج إطاران فقط؛ 300 م.ث يعطي عدّاً سلساً عند 19200).",300,100,5000,"م.ث"),
        I("plc.in_buffer",Comm,"حجم مخزن الاستقبال","من PROBETON.INI [OMRON] InBufferSize.",16384,256,65536,"بايت",SettingRisk.Sensitive),
        I("plc.out_buffer",Comm,"حجم مخزن الإرسال","من INI: OutBufferSize.",8192,256,65536,"بايت",SettingRisk.Sensitive),
        I("plc.check_freq_ms",Comm,"CheckFreq (تردد الفحص)","من INI: CheckFreq=3000 — معنى الوحدة في البرنامج القديم غير مؤكد.",3000,100,60000,"م.ث؟",SettingRisk.Sensitive),
        I("plc.delay_before_start_ms",Comm,"DelayBeforeStart","من INI: 100.",100,0,5000,"م.ث؟",SettingRisk.Sensitive),
        I("plc.seq_delay_ms",Comm,"SeqDelay (تأخير بين الأوامر)","من INI: 100.",100,0,5000,"م.ث؟",SettingRisk.Sensitive),
        I("plc.wait_incoming_delay",Comm,"WaitInComingDataDelay","من INI: 25000 — الوحدة غير مؤكدة.",25000,0,5000000,"؟",SettingRisk.Sensitive),
        I("plc.dhigh",Comm,"DHigh","من INI: 65536 — المعنى غير مؤكد (يُحفظ فقط).",65536,0,1000000,"",SettingRisk.Sensitive),
        I("plc.dlow",Comm,"DLow","من INI: 32767 — المعنى غير مؤكد (يُحفظ فقط).",32767,0,1000000,"",SettingRisk.Sensitive),
        I("plc.timeout_ms",Comm,"مهلة الاستجابة","بعد انتهاء المهلة لا يُفترض أن الأمر لم يُنفَّذ (UnknownUntilReconciled).",1000,200,10000,"م.ث",SettingRisk.Sensitive),

        B("mixer.bypass",Mixer,"المخلاط معطّل (تجاوز) — اتركه مُطفأً الآن","يوقف تحذير «الخلاط ليس في وضع المثلث» ويخفي إنذار الخلاط غير الموثق. لا يغيّر شيئاً في PLC: إشارة IMXUCGN (الدخل 0.05) تُقرأ من دخل مادي، فيلزم جسره أو تعديل السلم (راجع MIXER_BYPASS_LADDER_AR.md).",false,SettingRisk.Sensitive),
        C("mixer.status",Mixer,"حالة الخلاط","الخلاط مُصلَح ويعمل — يُدار آلياً من سلم الـPLC (لا أوامر تشغيل خلاط من الحاسوب). يراقب البرنامج إشارة المثلث IMXUCGN وباب الخلاط.","MIXER_IN_SERVICE",new[]{"MIXER_IN_SERVICE"},SettingRisk.Locked,"ثابت: الخلاط في الخدمة؛ تشغيله وإيقافه من الـPLC فقط."),
        B("mixer.show_raw_signals",Mixer,"عرض إشارات الخلاط الخام","يعرض _42I/_43I مقابل IMX1ON/IMX1OF مع مصدر كل إشارة.",true),
        I("mixer.door_timeout_s",Mixer,"مهلة تنبيه باب الخلاط","تنبيه إذا لم تتغير حالة الباب خلال هذه المدة .",10,1,120,"ث"),

        B("notify.enabled",Notif,"تفعيل الإشعارات","إيقافه يخفي النوافذ فقط؛ تبقى الإنذارات الحرجة مسجلة.",true),
        B("notify.health_alarms",Notif,"إشعارات أعطال المجبل","تنبيه عند اكتشاف عطل/تحذير في حساس أو سير أو بوابة (قراءة فقط من الـPLC) حتى لو لم تكن صفحة «فحص المجبل» مفتوحة.",true),
        B("notify.sound",Notif,"صوت التنبيه","عند ظهور إنذار جديد.",true),
        B("notify.critical_siren",Notif,"صفارة الأعطال الحرجة","صفارة مستمرة عند ظهور عطل حرج حتى الإقرار أو الإسكات.",true),
        C("notify.popup_min_severity",Notif,"أدنى مستوى لعرض شريط التنبيه","","Warning",new[]{"Info","Warning","Critical"}),
        I("notify.info_popup_seconds",Notif,"مدة الإشعار العادي","مدة بقاء إشعار المعلومات المنبثق.",7,3,60,"ث"),
        I("notify.warning_popup_seconds",Notif,"مدة إشعار التحذير","مدة بقاء التحذير المنبثق؛ الأعطال الحرجة لا تغلق تلقائياً.",15,5,120,"ث"),
        I("notify.retention_days",Notif,"مدة الاحتفاظ بسجل الإشعارات","الأقدم يُحذف عند التشغيل.",90,7,3650,"يوم"),
        I("notify.backup_age_days",Notif,"تنبيه عمر آخر نسخة احتياطية","0 = تعطيل.",7,0,365,"يوم"),
        I("notify.link_loss_s",Notif,"مهلة تنبيه فقدان الاتصال","للاستخدام عند ربط PLC حقيقي (قراءة فقط).",5,1,120,"ث"),

        D("ui.font_scale",Display,"حجم الخط/الواجهة","1.0 = عادي.","1.0",0.8m,1.6m,"×"),
        I("ui.animation_ms",Display,"مؤقت الأنيميشن (Animasyon)","من INI [TIMER]: 3000 — محفوظ.",3000,100,60000,"م.ث؟"),
        I("timer.manuret_ms",Display,"مؤقت Manuret","من INI [TIMER]: 3000 — لم يُربط بعد.",3000,100,60000,"م.ث؟"),
        I("timer.urtbar_ms",Display,"مؤقت Urtbar","من INI [TIMER]: 3000 — لم يُربط بعد.",3000,100,60000,"م.ث؟"),
        I("timer.bardelay_ms",Display,"مؤقت Bardelay","من INI [TIMER]: 3000 — لم يُربط بعد.",3000,100,60000,"م.ث؟"),
        B("ui.show_clock",Display,"إظهار الساعة","",true),

        B("backup.auto_on_start",Backup,"نسخة احتياطية كاملة عند التشغيل","نسخة مضغوطة واحدة فيها كل البيانات (وصفات، صبّات، تقارير، إعدادات...) مع بصمة تحقق SHA-256.",true),
        B("backup.on_exit",Backup,"نسخة احتياطية عند إغلاق البرنامج","تُؤخذ قبل الإغلاق مباشرة.",true),
        B("backup.after_batch",Backup,"نسخة احتياطية بعد كل صبّة مكتملة","تحمي سجل الإنتاج لحظة اكتمال كل صبّة.",true),
        I("backup.interval_hours",Backup,"نسخة دورية كل","أثناء عمل البرنامج. 0 = تعطيل.",4,0,168,"ساعة"),
        I("backup.keep_count",Backup,"عدد النسخ المحفوظة","الأقدم يُحذف تلقائياً (نسخ «قبل الاستعادة» تُحفظ بشكل منفصل).",30,1,500,""),
        T("backup.extra_dir",Backup,"مجلد نسخ إضافي (قرص خارجي/شبكة)","تُنسخ إليه كل نسخة احتياطية أيضاً، مثل E:\\PropetonBackup. فارغ = بدون. إن تعذّر الوصول يظهر تنبيه ولا يتوقف العمل.",""),

        B("security.require_login",Security,"إلزام تسجيل الدخول","دائماً مفعّل: يطلب البرنامج اسم مستخدم وكلمة مرور عند كل تشغيل (لا حسابات ولا كلمات مرور افتراضية).",true,SettingRisk.Locked,"مقفل: تسجيل الدخول إلزامي دائماً."),
        I("security.session_timeout_min",Security,"مهلة الجلسة","0 = بلا مهلة.",30,0,480,"دقيقة"),
    };

    private static readonly Dictionary<string, SettingDefinition> Index = All.ToDictionary(s => s.Key);
    public static SettingDefinition? Find(string key) => Index.GetValueOrDefault(key);
    public static IReadOnlyList<string> Categories => All.Select(s => s.Category).Distinct().ToList();

    /// <summary>Returns null when valid, otherwise an Arabic error message.</summary>
    public static string? Validate(SettingDefinition d, string? value)
    {
        value ??= "";
        switch (d.Kind)
        {
            case SettingKind.Bool: return value is "true" or "false" ? null : "قيمة منطقية غير صالحة";
            case SettingKind.Int:
                if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i)) return "أدخل رقماً صحيحاً";
                return RangeError(d, i);
            case SettingKind.Decimal:
                if (!decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out var m)) return "أدخل رقماً (استخدم النقطة العشرية)";
                return RangeError(d, m);
            case SettingKind.Choice: return d.Choices!.Contains(value) ? null : "اختيار غير مسموح";
            default: return value.Length <= (d.Key == PlcBaselineKey ? 4000 : 200) ? null : "الحد الأقصى 200 حرفاً";
        }
    }
    private static string? RangeError(SettingDefinition d, decimal v) =>
        (d.Min.HasValue && v < d.Min) || (d.Max.HasValue && v > d.Max) ? $"القيمة يجب أن تكون بين {d.Min} و{d.Max} {d.Unit}" : null;
}
