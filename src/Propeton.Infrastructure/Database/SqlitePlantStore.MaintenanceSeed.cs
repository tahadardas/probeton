using Microsoft.Data.Sqlite;
using Propeton.Domain;

namespace Propeton.Infrastructure.Database;

public sealed partial class SqlitePlantStore
{
    /// <summary>Generic starting intervals - the engineer must adjust them to the manufacturer's manual. Seeded once, only while no plan exists.</summary>
    private static readonly (string Eq, string Task, MaintKind Kind, int? Days, int? Batches)[] DefaultPlans =
    {
        ("MIXER", "تشحيم محامل وأعمدة الخلاط", MaintKind.Lubrication, 3, null),
        ("MIXER", "فحص زيت علبة تروس الخلاط", MaintKind.Inspection, 90, null),
        ("MIXER", "فحص الشفرات والبطانة", MaintKind.Inspection, null, 2000),
        ("WBELT", "تشحيم بكرات سير الوزن", MaintKind.Lubrication, 14, null),
        ("WBELT", "فحص شدّ السير وانحرافه", MaintKind.Inspection, 30, null),
        ("IBELT", "تشحيم بكرات السير الصاعد", MaintKind.Lubrication, 14, null),
        ("IBELT", "فحص شدّ السير وانحرافه", MaintKind.Inspection, 30, null),
        ("SCREW1", "فحص زيت علبة تروس اللولب", MaintKind.Service, 90, null),
        ("SCREW2", "فحص زيت علبة تروس اللولب", MaintKind.Service, 90, null),
        ("SCREW3", "فحص زيت علبة تروس اللولب", MaintKind.Service, 90, null),
        ("SCREW4", "فحص زيت علبة تروس اللولب", MaintKind.Service, 90, null),
        ("LOADCELL", "التحقق من معايرة الوزن بأوزان قياسية", MaintKind.Calibration, 90, null),
        ("COMP", "تصريف ماء الكمبريسور وفحص الفلتر", MaintKind.Service, 7, null),
    };

    internal void SeedMaintenancePlans()
    {
        try
        {
            if (ListPlans(true).Count > 0) return;
            var eq = ListEquipment(true).ToDictionary(e => e.Code);
            foreach (var p in DefaultPlans) if (eq.TryGetValue(p.Eq, out var e)) AddPlan(e.Id, p.Task, p.Kind, p.Days, null, p.Batches, null, "system");
        }
        catch (Exception ex) when (ex is SqliteException or ArgumentException) { /* a failed seed must never stop the program; plans can be added by hand */ }
    }
}
