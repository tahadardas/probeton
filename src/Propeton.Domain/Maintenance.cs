using System.Globalization;

namespace Propeton.Domain;

/// <summary>What was done to a machine. Values are stored as integers - never renumber.</summary>
public enum MaintKind { Lubrication = 1, Service = 2, Repair = 3, PartReplacement = 4, Inspection = 5, Calibration = 6 }

public static class MaintText
{
    public static string Kind(MaintKind k) => k switch
    {
        MaintKind.Lubrication => "تشحيم",
        MaintKind.Service => "صيانة دورية",
        MaintKind.Repair => "إصلاح عطل",
        MaintKind.PartReplacement => "استبدال قطع",
        MaintKind.Inspection => "فحص",
        MaintKind.Calibration => "معايرة",
        _ => k.ToString()
    };
    public static readonly IReadOnlyList<MaintKind> AllKinds = new[] { MaintKind.Lubrication, MaintKind.Service, MaintKind.Repair, MaintKind.PartReplacement, MaintKind.Inspection, MaintKind.Calibration };
}

/// <summary>A machine whose maintenance is tracked. RuntimeSource: NONE | BATCH (hours = sum of batch durations) | BITS:NAME1,NAME2 (hours = time any of these PLC output bits was on, counted by this program while connected).</summary>
public sealed record MaintEquipment(int Id, string Code, string Name, string Group, string RuntimeSource, bool Active)
{
    public IReadOnlyList<string> RuntimeBits => RuntimeSource.StartsWith("BITS:", StringComparison.Ordinal)
        ? RuntimeSource[5..].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) : Array.Empty<string>();
}

/// <summary>Cumulative usage counters at a moment. Hours are approximate (see <see cref="MaintEquipment"/>).</summary>
public sealed record MaintUsage(decimal Hours, int Batches, decimal M3)
{
    public static readonly MaintUsage Zero = new(0, 0, 0);
}

public sealed record MaintPart(string Name, string PartNo, decimal Qty, string Unit, string Note);

public sealed record MaintEventInput(int EquipmentId, MaintKind Kind, DateTime PerformedAt, string Technician, string Description,
    string Lubricant, string LubePoint, int DowntimeMin, int? PlanId, IReadOnlyList<MaintPart> Parts);

public sealed record MaintEvent(int Id, int EquipmentId, string EquipmentName, MaintKind Kind, DateTime PerformedAt, string Technician, string Description,
    string Lubricant, string LubePoint, int DowntimeMin, int? PlanId, MaintUsage Usage, string RecordedBy, bool Voided, string VoidReason, IReadOnlyList<MaintPart> Parts);

/// <summary>A recurring task. Any combination of intervals may be set; the task is due when the first one is reached. Base* is the baseline when no event was recorded yet.</summary>
public sealed record MaintPlan(int Id, int EquipmentId, string Task, MaintKind Kind, int? EveryDays, decimal? EveryHours, int? EveryBatches, decimal? EveryM3,
    bool Active, DateTime BaseDate, MaintUsage BaseUsage);

public enum DueState { Ok, Soon, Overdue }

public sealed record PlanStatus(MaintPlan Plan, string EquipmentName, DateTime LastDone, DueState State, decimal Fraction, string Detail);

/// <summary>Pure rules for the maintenance log. No I/O.</summary>
public static class MaintenanceRules
{
    public const int MaxText = 1000;

    /// <summary>Arabic error or null.</summary>
    public static string? Validate(MaintEventInput e, DateTime now)
    {
        if (e.EquipmentId <= 0) return "اختر المعدة أولاً.";
        if (string.IsNullOrWhiteSpace(e.Technician)) return "اسم الفني مطلوب.";
        if (e.Technician.Trim().Length > 60) return "اسم الفني طويل (الحد 60 حرفاً).";
        string desc = (e.Description ?? "").Trim();
        if (desc.Length > MaxText) return $"الوصف طويل (الحد {MaxText} حرف).";
        if (e.Kind == MaintKind.Lubrication)
        {
            if (string.IsNullOrWhiteSpace(e.LubePoint) && desc.Length == 0) return "حدّد نقطة التشحيم أو اكتب ملاحظة.";
        }
        else if (desc.Length < 3) return "اكتب وصف العمل المنجز.";
        if ((e.Lubricant ?? "").Length > 80 || (e.LubePoint ?? "").Length > 120) return "نص التشحيم طويل.";
        if (e.PerformedAt > now.AddMinutes(5)) return "تاريخ العمل في المستقبل.";
        if (e.PerformedAt < now.AddYears(-5)) return "تاريخ العمل قديم جداً (أكثر من 5 سنوات).";
        if (e.DowntimeMin < 0 || e.DowntimeMin > 60 * 24 * 30) return "مدة التوقف غير منطقية.";
        if (e.Kind == MaintKind.PartReplacement && e.Parts.Count == 0) return "سجّل القطعة المستبدلة (الاسم والكمية).";
        foreach (var p in e.Parts)
        {
            if (string.IsNullOrWhiteSpace(p.Name) || p.Name.Trim().Length > 80) return "اسم القطعة مطلوب (الحد 80 حرفاً).";
            if (p.Qty <= 0 || p.Qty > 100000) return $"كمية القطعة «{p.Name}» غير صحيحة.";
            if ((p.PartNo ?? "").Length > 60 || (p.Unit ?? "").Length > 20 || (p.Note ?? "").Length > 200) return $"بيانات القطعة «{p.Name}» طويلة.";
        }
        return null;
    }

    public static string? ValidateEquipment(string code, string name, string runtimeSource)
    {
        if (code.Length is < 2 or > 20 || !code.All(ch => ch is >= 'A' and <= 'Z' or >= '0' and <= '9' or '_')) return "رمز المعدة: حروف إنجليزية كبيرة وأرقام فقط (2–20).";
        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > 60) return "اسم المعدة مطلوب (الحد 60 حرفاً).";
        if (runtimeSource is "NONE" or "BATCH") return null;
        if (runtimeSource.StartsWith("BITS:", StringComparison.Ordinal))
        {
            var bits = runtimeSource[5..].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (bits.Length > 0 && bits.All(b => b.Length is >= 2 and <= 16 && b.All(ch => ch is >= 'A' and <= 'Z' or >= '0' and <= '9' or '_'))) return null;
        }
        return "مصدر ساعات التشغيل غير صحيح (NONE أو BATCH أو BITS:اسم1,اسم2).";
    }

    public static string? ValidatePlan(string task, int? days, decimal? hours, int? batches, decimal? m3)
    {
        if (string.IsNullOrWhiteSpace(task) || task.Trim().Length > 100) return "اسم المهمة مطلوب (الحد 100 حرف).";
        if (days is null && hours is null && batches is null && m3 is null) return "حدّد فترة واحدة على الأقل (أيام أو ساعات أو صبّات أو م³).";
        if (days is <= 0 or > 3650 || hours is <= 0 or > 200000 || batches is <= 0 or > 10_000_000 || m3 is <= 0 or > 100_000_000) return "الفترة يجب أن تكون رقماً موجباً معقولاً.";
        return null;
    }

    /// <summary>Progress of one plan since <paramref name="lastDone"/> (whose usage snapshot is <paramref name="baseline"/>).</summary>
    public static PlanStatus Evaluate(MaintPlan p, string equipmentName, DateTime lastDone, MaintUsage baseline, MaintUsage now, DateTime today, decimal soonFraction = 0.9m)
    {
        var parts = new List<(decimal Fraction, string Remaining, string Over)>();
        if (p.EveryDays is { } d)
        {
            int used = Math.Max(0, (today.Date - lastDone.Date).Days);
            parts.Add((used / (decimal)d, $"تبقّى {Math.Max(0, d - used)} يوم", $"تأخّرت {used - d} يوم"));
        }
        if (p.EveryHours is { } h)
        {
            decimal used = Math.Max(0, now.Hours - baseline.Hours);
            parts.Add((used / h, $"تبقّى {Fmt(Math.Max(0, h - used))} ساعة", $"تجاوزت {Fmt(used - h)} ساعة"));
        }
        if (p.EveryBatches is { } b)
        {
            int used = Math.Max(0, now.Batches - baseline.Batches);
            parts.Add((used / (decimal)b, $"تبقّى {Math.Max(0, b - used)} صبّة", $"تجاوزت {used - b} صبّة"));
        }
        if (p.EveryM3 is { } m)
        {
            decimal used = Math.Max(0, now.M3 - baseline.M3);
            parts.Add((used / m, $"تبقّى {Fmt(Math.Max(0, m - used))} م³", $"تجاوزت {Fmt(used - m)} م³"));
        }
        if (parts.Count == 0) return new PlanStatus(p, equipmentName, lastDone, DueState.Ok, 0, "");
        var worst = parts.OrderByDescending(x => x.Fraction).First();
        var state = worst.Fraction >= 1 ? DueState.Overdue : worst.Fraction >= soonFraction ? DueState.Soon : DueState.Ok;
        return new PlanStatus(p, equipmentName, lastDone, state, worst.Fraction, state == DueState.Overdue ? worst.Over : worst.Remaining);
    }

    private static string Fmt(decimal v) => v.ToString("0.#", CultureInfo.InvariantCulture);

    /// <summary>Only overdue plans raise a (persistent, auto-clearing) notification - "soon" stays on the maintenance page to avoid noise.</summary>
    public static IReadOnlyList<DesiredAlarm> Alarms(IEnumerable<PlanStatus> statuses) =>
        statuses.Where(s => s.State == DueState.Overdue && s.Plan.Active)
            .Select(s => new DesiredAlarm("MAINT_DUE_" + s.Plan.Id.ToString(CultureInfo.InvariantCulture), Severity.Warning,
                "صيانة مستحقة: " + s.Plan.Task, $"{s.EquipmentName} — {s.Detail}. آخر تنفيذ: {s.LastDone:yyyy-MM-dd}. سجّل التنفيذ من صفحة «الصيانة والتتبع».")).ToList();
}
