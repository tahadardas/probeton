using System.Globalization;
namespace Propeton.Domain;

/// <summary>Settings added in 0.10: alert sound volume, silo stock thresholds, maintenance thresholds and the read-only status API.</summary>
public static partial class SettingsCatalog
{
    public const string StockMaint = "المخزون والصيانة", Api = "الربط الخارجي (قراءة فقط)";

    private static IEnumerable<SettingDefinition> FeatureSettings()
    {
        yield return I("sound.volume", Notif, "مستوى صوت التنبيهات", "يؤثر على نغمات التحذير والمعلومات وصوت إنذار الأعطال الحرجة. الكتم المؤقت من الزر في أعلى الشاشة.", 70, 10, 100, "%");
        yield return I("stock.low_batches", StockMaint, "تنبيه مخزون الإسمنت: عدد الصبّات المتبقية", "ينبّه عندما يكفي رصيد الصومعة (حسب دفتر التوريد) لهذا العدد من الصبّات أو أقل، بمعدل استهلاك آخر الصبّات. 0 = إيقاف هذا التنبيه.", 5, 0, 200, "صبّة");
        yield return I("stock.low_kg", StockMaint, "تنبيه مخزون الإسمنت: حد أدنى بالكيلوغرام", "ينبّه عندما ينخفض رصيد أي صومعة عن هذا الحد. 0 = إيقاف.", 0, 0, 100000, "كغ");
        yield return I("maint.soon_percent", StockMaint, "اقتراب موعد الصيانة", "تظهر المهمة «قريبة» في صفحة الصيانة عندما تبلغ هذه النسبة من فترتها. التنبيه المنبثق يصدر عند الاستحقاق الكامل فقط.", 90, 50, 99, "%");
        yield return B("api.enabled", Api, "تفعيل واجهة الحالة للقراءة فقط", "تعرض حالة المعمل وأرصدة الإسمنت والتنبيهات والصيانة على الشبكة المحلية (للهاتف مثلاً). لا تقبل أي أمر ولا تتصل بالـPLC. تتطلب رمز دخول يظهر في صفحة «الربط الخارجي».", false, SettingRisk.Sensitive);
        yield return I("api.port", Api, "منفذ الواجهة", "رقم المنفذ على هذا الحاسوب. غيّره إن كان مستخدماً.", 8765, 1024, 65535, "");
        yield return B("api.allow_lan", Api, "السماح بالوصول من الشبكة المحلية", "إيقاف = هذا الحاسوب فقط (127.0.0.1). تشغيل = أي جهاز على الشبكة يعرف الرمز يستطيع القراءة. قد يطلب ويندوز السماح في الجدار الناري عند أول تشغيل.", false, SettingRisk.Sensitive);
    }
}
