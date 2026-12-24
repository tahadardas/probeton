using Propeton.Domain;
namespace Propeton.Infrastructure.Diagnostics;

/// <summary>
/// Detects pneumatic aggregate gates that jam, without any position sensor (the ladder has none: IAGnnAC are manual buttons).
/// Evidence is the aggregate scale itself:
///   STUCK CLOSED — gate output ON for <c>StuckSeconds</c> but the scale rose less than <c>MinRiseKg</c> since it opened.
///   STUCK OPEN   — all gate outputs OFF but the scale keeps rising by more than <c>LeakKg</c> after a short settling time, confirmed by the next reading.
///   One jump is not enough: polls are seconds apart, so another gate can open and close between two of them.
/// Numbers that cannot mean a jam raise nothing: a rise still inside what the batch needs, a gate whose material is 0, a scale that was emptied
/// between two readings, or readings separated by a gap.
/// Pure and clock-injected; alarms stay latched until that bunker opens again (or <c>LatchSeconds</c> pass).
/// </summary>
public sealed class GateWatch
{
    public double StuckSeconds { get; set; } = 5;
    public decimal MinRiseKg { get; set; } = 3;
    public decimal LeakKg { get; set; } = 10;
    public double SettleSeconds { get; set; } = 2;
    public double LeakWindowSeconds { get; set; } = 8;
    public double LatchSeconds { get; set; } = 120;
    public double MaxGapSeconds { get; set; } = 15;
    private decimal _empty = decimal.MaxValue; private DateTimeOffset _lastAt;

    private sealed class Bin { public bool Open; public DateTimeOffset T0; public decimal W0; public bool Rising; public bool Reported; }
    private readonly Bin[] _bins = Enumerable.Range(0, 4).Select(_ => new Bin()).ToArray();
    private int _lastOpen = -1; private DateTimeOffset _closedAt; private decimal _wClosed; private bool _leakChecked; private decimal? _suspect;
    private readonly Dictionary<string, (DesiredAlarm Alarm, DateTimeOffset At)> _latched = new();

    public void Reset() { foreach (var b in _bins) { b.Open = false; b.Rising = false; b.Reported = false; } _lastOpen = -1; _leakChecked = true; _suspect = null; _empty = decimal.MaxValue; _latched.Clear(); }

    /// <summary>Returns the alarms to show now. <paramref name="newCritical"/> lists alarms raised by THIS call (for auto-hold).</summary>
    /// <param name="gateOn">Gate outputs; the first four are watched, any further one still explains a rising scale.</param>
    /// <param name="requiredKg">What this batch needs from each watched bunker; null when unknown.</param>
    public IReadOnlyList<DesiredAlarm> Update(DateTimeOffset now, IReadOnlyList<bool> gateOn, decimal? scaleKg, bool batchActive, out IReadOnlyList<DesiredAlarm> newCritical, IReadOnlyList<decimal>? requiredKg = null)
    {
        var fresh = new List<DesiredAlarm>();
        if (!batchActive || scaleKg is null) { if (!batchActive) Reset(); newCritical = fresh; Expire(now); return _latched.Values.Select(v => v.Alarm).ToList(); }
        decimal w = scaleKg.Value; bool any = gateOn.Skip(4).Any(x => x);
        if (_lastAt != default && (now - _lastAt).TotalSeconds > MaxGapSeconds)   // nothing is known about what happened in between
        { foreach (var b in _bins) b.Open = false; _lastOpen = -1; _leakChecked = true; _suspect = null; }
        _lastAt = now; _empty = Math.Min(_empty, w);
        decimal? total = requiredKg?.Sum(); if (total <= 0) total = null;
        bool PastBatch() => total is not { } t || w - _empty >= t + LeakKg;
        for (int i = 0; i < 4; i++)
        {
            var b = _bins[i]; bool on = gateOn[i]; any |= on;
            if (on && !b.Open) { b.Open = true; b.T0 = now; b.W0 = w; b.Rising = false; b.Reported = false; _latched.Remove("PLC_GATE_STUCK_CLOSED_" + (i + 1)); _leakChecked = true; }
            else if (!on && b.Open) { b.Open = false; _lastOpen = i; _closedAt = now; _wClosed = w; _leakChecked = false; _suspect = null; }
            if (b.Open)
            {
                if (w < b.W0 - MinRiseKg) { b.T0 = now; b.W0 = w; b.Rising = false; }   // emptied and reopened between two readings
                bool wanted = total is null || (requiredKg![i] > 0 && w - _empty < total);
                if (w - b.W0 >= MinRiseKg) b.Rising = true;
                if (wanted && !b.Rising && !b.Reported && (now - b.T0).TotalSeconds >= StuckSeconds)
                {
                    b.Reported = true;
                    var a = new DesiredAlarm("PLC_GATE_STUCK_CLOSED_" + (i + 1), Severity.Critical, $"بوابة الركام {i + 1} لا تُنزل مادة (معلّقة/مغلقة؟)",
                        $"أُمر بفتحها منذ {StuckSeconds:0} ثوانٍ ولم يزد الميزان {MinRiseKg:0.#} كغ (آخر زيادة {(w - b.W0):0.#} كغ). افحص ضغط الهواء وصمام البوابة والبنكر (فارغ/انسداد) وهزّازه. يمكن أن يوقف البرنامج الصبّة مؤقتاً تلقائياً.");
                    _latched[a.Code] = (a, now); fresh.Add(a);
                }
            }
        }
        if (any) { _leakChecked = true; _suspect = null; }
        else if (!_leakChecked && _lastOpen >= 0)
        {
            double dt = (now - _closedAt).TotalSeconds;
            if (_suspect is null)
            {
                if (dt > LeakWindowSeconds) _leakChecked = true;
                else if (dt >= SettleSeconds && w - _wClosed >= LeakKg && PastBatch()) _suspect = w;
            }
            else if (w - _suspect < LeakKg) { _leakChecked = true; _suspect = null; }   // it jumped once and stopped: not a flow
            else
            {
                _leakChecked = true; _suspect = null;
                var a = new DesiredAlarm("PLC_GATE_STUCK_OPEN_" + (_lastOpen + 1), Severity.Critical, $"بوابة الركام {_lastOpen + 1} عالقة مفتوحة (المادة تتدفق بعد الإغلاق)",
                    $"أُغلقت البوابة لكن الميزان ارتفع {(w - _wClosed):0.#} كغ بعد الإغلاق. افحص البوابة الهوائية الآن؛ الوزن النهائي سيكون زائداً عن الوصفة.");
                _latched[a.Code] = (a, now); fresh.Add(a);
            }
        }
        Expire(now); newCritical = fresh;
        return _latched.Values.Select(v => v.Alarm).ToList();
    }
    private void Expire(DateTimeOffset now) { foreach (var k in _latched.Where(p => (now - p.Value.At).TotalSeconds > LatchSeconds).Select(p => p.Key).ToList()) _latched.Remove(k); }
}
