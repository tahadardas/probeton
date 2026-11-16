using Propeton.Domain;
namespace Propeton.Infrastructure.Diagnostics;

/// <summary>
/// Pure: turns the live safety state (hold request active, component health) into persistent notification-center alarms.
/// They clear by themselves when the condition clears. No I/O and no PLC command.
/// </summary>
public static class SafetyAlarmRules
{
    public static IReadOnlyList<DesiredAlarm> From(bool isHeld, HealthReport? health)
    {
        var l = new List<DesiredAlarm>();
        if (isHeld)
            l.Add(new("LOADING_HELD", Severity.Warning, "التحميل موقوف مؤقتاً",
                "طلب الانتظار (D577) فعّال في الـPLC. اضغط «استئناف» في شاشة الإنتاج بعد معالجة السبب؛ الإيقاف الفيزيائي يبقى بزر الطوارئ."));
        if (health is { LinkOk: true })
        {
            foreach (var c in health.Problems)
            {
                var sev = c.State == Health.Fault ? Severity.Critical : Severity.Warning;
                string why = c.Reasons.Count > 0 ? string.Join("؛ ", c.Reasons) : "مشكلة غير مفصَّلة";
                l.Add(new("HEALTH_" + c.Def.Id.ToUpperInvariant(), sev,
                    (sev == Severity.Critical ? "عطل: " : "تنبيه: ") + c.Def.NameAr, why + " — راجع صفحة «فحص المجبل»."));
            }
        }
        return l;
    }
}
