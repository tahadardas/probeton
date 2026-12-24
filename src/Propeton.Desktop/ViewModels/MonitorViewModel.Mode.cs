using Propeton.Domain;

namespace Propeton.Desktop.ViewModels;

/// <summary>Operator notices read from the PLC (read only): panel switched to manual, and a batch that does not finish.</summary>
public sealed partial class MonitorViewModel
{
    private static readonly string[] DoneTags = { "MABOSOK", "MCBOSOK", "MSBOSOK", "MKBOSOK" };
    private static readonly string[] SonagTags = { "AGSONAG", "CMSONAG", "SUSONAG", "KTSONAG" };
    private readonly DischargeStuckWatch _stuck = new();

    /// <summary>Persistent alarms from the panel state; they clear by themselves.</summary>
    public IReadOnlyList<DesiredAlarm> OperatorAlarms { get; private set; } = Array.Empty<DesiredAlarm>();
    public event Action? OperatorAlarmsChanged;
    private long[] _scalesSeen = Array.Empty<long>();
    public TimeSpan DischargeStuckAfter { get; set; } = TimeSpan.FromSeconds(120);

    private void EvaluateOperatorNotices(IReadOnlyDictionary<string, TagValue> live)
    {
        var alarms = new List<DesiredAlarm>();
        bool Fresh(string t) => live.TryGetValue(t, out var v) && v.Quality == SignalQuality.Fresh;
        bool On(string t) => live[t].Value != 0;
        if (Fresh("IOTOMOD") && Fresh("SEMIOTO") && !On("IOTOMOD") && !On("SEMIOTO"))
            alarms.Add(new("PLC_MANUAL_MODE", Severity.Warning, "المجبل على الوضع اليدوي وليس الآلي", "المفتاح على اليدوي: الخرجات الآلية متوقفة. أعده إلى الآلي ليكمل الـPLC الصبّة."));

        if (PanelRun && _panelRead && _panelBatch is null && _settings.GetBool("safety.guard_panel_runs"))
            alarms.Add(new("PANEL_UNMONITORED", Severity.Warning, "خلطة من اللوحة دون مراقبة وزن", "لا توجد أوزان مطلوبة مقروءة من الـPLC، فلن يصدر تنبيه زيادة لهذه الخلطة."));

        // A paused batch is not finishing because the operator stopped it, and a scale that is still moving is still working.
        // Only scales that have not reported «emptied» count: in a multi-cycle run the others are already weighing the next batch.
        var scales = Propeton.Infrastructure.Plc.StageMap.LiveScale.Where(Fresh).Select(t => (long)(short)(ushort)live[t].Value).ToArray();
        bool Moving(int i) => Math.Abs(scales[i] - _scalesSeen[i]) > 20 && !(Fresh(DoneTags[i]) && On(DoneTags[i]));
        if (_held || scales.Length == DoneTags.Length && _scalesSeen.Length == DoneTags.Length && Enumerable.Range(0, DoneTags.Length).Any(Moving)) _stuck.Reset();
        _scalesSeen = scales;

        if (DoneTags.All(Fresh))
        {
            _stuck.Observe(new(On("MABOSOK"), On("MCBOSOK"), On("MSBOSOK"), On("MKBOSOK"), _sm.State == BatchState.Ended, _sm.State == BatchState.Completed), DateTimeOffset.UtcNow, DischargeStuckAfter, DischargeStuckAfter + TimeSpan.FromSeconds(60));
            if (_stuck.Missing.Count > 0)
                alarms.Add(new("BATCH_NOT_FINISHING", Severity.Critical, "الصبّة لم تنتهِ: " + string.Join("، ", _stuck.Missing.Select(PartName)), string.Join(" | ", _stuck.Missing.Select(p => Explain(p, live)))));
        }
        else _stuck.Reset();

        bool changed = !alarms.Select(a => a.Code + a.Title).SequenceEqual(OperatorAlarms.Select(a => a.Code + a.Title));
        OperatorAlarms = alarms;
        if (changed) OperatorAlarmsChanged?.Invoke();
    }

    private static string PartName(StuckPart p) => p switch { StuckPart.Aggregate => "الركام", StuckPart.Cement => "الإسمنت", StuckPart.Water => "الماء", StuckPart.Additive => "المضاف", _ => "الخلاط" };

    private string Explain(StuckPart p, IReadOnlyDictionary<string, TagValue> live)
    {
        if (p == StuckPart.Mixer) return "الخلاط: لم يصل تأكيد تفريغه وإغلاق بابه (راجع حساسات باب الخلاط).";
        int i = (int)p;
        string scaleTag = Propeton.Infrastructure.Plc.StageMap.LiveScale[i], limitTag = SonagTags[i];
        bool have = live.TryGetValue(scaleTag, out var s) && s.Quality == SignalQuality.Fresh && live.TryGetValue(limitTag, out var l) && l.Quality == SignalQuality.Fresh;
        long scale = have ? (short)(ushort)live[scaleTag].Value : 0, limit = have ? (short)(ushort)live[limitTag].Value : 0;
        if (have && scale >= limit)
            return $"{PartName(p)}: قراءة الميزان {scale} ولم تنزل تحت حد «الميزان فارغ» {limit} (قيم الـPLC الخام) — بقيت مادة بالميزان أو انزاح صفره.";
        return p == StuckPart.Aggregate ? "الركام: لم يصل تأكيد تفريغ السير (تأكد أن سير الركام يعمل وحساس نهايته)." : $"{PartName(p)}: لم يؤكد الـPLC انتهاء تفريغه.";
    }
}
