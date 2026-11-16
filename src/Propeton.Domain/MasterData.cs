using System.Globalization;

namespace Propeton.Domain;

public enum FieldKind { Text, Int, Decimal, Bool, Date, Ref }

/// <summary>One field of a legacy "قيد الدخول" screen. Names/labels come from the Arabic user manual (Probeton_Ar_7139.pdf, chapter 1).</summary>
public sealed record EntityField(string Key, string Label, FieldKind Kind = FieldKind.Text, bool Required = false, bool ReadOnly = false, string? RefEntity = null);

public sealed record EntityDefinition(string Key, string Title, string ManualRef, EntityField[] Fields, bool AutoCode = false)
{
    public string NameKey => Fields.Any(f => f.Key == "name") ? "name" : Fields.First(f => f.Key != "code").Key;
}

public static class MasterCatalog
{
    private static EntityField T(string k, string l, bool req = false) => new(k, l, FieldKind.Text, req);
    private static EntityField R(string k, string l, string e, bool req = false) => new(k, l, FieldKind.Ref, req, false, e);

    public static readonly IReadOnlyList<EntityDefinition> All = new EntityDefinition[]
    {
        new("customer","المشتري (الزبون)","دليل 2.1 ص5", new[]{ T("code","كود المشتري",true), T("name","اسم المشتري",true), T("search","كود البحث"), T("phone","تلفون"), T("fax","فاكس"), T("address1","العنوان 1"), T("address2","العنوان 2"), T("governorate","المحافظة"), T("district","الناحية / القضاء"), T("tax_office","دائرة الضريبة"), T("tax_no","الرقم الضريبي") }),
        new("site","موقع العمل","دليل 3.1 ص6", new[]{ T("code","كود الموقع",true), T("name","اسم الموقع",true), T("search","كود البحث"), R("customer","اسم المشتري","customer",true), T("phone","تلفون"), T("fax","فاكس"), T("address1","العنوان 1"), T("address2","العنوان 2"), T("governorate","المحافظة"), T("district","الناحية / القضاء") }),
        new("truck","الشاحنة (الخباطة)","دليل 4.1 ص7", new[]{ T("code","كود الشاحنة"), T("number","رقم العربة",true), T("search","كود البحث"), T("register_no","رقم السجل"), new("capacity","السعة (م³)",FieldKind.Decimal), T("type","النوع"), new("active","متواجد",FieldKind.Bool), R("driver","السائق","driver") }, AutoCode: true),
        new("driver","السائق","دليل 5.1 ص7", new[]{ T("code","كود السائق",true), T("name","اسم السائق",true), T("search","كود البحث"), T("register_no","رقم السجل"), T("address","العنوان"), T("phone","تلفون"), new("active","متواجد",FieldKind.Bool) }),
        new("service","الخدمة","دليل 6.1 ص8", new[]{ T("code","كود الخدمة",true), T("name","اسم الخدمة (بالضخ، مزج، مع مضافات…)",true), T("search","كود البحث") }),
        new("order","الطلبية","دليل 7.1 ص9", new[]{ T("code","كود الطلبية"), new("date","التاريخ",FieldKind.Date,true), R("customer","المشتري","customer",true), R("site","موقع العمل","site"), R("recipe","الوصفة","recipe"), new("required_m3","المطلوب (م³)",FieldKind.Decimal,true), new("delivered_m3","المعطى (م³) — يتحدث تلقائياً",FieldKind.Decimal,false,true), R("service1","الخدمة 1","service"), R("service2","الخدمة 2","service"), T("notes","إيضاح"), R("driver","السائق","driver") }, AutoCode: true),
        new("material","المواد","دليل 8.1 ص10", new[]{ T("code","كود المادة",true), T("name","اسم المادة",true), T("type","نوع المادة"), T("place","مكان الانتاج"), new("warn_qty","كمية التحذير",FieldKind.Decimal) }),
        new("stock","التخزين","دليل 9.1 ص11", new[]{ T("code","رقم التخزين"), R("material","اسم المادة","material",true), new("qty","الكمية",FieldKind.Decimal,true), T("responsible","الشخص المسؤول"), T("other_person","شخص مبدّل"), T("notes","إيضاح") }, AutoCode: true),
    };
    public static EntityDefinition Get(string key) => All.First(e => e.Key == key);

    /// <summary>Validates raw text values. <paramref name="refExists"/>(entity, code) checks references. Returns Arabic error or null.</summary>
    public static string? Validate(EntityDefinition d, IReadOnlyDictionary<string, string> v, Func<string, string, bool> refExists)
    {
        foreach (var f in d.Fields)
        {
            v.TryGetValue(f.Key, out var s); s = (s ?? "").Trim();
            if (f.Key == "code" && d.AutoCode) continue;
            if (f.ReadOnly) continue;
            if (s.Length == 0) { if (f.Required) return $"الحقل «{f.Label}» مطلوب"; continue; }
            if (s.Length > 200) return $"الحقل «{f.Label}» طويل جداً";
            switch (f.Kind)
            {
                case FieldKind.Int: if (!int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i) || i < 0) return $"«{f.Label}» يجب أن يكون عدداً صحيحاً غير سالب"; break;
                case FieldKind.Decimal: if (!decimal.TryParse(s, NumberStyles.Number, CultureInfo.InvariantCulture, out var m) || m < 0 || m > 999999999m) return $"«{f.Label}» يجب أن يكون رقماً غير سالب"; break;
                case FieldKind.Bool: if (s is not ("0" or "1")) return $"«{f.Label}» قيمة غير صحيحة"; break;
                case FieldKind.Date: if (!DateTime.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)) return $"«{f.Label}» تاريخ غير صحيح (yyyy-MM-dd)"; break;
                case FieldKind.Ref: if (!refExists(f.RefEntity!, s)) return $"«{f.Label}»: القيمة «{s}» غير موجودة"; break;
            }
        }
        return null;
    }
}
