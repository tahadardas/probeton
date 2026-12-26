namespace Propeton.Domain;

public enum Severity { Info = 0, Warning = 1, Critical = 2 }

public sealed record NotificationItem(int Id, string Code, Severity Severity, string Title, string Message,
    DateTimeOffset FirstSeen, DateTimeOffset LastSeen, int Occurrences, bool Active, DateTimeOffset? AckedAt, string? AckedBy);

public sealed record DesiredAlarm(string Code, Severity Severity, string Title, string Message);

public sealed record AlarmContext(
    bool MixerUnverified, string ReferenceProfile, decimal AggregateSplitSum, int? BackupAgeDays, int BackupWarnDays,
    bool PlcConnected);

/// <summary>Pure rules: what alarms should be active right now. No I/O, no PLC commands.</summary>
public static class AlarmRules
{
    public static IReadOnlyList<DesiredAlarm> Evaluate(PlantSnapshot s, AlarmContext c)
    {
        var l = new List<DesiredAlarm>();
        if (!c.PlcConnected)
            l.Add(new("PLC_CONNECTION_LOST", Severity.Warning, "لا يوجد اتصال حي بالـPLC", "توقفت القراءات الحية وأوامر الإنتاج معطلة حتى عودة الاتصال والمصالحة."));
        if (c.MixerUnverified)
            l.Add(new("MIXER_UNVERIFIED", Severity.Warning, "الخلاط معطّل — موضع التعطيل غير مثبت",
                "لا يُفعَّل الخلاط ولا تُتجاوز قفوله من البرنامج. يلزم تأكيد المهندس (راجع قائمة التحقق الميدانية)."));
        if (c.ReferenceProfile == "PI150-04T")
            l.Add(new("PROFILE_04T_RISK", Severity.Info, "الملف المرجعي 04T: لا يحاكي تغذية الخلاط الراجعة",
                "01T/02T/03T يحاكون باب الخلاط (156.xx) بينما 04T يعتمد الحساسات الحقيقية فقط. تحميله على مجبل خلاطه معطّل قد يوقف الدورة — البرنامج لا يحمّل أي برنامج على المتحكم."));
        if (Math.Abs(c.AggregateSplitSum - 100m) > 0.1m)
            l.Add(new("SETTINGS_SPLIT_SUM", Severity.Warning, "مجموع نسب الركام ≠ 100%", $"المجموع الحالي {c.AggregateSplitSum:0.##}% — صحّح الإعدادات."));
        if (c.BackupWarnDays > 0 && (c.BackupAgeDays is null || c.BackupAgeDays > c.BackupWarnDays))
            l.Add(new("BACKUP_OLD", Severity.Warning, "لا توجد نسخة احتياطية حديثة", c.BackupAgeDays is null ? "لم تؤخذ نسخة بعد." : $"عمر آخر نسخة {c.BackupAgeDays} يوم."));
        if (s.Phase == ProductionPhase.Faulted)
            l.Add(new("BATCH_FAULT", Severity.Critical, "عطل في الدورة", s.Message));
        if (s.Phase == ProductionPhase.UnknownUntilReconciled)
            l.Add(new("BATCH_UNKNOWN", Severity.Critical, "حالة الصبّة مجهولة حتى المصالحة", "انقطعت قراءة إشارات الـPLC. تعود الحالة وحدها عند عودة القراءة؛ لا يُرسل أي أمر قبل ذلك."));
        return l;
    }
}

/// <summary>A single missed reading is not a lost link: the alarm waits for a few seconds of silence. Commands stay blocked meanwhile.</summary>
public sealed class LinkLossGrace
{
    public TimeSpan Delay { get; set; } = TimeSpan.FromSeconds(5);
    private DateTimeOffset? _since; private bool _seen;
    public bool Lost(bool connected, DateTimeOffset now)
    {
        if (connected) { _seen = true; _since = null; return false; }
        _since ??= now;
        return !_seen || now - _since >= Delay;
    }
}

/// <summary>Pure, edge-triggered operator messages. Persistent faults stay in <see cref="AlarmRules"/>.</summary>
public static class OperationalNotificationRules
{
    public static IReadOnlyList<DesiredAlarm> EvaluateTransition(PlantSnapshot? previous, PlantSnapshot current)
    {
        if (previous is null) return Array.Empty<DesiredAlarm>();
        var result = new List<DesiredAlarm>();
        if (previous.Connected != current.Connected)
        {
            if (current.Connected)
                result.Add(new("PLC_CONNECTED", Severity.Info, "عاد الاتصال بالـPLC", "القراءات الحية متاحة من جديد. تحقق من حالة الدورة قبل إرسال أي أمر."));
            // Link loss is a persistent state alarm (AlarmRules), not a transient event, so it is not duplicated here.
        }
        if (previous.Phase != current.Phase)
        {
            switch (current.Phase)
            {
                case ProductionPhase.Preparing:
                    result.Add(new("BATCH_STARTED", Severity.Info, "طلب بدء صبّة", "وصل طلب البدء إلى الـPLC؛ بانتظار أن يبدأ الوزن.")); break;
                case ProductionPhase.Paused:
                    result.Add(new("BATCH_PAUSED", Severity.Warning, "الإنتاج متوقف مؤقتاً", "PLC في وضع الانتظار. الاستئناف يتابع الخلطة نفسها من موضع التوقف.")); break;
                case ProductionPhase.Weighing when previous.Phase == ProductionPhase.Paused:
                    result.Add(new("BATCH_RESUMED", Severity.Info, "استؤنف الإنتاج", "خرج PLC من الانتظار ويتابع الخلطة من حيث توقفت.")); break;
                case ProductionPhase.Discharging:
                    result.Add(new("BATCH_DISCHARGING", Severity.Info, "بدأ تفريغ الصبّة", "وصلت الدورة إلى مرحلة التفريغ.")); break;
            }
        }
        return result;
    }
}

/// <summary>Which notifications may open a pop-up window. Everything is still recorded and counted on the bell.</summary>
public static class NotificationPopupPolicy
{
    /// <summary>While the program starts, everything already standing is only counted: no wall of windows.</summary>
    public static readonly TimeSpan StartQuiet = TimeSpan.FromSeconds(30);
    public static bool IsReminder(string code) => code.StartsWith("MAINT_", StringComparison.Ordinal)
        || code is "BACKUP_OLD" or "PROFILE_04T_RISK" or "MIXER_UNVERIFIED" or "SETTINGS_SPLIT_SUM";
    /// <summary>A critical fault always opens a window; a reminder never does; anything else only once the program is up.</summary>
    public static bool ShowsPopup(DesiredAlarm alarm, TimeSpan sinceStart) =>
        alarm.Severity == Severity.Critical || !IsReminder(alarm.Code) && sinceStart >= StartQuiet;
}
