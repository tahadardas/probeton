namespace Propeton.Desktop;

/// <summary>Menu structure transcribed from the photos of the legacy XP program (7 top-level menus).
/// Page = key of the page that opens it; null = not rebuilt yet (opens an honest "not implemented" page).</summary>
public sealed record MenuEntry(string Title, string? Page, string LegacyNote = "");
public sealed record MenuGroup(int Number, string Title, IReadOnlyList<MenuEntry?> Items);

public static class LegacyMenu
{
    public static readonly IReadOnlyList<MenuGroup> Groups = new MenuGroup[]
    {
        new(1,"قيد الدخول",new MenuEntry?[]{ new("الخلطة","recipeform"), new("المشتري","master.customer"), new("موقع العمل","master.site"), new("الشاحنة","master.truck"), new("السائق","master.driver"), new("الخدمة","master.service"), new("الطلبية","master.order"), new("المواد","master.material"), new("التخزين","master.stock") }),
        new(2,"الضبط",new MenuEntry?[]{ new("محددات الانتاج","settings:الإنتاج"), new("العطل","notifications"), new("الرطوبة",null), new("معلومات البحث والتصديق",null), new("الحدود العليا","settings:الوزن والتفاوت"), null, new("اختيار سايلو السمنت","silo"), new("ضبط سمنت السايلو","settings:السيلوهات والمواد"), new("تعريف مواد السايلو","settings:السيلوهات والمواد") }),
        new(3,"الانتاج",new MenuEntry?[]{ new("شاشة الانتاج","production"), new("خطة الانتاج",null), new("القيد اليدوي",null) }),
        new(4,"متابعة",new MenuEntry?[]{ new("المنتجات المسبقة","batches"), new("التجهيز اليومي","batches"), new("متابعة الدخول والخروج",null), new("حالات القيد",null) }),
        new(5,"تقرير",new MenuEntry?[]{ new("ضبط الارسالية",null), new("تقرير التجهيز","report.production"), new("قوائم التخزين — رصيد سيلوهات الإسمنت","cement.stock"), new("مشتريات الإسمنت (فواتير)","cement.purchases"), new("تقرير المواد المصروفة","report.dispensed"), new("م³ المصبوب — يومي","report.m3day"), new("م³ المصبوب — شهري","report.m3month"), new("م³ المصبوب — سنوي","report.m3year"), new("مجموع التجهيز","report.ptotals"), new("مجموع المواد المصروف","report.mtotals"), new("تقرير عن المواد المطلوبة والمعطى","report.reqgiven"), new("قيد اقياس الوزن اليدوي",null) }),
        new(6,"المستخدم",new MenuEntry?[]{ new("المستخدم","users","إدارة الحسابات — لا كلمات مرور افتراضية"), new("حقوق المستخدم","users") }),
        new(7,"النظام",new MenuEntry?[]{ new("خروج","exit"), new("عن البرنامج","about"), new("تعريف السيرفر","connection"), new("اختيار اللغة","settings:عام") }),
    };
    // Extra pages that are not in the legacy menu but exist in the new program.
    public static readonly (string Title, string Page)[] Extras = { (Views.MaintenanceView.MenuTitle, "maintenance"), (Views.ApiInfoView.MenuTitle, "api"), ("فحص المجبل — حي (قراءة فقط)", "health"), ("مقارنة أساس الوصفة (خلطة ↔ م³)", "basis"), ("مركز فحص المعدات — Offline", "diagnostics"), ("تحليل التقاط المنفذ التسلسلي", "capture"), ("إعداد الاتصال بالـPLC", "connection"), ("فحص PLC / الإشارات", "plc"), ("كتالوج الإشارات", "tags"), ("الإشعارات", "notifications"), ("💾 النسخ الاحتياطي والاستعادة", "backup"), ("الإعدادات", "settings"), (ThemeText.MenuAppearance, "appearance") };
}
