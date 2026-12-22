namespace Propeton.Infrastructure.Plc;

public enum OverLevel { None = 0, Pause = 1, Alarm = 2 }
/// <summary>One material as seen by the guard: required kg for this batch vs. measured kg now.</summary>
public sealed record OverInput(string Key, string Name, decimal Required, decimal Measured, bool Fresh);
public sealed record OverItem(string Key, string Name, decimal Required, decimal Measured, decimal Over, OverLevel Level, IReadOnlyList<string> OpenOutputs)
{
    /// <summary>What the PLC outputs say about the gate: still being opened by the ladder, or closed while weight keeps rising.</summary>
    public string Diagnosis => OpenOutputs.Count > 0
        ? $"الـPLC ما زال يفتح الخرج ({string.Join("، ", OpenOutputs)}) — التحميل لم يتوقف بعد"
        : "خرج البوابة مطفأ في الـPLC والوزن مرتفع ⇒ البوابة عالقة ميكانيكياً أو المادة تتسرّب من البنكر";
}
public sealed record OverStatus(OverLevel Level, IReadOnlyList<OverItem> Items, bool Escalated);

/// <summary>
/// Watches measured weights against the batch's required weights (read-only logic, no PLC access).
/// Two thresholds: Pause (default 20 kg over) and Alarm (default 50 kg over). A reading must be over for two consecutive samples,
/// the result is latched until <see cref="Acknowledge"/> or the batch ends, and values that were already over when the batch armed
/// (stale words not yet cleared by the ladder) are ignored until they drop below the Pause threshold.
/// </summary>
public sealed class OverweightGuard
{
    public decimal PauseOver { get; set; } = 20; public decimal AlarmOver { get; set; } = 50;
    /// <summary>Per-material allowed overshoot (kg); returns 0 or less to use <see cref="PauseOver"/>. The alarm level keeps the AlarmOver/PauseOver ratio.</summary>
    public Func<string, decimal>? ToleranceKg { get; set; }
    private decimal PauseFor(string key) { var t = ToleranceKg?.Invoke(key) ?? 0; return t > 0 ? t : PauseOver; }
    private decimal AlarmFor(string key) { var t = ToleranceKg?.Invoke(key) ?? 0; return t > 0 ? t * (PauseOver > 0 ? Math.Max(1, AlarmOver / PauseOver) : 2.5m) : AlarmOver; }
    private readonly Dictionary<string, int> _hits = new(); private readonly Dictionary<string, OverLevel> _latched = new();
    private readonly HashSet<string> _stale = new(); private readonly Dictionary<string, OverLevel> _acked = new(); private bool _armed; private OverLevel _reported;
    /// <summary>An acknowledged material raises again when it grows from a warning into the critical level.</summary>
    public bool RealarmOnEscalation { get; set; } = true;

    /// <summary>Setting key holding the alert limit of one material row (AGG1..AGG4, CEM1..CEM4, WAT, ADD). All cement silos share one limit.</summary>
    public static string ToleranceSetting(string key) => key.StartsWith("AGG") ? $"safety.tol_agg{key[3]}_kg" : key.StartsWith("CEM") ? "safety.tol_cem_kg" : key == "WAT" ? "safety.tol_wat_kg" : "safety.tol_add_kg";

    public static IReadOnlyList<string> OutputsOf(string key) => key switch
    {
        _ when key.StartsWith("AGG") => new[] { $"QAG{key[3]}1AC", $"QAG{key[3]}2AC" },
        _ when key.StartsWith("CEM") => new[] { $"QCM{key[3]}ST", $"QCM{key[3]}2ST" },
        "WAT" => new[] { "QSU11AC", "QSU12AC", "QSU21AC", "QSU22AC" },
        "ADD" => new[] { "QKT1ST", "QKT2ST" },
        _ => Array.Empty<string>()
    };

    public void Reset() { _hits.Clear(); _latched.Clear(); _stale.Clear(); _acked.Clear(); _armed = false; _reported = OverLevel.None; }

    /// <summary>User saw the alarm: stop re-raising for materials that are still over until they come back under the Pause threshold.</summary>
    public void Acknowledge() { foreach (var (k, lvl) in _latched) _acked[k] = lvl; _latched.Clear(); _hits.Clear(); _reported = OverLevel.None; }

    public OverStatus Evaluate(bool batchActive, IReadOnlyList<OverInput> inputs, IReadOnlySet<string> lit)
    {
        if (!batchActive) { if (_armed || _latched.Count > 0) Reset(); return new(OverLevel.None, Array.Empty<OverItem>(), false); }
        bool first = !_armed; _armed = true;
        foreach (var i in inputs)
        {
            if (!i.Fresh) continue;
            decimal over = i.Measured - i.Required;
            if (first && over >= PauseFor(i.Key)) _stale.Add(i.Key);
            if (over < PauseFor(i.Key)) { _stale.Remove(i.Key); _acked.Remove(i.Key); _hits[i.Key] = 0; continue; }
            if (_stale.Contains(i.Key)) continue;
            var lvl = over >= AlarmFor(i.Key) ? OverLevel.Alarm : OverLevel.Pause;
            if (_acked.TryGetValue(i.Key, out var seen) && (!RealarmOnEscalation || lvl <= seen)) continue;
            _hits[i.Key] = _hits.GetValueOrDefault(i.Key) + 1;
            if (_hits[i.Key] < 2) continue;
            if (!_latched.TryGetValue(i.Key, out var old) || lvl > old) _latched[i.Key] = lvl;
        }
        var items = new List<OverItem>();
        foreach (var (k, lvl) in _latched.OrderByDescending(x => x.Value))
        {
            var inp = inputs.First(x => x.Key == k);
            items.Add(new(k, inp.Name, inp.Required, inp.Measured, inp.Measured - inp.Required, lvl, OutputsOf(k).Where(lit.Contains).ToList()));
        }
        var top = items.Count == 0 ? OverLevel.None : items.Max(x => x.Level);
        bool esc = top > _reported; _reported = top;
        return new(top, items, esc);
    }
}
