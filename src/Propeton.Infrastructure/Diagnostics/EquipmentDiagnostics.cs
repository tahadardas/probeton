using System.Text.Json;
using Propeton.Infrastructure.Plc;

namespace Propeton.Infrastructure.Diagnostics;

/// <summary>A documentation-only diagnostic; it never sends a PLC frame, forces an input, or energizes an output.</summary>
public sealed record EquipmentDiagnostic(string Id, string Area, string Title, string FieldProcedure,
    IReadOnlyList<string> SymbolNames, bool LockedOut);
public enum DiagnosticVerdict { HistoricalSymbolMatch, SymbolMismatch, FieldVerificationRequired, MixerOutOfService, LocalDatabaseOk, LocalDatabaseError }
public sealed record DiagnosticCheck(DateTimeOffset CheckedAt, string ItemId, DiagnosticVerdict Verdict,
    string Details, string Reference, bool PhysicalTestPerformed = false);

public static class EquipmentDiagnostics
{
    public const string SourceId = "PI150-04T HISTORICAL CXT";
    public static readonly IReadOnlyList<EquipmentDiagnostic> Catalog = new EquipmentDiagnostic[]
    {
        new("belt", "السيور الناقلة", "فحص جاهزية السير الناقل", "تحديد إشارات السير وحالة القواطع والحساسات، ثم مراجعة تغذية وإذن التشغيل مع الفني. لا تحريك من البرنامج.", new[] { "M2BANT", "M2BANTB", "MBNTKLT" }, false),
        new("agg_scale", "ميزان الركام 1", "اختبار ميزان الركام", "تحقق من تعريف قراءة الميزان والقيمة المطلوبة والتصفير والانجراف والتسامح وفق خطة معايرة معتمدة.", new[] { "AG1OLC", "AG1IST", "AG1TARD", "AG1HAS" }, false),
        new("agg_scale_2", "ميزان الركام 2", "اختبار ميزان الركام الثاني", "راجع قنوات الوزن وقراءة الصفر والثبات ومطابقة القياس مع الوزن المرجعي في اختبار ميداني مستقل.", new[] { "AG2OLC", "AG2IST" }, false),
        new("agg_gate", "بوابات الركام", "اختبار حساسات بوابات الركام", "مقارنة مؤشرات الفتح والإغلاق بالمفتاح الحدّي المعتمد؛ لا إرسال أمر فتح أو غلق من شاشة التشخيص.", new[] { "QAG11AC", "IAG11AC" }, false),
        new("cement_scale", "ميزان الإسمنت", "اختبار ميزان الإسمنت", "راجع الصفر والثبات وقيمة الطلب وفروق القراءات بمساعدة فني الوزن؛ لا تشغيل لولب الإسمنت.", new[] { "CM1OLC", "CM1IST", "CM1TARD", "CM1HAS" }, false),
        new("cement_gate", "صوامع وخط الإسمنت", "اختبار إشارات مسار الإسمنت", "مراجعة حالة الحساسات ومستويات الصوامع وتوصيلات وحدات I/O قبل الاختبار الميداني المؤهّل.", new[] { "QCM12ST", "MCM1ST" }, false),
        new("water_scale", "ميزان الماء", "اختبار ميزان الماء", "مراجعة قراءات قناة الماء والتصفير والتسامح؛ منع فتح صمامات الماء من البرنامج.", new[] { "SU1OLC", "SU1IST", "SU1TARD", "SU1HAS" }, false),
        new("water_valve", "صمامات الماء", "اختبار إشارات صمامات الماء", "توثيق مواضع صمامات الماء واستجابات الحساسات تحت إشراف الفني، دون فتحها.", new[] { "QSU11AC" }, false),
        new("additive_scale", "ميزان الإضافات", "اختبار ميزان الإضافات", "توثيق قنوات الإضافات ودقة الكميات الصغيرة قبل التشغيل التجاري.", new[] { "KT1OLC", "KT1IST", "KT1TARD", "KT1HAS" }, false),
        new("additive_valve", "مضخات الإضافات", "اختبار إشارات الإضافات", "التحقق من خرائط I/O والسعات والاتجاهات قبل اختبار المضخات بالموقع.", new[] { "QKT1ST" }, false),
        new("moisture", "الرطوبة", "اختبار مستشعرات الرطوبة", "تحديد مصدر القيم ووحدة الترميز والمعايرة والتعويض المائي، ثم مقارنة القراءات بعينة مرجعية.", new[] { "AG1NEM", "AG2NEM", "NEMYOK" }, false),
        new("safety", "سلامة وموانع التشغيل", "اختبار إشارات السلامة", "الحالات المنطقية الظاهرة لا تثبت سلامة دائرة E-stop الفيزيائية؛ لا اختبار حركة قبل فحص سلامة مستقل.", new[] { "IACIL", "GACIL", "MHAZIR", "PHAZIR" }, false),
        new("handshake", "تسلسل الإنتاج", "اختبار إشارات دورة الإنتاج", "مطابقة تعريف حالة البدء والطلب والانتقال بين المراحل؛ لا اختبار صبّة حقيقية قبل إثبات منطق تعديل الخلاط.", new[] { "MURTBAS", "MPLCBAS", "MUPDATE", "MSTART", "MURTSON" }, false),
        new("mixer", "أوامر الخلاط من الحاسوب", "أوامر الخلاط (غير مستعملة)", "الخلاط مُصلَح ويعمل آلياً من سلم الـPLC. كلمات MMIXSTR/MMIXSTP لا قارئ لها في السلم، فلا يُرسل الحاسوب أوامر تشغيل أو إيقاف للخلاط.", new[] { "MMIXSTR", "MMIXSTP", "MMIXRES", "MIXERON", "MIXEROFF" }, true),
        new("comms", "بروتوكول الاتصال", "فحص مستندات الاتصال", "قارن إعدادات Serial وملف Golden Capture والـEnd Code على منصة معزولة؛ لا فتح COM من صفحة التشخيص.", Array.Empty<string>(), false),
        new("db", "قاعدة البيانات", "اختبار سلامة SQLite", "فحص تكامل قاعدة البيانات محليًا دون PLC، مع توثيق نتيجة الفحص.", Array.Empty<string>(), false),
    };

    public static IReadOnlyDictionary<string, string> LoadHistorical04TAddresses()
    {
        using var resource = typeof(EquipmentDiagnostics).Assembly.GetManifestResourceStream(
            "Propeton.Infrastructure.Plc.pi150_04t_diagnostics_reference.json")
            ?? throw new InvalidOperationException("PI150-04T diagnostics reference missing");
        using var doc = JsonDocument.Parse(resource);
        return doc.RootElement.GetProperty("symbols").EnumerateObject().ToDictionary(x => x.Name,
            x => x.Value.GetProperty("address").GetString()!, StringComparer.OrdinalIgnoreCase);
    }

    public static DiagnosticCheck CheckHistoricalDefinition(EquipmentDiagnostic def, TagCatalog catalog04T,
        IReadOnlyDictionary<string, string> historical04T)
    {
        var now = DateTimeOffset.UtcNow;
        if (def.LockedOut) return new(now, def.Id, DiagnosticVerdict.MixerOutOfService,
            "الخلاط يعمل آلياً من سلم الـPLC؛ لا يرسل الحاسوب أوامر تشغيل/إيقاف له (لا قارئ لها في السلم).", SourceId);
        if (def.SymbolNames.Count == 0) return new(now, def.Id, DiagnosticVerdict.FieldVerificationRequired,
            "لا توجد خريطة إشارات لهذه المهمة. يلزم تحقق موقعي/التقاط اتصال؛ لا اختبار معدات تم.", SourceId);
        var errors = new List<string>();
        foreach (var name in def.SymbolNames)
        {
            if (!historical04T.TryGetValue(name, out var expected)) errors.Add(name + ": missing from 04T historical reference");
            else if (!catalog04T.TryGet(name, out var tag)) errors.Add(name + ": missing from embedded 04T catalog");
            else if (!string.Equals(tag.Address.ToString(), expected, StringComparison.OrdinalIgnoreCase))
                errors.Add(name + ": catalog=" + tag.Address + ", reference=" + expected);
        }
        return errors.Count == 0
            ? new(now, def.Id, DiagnosticVerdict.HistoricalSymbolMatch,
                $"تطابقت أسماء وعناوين {def.SymbolNames.Count} رموز بين كتالوج 04T المضمّن والمرجع المستخرج من CXT 04T. هذا ليس فحص أجهزة ولا إثبات توافق PLC الفعلي.", SourceId)
            : new(now, def.Id, DiagnosticVerdict.SymbolMismatch, string.Join(" | ", errors), SourceId);
    }
}
