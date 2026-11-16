using System.Text.RegularExpressions;

namespace Propeton.Infrastructure.Plc;

/// <summary>What a technician needs: a plain Arabic title, the likely cause, and what to do now.</summary>
public sealed record PlcErrorInfo(string Code, string Title, string Cause, string Fix);

/// <summary>
/// Translates Host Link end codes and communication failures into Arabic with cause and fix.
/// End-code meanings follow the OMRON Host Link manuals (C200H/CQM1/CS-CJ families share this table); wording of the "cause/fix" is practical guidance.
/// Codes 20-22 differ slightly between PLC families: confirm against the CJ1M Host Link manual (W342) on site.
/// </summary>
public static class PlcErrorTranslator
{
    private static readonly Dictionary<string, PlcErrorInfo> Codes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["00"] = new("00", "تمت العملية بنجاح", "—", "—"),
        ["01"] = new("01", "الأمر غير قابل للتنفيذ في وضع RUN", "الـPLC في وضع RUN والأمر يتطلب وضعاً آخر.", "لا تغيّر وضع الـPLC من البرنامج. إن كان الأمر ضرورياً فليغيّره الفني المسؤول من اللوحة/CX-Programmer."),
        ["02"] = new("02", "الأمر غير قابل للتنفيذ في وضع MONITOR", "الـPLC في وضع MONITOR والأمر يتطلب وضعاً آخر.", "راجع المهندس؛ لا يُغيَّر الوضع من هذا البرنامج."),
        ["03"] = new("03", "ذاكرة المستخدم محمية من الكتابة", "الذاكرة محمية (مفتاح/حماية).", "راجع مهندس الـPLC؛ لا تتجاوز الحماية."),
        ["04"] = new("04", "العنوان خارج النطاق", "عنوان القراءة/الكتابة خارج ذاكرة هذا الـPLC.", "تحقق من كتالوج الإشارات والعناوين؛ لا تُخمّن عنواناً. أبلغ المبرمج."),
        ["0B"] = new("0B", "الأمر غير قابل للتنفيذ في وضع PROGRAM", "الـPLC متوقف (PROGRAM) فلا يقبل هذا الأمر.", "اطلب من الفني تشغيل الـPLC (RUN/MONITOR) من اللوحة. البرنامج لا يغيّر الوضع."),
        ["13"] = new("13", "خطأ في مجموع التحقق FCS", "تشويش على الكابل أو توصيل/تأريض ضعيف أو عزل غير جيد.", "افحص الكابل والتأريض وابتعد عن الكابلات الكهربائية القوية؛ أعد المحاولة، وإن تكرر جرّب كابل/محوّل آخر."),
        ["14"] = new("14", "صيغة الإطار غير صحيحة (Format)", "الإطار المرسل ناقص أو بطول غير صحيح.", "أبلغ المبرمج مع رقم الأمر؛ لا يُعاد الإرسال تلقائياً."),
        ["15"] = new("15", "خطأ في بيانات الرقم/النطاق", "البيانات خارج النطاق المسموح أو أطول من المسموح.", "تحقق من قيم الوصفة (كمية كبيرة جداً؟) وصحّحها."),
        ["16"] = new("16", "الأمر غير مدعوم", "الـPLC لا يعرف هذا الأمر.", "تأكد أن المنفذ مضبوط على Host Link (C-mode) وأن موديل الـPLC صحيح."),
        ["18"] = new("18", "طول الإطار أكبر من المسموح", "الإطار تجاوز الحد الأقصى.", "أبلغ المبرمج؛ يجب تقسيم الأمر."),
        ["19"] = new("19", "الأمر غير قابل للتنفيذ حالياً", "الـPLC مشغول أو الحالة لا تسمح بالأمر الآن.", "انتظر لحظات وتحقق من حالة الـPLC على اللوحة. لا يُعاد الإرسال تلقائياً."),
        ["20"] = new("20", "تعذّرت القراءة / العملية", "حسب موديل الـPLC (قراءة غير ممكنة أو جدول I/O).", "راجع دليل Host Link لموديل CJ1M وحالة الـPLC من اللوحة."),
        ["21"] = new("21", "الأمر غير قابل للتنفيذ (حماية/حالة)", "الـPLC يرفض الأمر بسبب حماية أو حالة.", "راجع المهندس ولوحة الـPLC."),
        ["22"] = new("22", "الأمر غير قابل للتنفيذ (حماية ذاكرة/وضع)", "الذاكرة المطلوبة محمية أو الوضع لا يسمح.", "راجع المهندس؛ لا تتجاوز الحماية."),
        ["23"] = new("23", "ذاكرة المستخدم محمية من الكتابة", "مفتاح/إعداد الحماية مُفعّل في الـPLC.", "راجع مهندس الـPLC؛ لا تتجاوز الحماية."),
        ["A3"] = new("A3", "أُلغي الأمر: خطأ FCS في بيانات الإرسال", "تشويش أثناء إرسال أمر طويل.", "افحص الكابل والتأريض ثم أعد العملية بعد التأكد من الحالة (لا تُعد الإرسال آلياً)."),
        ["A4"] = new("A4", "أُلغي الأمر: خطأ صيغة في بيانات الإرسال", "الإطار اللاحق غير مطابق.", "أبلغ المبرمج."),
        ["A5"] = new("A5", "أُلغي الأمر: خطأ في بيانات الإرسال", "قيمة خارج النطاق في إطار لاحق.", "راجع القيم المرسلة."),
        ["A8"] = new("A8", "أُلغي الأمر: طول إطار غير صحيح", "إطار لاحق أطول من المسموح.", "أبلغ المبرمج."),
    };

    public static PlcErrorInfo ForEndCode(string code) => Codes.TryGetValue(code.Trim(), out var i) ? i
        : new(code, "رمز خطأ غير معروف من الـPLC: " + code, "رمز غير موجود في الجدول المعتمد.", "دوّن الرمز وراجع دليل Host Link للـPLC وأبلغ المبرمج.");

    private static readonly Regex EndCode = new(@"end code\s+([0-9A-Fa-f]{2})", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>Maps an exception/message text (English or Arabic) to an explanation. Never throws.</summary>
    public static PlcErrorInfo Translate(string? raw)
    {
        raw ??= ""; string t = raw.ToLowerInvariant();
        var m = EndCode.Match(raw);
        if (m.Success) return ForEndCode(m.Groups[1].Value.ToUpperInvariant());
        if (t.Contains("fcs mismatch")) return new("FCS", "رد الـPLC تالف (FCS غير مطابق)", "تشويش على الكابل أو توصيل ضعيف.", "افحص الكابل والتأريض والمحوّل USB-Serial؛ جرّب منفذاً/كابلاً آخر.");
        if (t.Contains("replied ic") || t.Contains("undefined command")) return new("IC", "الـPLC ردّ: أمر غير معرّف (IC)", "المنفذ ليس مضبوطاً على Host Link أو الموديل لا يدعم الأمر.", "في CX-Programmer اضبط منفذ الـPLC على Host Link، وتأكد من رقم الوحدة وسرعة النقل.");
        if (t.Contains("malformed")) return new("FRAME", "رد غير مفهوم من الـPLC", "بيانات مشوّهة أو إعدادات اتصال غير مطابقة.", "تحقق من 19200 / Even / 7 bit / 2 stop ورقم الوحدة 0، وافحص الكابل.");
        if (t.Contains("response for unit")) return new("UNIT", "رد من وحدة مختلفة عن المطلوبة", "رقم الوحدة (Unit) في البرنامج لا يطابق الـPLC.", "اضبط رقم الوحدة في الإعدادات ليطابق إعداد الـPLC (عادةً 0).");
        if (t.Contains("words, expected")) return new("LEN", "عدد البيانات المستلمة غير مطابق", "رد ناقص من الـPLC.", "أعد المحاولة؛ إن تكرر افحص الكابل وإعدادات الاتصال.");
        if (t.Contains("no complete response") || t.Contains("timeoutexception") || t.Contains("timed out") || t.Contains("timeout"))
            return new("TIMEOUT", "الـPLC لا يردّ (انتهت المهلة)", "الـPLC مطفأ، أو الكابل/المحوّل غير موصول، أو المنفذ COM خاطئ، أو إعدادات (السرعة/التماثل/رقم الوحدة) غير مطابقة.",
                "1) تأكد أن الـPLC يعمل. 2) افحص الكابل والمحوّل. 3) اختر المنفذ COM الصحيح. 4) راجع 19200/Even/7/2/وحدة 0. ملاحظة: لا يُعاد إرسال أي أمر كتابة تلقائياً بعد انتهاء المهلة.");
        if (t.Contains("access to the port") || t.Contains("unauthorizedaccess") || t.Contains("is denied") || t.Contains("already used") || t.Contains("access denied"))
            return new("PORT_BUSY", "المنفذ COM مشغول أو مرفوض", "برنامج آخر يستخدم المنفذ (Probeton القديم، CX-Programmer، أو نسخة ثانية من هذا البرنامج).", "أغلق أي برنامج آخر يستخدم المنفذ ثم أعد الاتصال.");
        if (t.Contains("does not exist") || t.Contains("could not find") || t.Contains("not found") && t.Contains("com") || t.Contains("غير موجود"))
            return new("PORT_MISSING", "المنفذ COM غير موجود", "المحوّل USB-Serial غير موصول أو أُعيد ترقيمه.", "وصّل المحوّل، راجع رقم المنفذ في «إدارة الأجهزة»، واضبطه في إعداد الاتصال.");
        if (t.Contains("semaphore timeout") || t.Contains("device is not functioning") || t.Contains("the i/o operation has been aborted") || t.Contains("ioexception"))
            return new("USB_DROP", "انقطع المنفذ التسلسلي أثناء العمل", "المحوّل USB-Serial انفصل أو تجمّد (شائع مع المحوّلات المقلّدة).", "أعد توصيل المحوّل ثم اضغط «اتصال». جرّب منفذ USB آخر وبدون موزّع (Hub).");
        if (t.Contains("read-only guard") || t.Contains("write guard") || t.Contains("readonlyapproval") || t.Contains("refused: a complete"))
            return new("GUARD", "منع الأمان في البرنامج الأمر", "حماية البرنامج تمنع الكتابة خارج الأوامر المعتمدة أو بدون اعتماد المهندس.", "هذا ليس عطلاً في الـPLC. تأكد من وضع الاتصال (تحكم) واعتماد المهندس.");
        if (raw.Contains("الوضع قراءة فقط") || raw.Contains("غير متصل بالـPLC")) return new("RO", "البرنامج في وضع القراءة فقط أو غير متصل", "الاتصال غير مفعّل للتحكم.", "افتح «إعداد الاتصال بالـPLC» واختر وضع «تحكم» ثم اتصل.");
        return new("OTHER", "خطأ غير مصنّف", string.IsNullOrWhiteSpace(raw) ? "لا توجد تفاصيل." : raw, "دوّن النص الظاهر وأبلغ المبرمج؛ التفاصيل في ملف الأعطال.");
    }

    /// <summary>One line for status bars.</summary>
    public static string Short(string? raw) { var i = Translate(raw); return i.Code == "OTHER" ? (raw ?? "") : i.Title + " — " + i.Fix; }

    /// <summary>Multi-line text for dialogs/details: title, cause, fix (+ original text for the record).</summary>
    public static string Full(string? raw)
    {
        var i = Translate(raw);
        if (i.Code == "OTHER") return i.Title + (string.IsNullOrWhiteSpace(raw) ? "" : "\n" + raw) + "\nالحل: " + i.Fix;
        return i.Title + "\nالسبب المحتمل: " + i.Cause + "\nما العمل: " + i.Fix + (string.IsNullOrWhiteSpace(raw) ? "" : "\n[التفصيل التقني: " + raw + "]");
    }
}
