using Propeton.Domain;

namespace Propeton.Infrastructure.Plc;

/// <summary>
/// Watches the live weights while a run is in progress. A "run" is one START of the PLC; with the multi-cycle mode (D31 = N) one run makes N batches
/// back-to-back without a reset between them.
/// Single-cycle run: keeps the PEAK of every weighing word (the ladder clears AG*IST.. after the reset request, MAIN#47) and produces ONE record.
/// Multi-cycle run: the ladder adds every finalised item to its run total (AG*TOP/CM*TOP/SU*TOP/KT*TOP, DINT). Each rise of a total is one cycle's weight
/// of that item, so the run is split into N per-cycle records (same shape as before: one record per batch, reports and forecasts are unchanged).
/// A record set is produced once, when the run reports done (Discharged/Ended/Completed). Interrupted runs are produced as INCOMPLETE
/// (multi-cycle ones as INCOMPLETE_MULTI: they are kept for the books but never offered for re-feeding as one pass).
/// </summary>
public sealed class ConsumptionRecorder
{
    private readonly Dictionary<string, int> _peak = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, long> _topNow = new(StringComparer.OrdinalIgnoreCase), _topBase = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<long>> _topDeltas = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<DateTimeOffset> _cycleMarks = new();
    private int _lastMx;
    private bool _active, _armed = true; private DateTimeOffset _start; private BatchContext? _ctx;
    public bool Active => _active;
    /// <summary>When the running batch/run was first seen started (null when idle).</summary>
    public DateTimeOffset? StartedAt => _active ? _start : null;
    /// <summary>Per-scale word→kg gains; when null the legacy integer divisor is used.</summary>
    public WeightScale? Scale { get; set; }

    /// <summary>Cycles of the run being tracked (1 for a normal batch).</summary>
    public int Cycles => Math.Max(1, _ctx?.Cycles ?? 1);

    public ConsumptionRecord? Observe(BatchState state, IReadOnlyDictionary<string, TagValue> live, DateTimeOffset now, Func<BatchContext?> context, int divisor)
        => ObserveRun(state, live, now, context, divisor).FirstOrDefault();

    public IReadOnlyList<ConsumptionRecord> ObserveRun(BatchState state, IReadOnlyDictionary<string, TagValue> live, DateTimeOffset now, Func<BatchContext?> context, int divisor)
    {
        if (state == BatchState.Idle) { _armed = true; return _active ? Finish(now, "INCOMPLETE", divisor) : None; }
        if (!_active && _armed && state is BatchState.Started or BatchState.Running or BatchState.Waiting)
        {
            _active = true; _start = now; _peak.Clear(); _ctx = context();
            _topNow.Clear(); _topBase.Clear(); _topDeltas.Clear(); _cycleMarks.Clear(); _lastMx = 0;
        }
        if (!_active) return None;
        foreach (var n in StageMap.AllWeightTags)
            if (live.TryGetValue(n, out var v) && v.Quality == SignalQuality.Fresh)
            { int w = (short)(ushort)v.Value; if (!_peak.TryGetValue(n, out var p) || w > p) _peak[n] = w; }
        if (Cycles > 1) TrackCycles(live, now);
        if (state is BatchState.Discharged or BatchState.Ended or BatchState.Completed) { _armed = false; return Finish(now, "COMPLETE", divisor); }
        return None;
    }

    private static readonly IReadOnlyList<ConsumptionRecord> None = Array.Empty<ConsumptionRecord>();

    private void TrackCycles(IReadOnlyDictionary<string, TagValue> live, DateTimeOffset now)
    {
        foreach (var n in StageMap.AllTopTags)
        {
            if (!live.TryGetValue(n, out var v) || v.Quality != SignalQuality.Fresh) continue;
            long cur = v.Value;
            if (!_topNow.TryGetValue(n, out var prev)) { _topBase[n] = cur; _topNow[n] = cur; continue; }
            if (cur > prev) { if (!_topDeltas.TryGetValue(n, out var l)) _topDeltas[n] = l = new(); l.Add(cur - prev); }
            _topNow[n] = cur;
        }
        if (live.TryGetValue(StageMap.CycleTag, out var m) && m.Quality == SignalQuality.Fresh)
        {
            int mx = (int)m.Value;
            if (_lastMx == 0 && mx > 0) _lastMx = mx;
            else if (mx > _lastMx && mx <= Cycles + 1) { for (int i = _lastMx; i < mx; i++) _cycleMarks.Add(now); _lastMx = mx; }
        }
    }

    /// <summary>Link closed/lost while a batch was being tracked.</summary>
    public ConsumptionRecord? Abort(DateTimeOffset now, int divisor) => AbortRun(now, divisor).FirstOrDefault();
    public IReadOnlyList<ConsumptionRecord> AbortRun(DateTimeOffset now, int divisor) => _active ? Finish(now, "INCOMPLETE", divisor) : None;

    /// <summary>Snapshot of the run being tracked (status INCOMPLETE) without ending it; used for crash-safe checkpoints. A multi-cycle run is one combined record.</summary>
    public ConsumptionRecord? Checkpoint(DateTimeOffset now, int divisor)
    {
        if (!_active) return null;
        if (Cycles == 1) return Build(now, "INCOMPLETE", divisor);
        var list = BuildCycles(now, "INCOMPLETE", divisor);
        return list.Count == 0 ? null : Combine(list, "INCOMPLETE_MULTI");
    }

    /// <summary>One record that sums the given per-cycle records (used for checkpoints and the single run summary shown to the operator).</summary>
    public static ConsumptionRecord Combine(IReadOnlyList<ConsumptionRecord> list, string? status = null)
    {
        var first = list[0]; var items = new List<ConsumptionItem>();
        foreach (var g in list.SelectMany(r => r.Items).GroupBy(i => (i.Group, i.Material)))
            items.Add(new ConsumptionItem(g.Key.Group, g.Key.Material, g.Any(x => x.TargetKg is not null) ? g.Sum(x => x.TargetKg ?? 0) : null, g.Sum(x => x.ActualKg)));
        return first with { EndedUtc = list.Max(r => r.EndedUtc), VolumeM3 = list.Sum(r => r.VolumeM3), Status = status ?? (list.All(r => r.Status.StartsWith("COMPLETE", StringComparison.Ordinal)) ? "COMPLETE" : list[^1].Status), Items = items };
    }

    private IReadOnlyList<ConsumptionRecord> Finish(DateTimeOffset now, string status, int divisor)
    {
        _active = false;
        var recs = Cycles == 1 ? (Build(now, status, divisor) is { } r ? new[] { r } : None) : BuildCycles(now, status, divisor);
        _ctx = null; return recs;
    }

    private int _div = 1;
    private decimal KgOf(string tag, decimal raw) => Scale is { } sc ? sc.ToKg(WeightScale.KindOf(tag), Math.Max(0, raw)) : Math.Max(0, raw) / _div;

    private ConsumptionRecord? Build(DateTimeOffset now, string status, int divisor)
    {
        int d = Math.Max(1, divisor);
        decimal K(string n) => _peak.TryGetValue(n, out var p) ? (Scale is { } sc ? sc.ToKg(WeightScale.KindOf(n), Math.Max(0, p)) : Math.Max(0, p) / (decimal)d) : 0;
        if (_peak.Values.All(p => p <= 0) && _ctx is null) return null;
        return Make(_start, now, _ctx?.BatchNo ?? 0, status, K, 1, d);
    }

    private ConsumptionRecord Make(DateTimeOffset start, DateTimeOffset end, int batchNo, string status, Func<string, decimal> K, int mult, int d)
    {
        var items = new List<ConsumptionItem>(); var c = _ctx;
        for (int i = 0; i < StageMap.AggWeights.Length; i++)
        { decimal? t = c?.AggTarget is { } a && i < a.Length ? a[i] * mult : null; decimal act = K(StageMap.AggWeights[i]); if (act > 0 || (t ?? 0) > 0) items.Add(new("AGG", "ركام " + (i + 1), t, act)); }
        for (int i = 0; i < StageMap.CemWeights.Length; i++)
        { decimal? t = c?.CemTarget is { } a && i < a.Length ? a[i] * mult : null; decimal act = K(StageMap.CemWeights[i]); if (act > 0 || (t ?? 0) > 0) items.Add(new("CEM", "سمنت " + (i + 1), t, act)); }
        items.Add(new("WAT", "ماء", c?.WaterTarget * mult, StageMap.WatWeights.Sum(K)));
        items.Add(new("ADD", "مضاف", c?.AdditiveTarget * mult, StageMap.AddWeights.Sum(K)));
        return new ConsumptionRecord(0, c?.LiveBatchId, batchNo, start, end, c is null ? status + "_PANEL" : status, c?.Recipe ?? "", (c?.VolumeM3 ?? 0) * mult,
            c?.Customer ?? "", c?.Site ?? "", c?.Truck ?? "", c?.Driver ?? "", c?.OrderNo ?? "", d, items);
    }

    /// <summary>Weight (kg) of one item in cycle <paramref name="i"/> of the run.</summary>
    private decimal CycleKg(string outTag, string topTag, int i, int cycles, bool complete)
    {
        if (_topNow.ContainsKey(topTag))
        {
            var deltas = _topDeltas.TryGetValue(topTag, out var l) ? l : new List<long>();
            if (deltas.Count == cycles || !complete) return i < deltas.Count ? KgOf(topTag, deltas[i]) : 0;   // exact: k-th rise of the total = cycle k
            decimal total = _topNow[topTag] - _topBase[topTag];                                                 // missed/duplicate rise: share the exact total equally
            return KgOf(topTag, total / cycles);
        }
        // run totals were never readable: fall back to the biggest single weight seen (approximation, only for a finished run)
        return complete && _peak.TryGetValue(outTag, out var p) ? KgOf(outTag, p) : (i == 0 && _peak.TryGetValue(outTag, out var p0) ? KgOf(outTag, p0) : 0);
    }

    private IReadOnlyList<ConsumptionRecord> BuildCycles(DateTimeOffset now, string status, int divisor)
    {
        int cycles = Cycles, d = Math.Max(1, divisor); _div = d; bool complete = status == "COMPLETE";
        if (!complete && _peak.Values.All(p => p <= 0) && _topNow.Values.All(v => v <= 0) && _ctx is null) return None;
        var tops = StageMap.AggWeights.Zip(StageMap.AggTops).Concat(StageMap.CemWeights.Zip(StageMap.CemTops)).Concat(StageMap.WatWeights.Zip(StageMap.WatTops)).Concat(StageMap.AddWeights.Zip(StageMap.AddTops))
            .ToDictionary(x => x.First, x => x.Second, StringComparer.OrdinalIgnoreCase);
        var res = new List<ConsumptionRecord>();
        for (int i = 0; i < cycles; i++)
        {
            int ii = i;
            decimal K(string outTag) => CycleKg(outTag, tops[outTag], ii, cycles, complete);
            var s = i == 0 ? _start : i - 1 < _cycleMarks.Count ? _cycleMarks[i - 1] : _start + (now - _start) * i / cycles;
            var e = i == cycles - 1 ? now : i < _cycleMarks.Count ? _cycleMarks[i] : _start + (now - _start) * (i + 1) / cycles;
            if (e < s) e = s;
            var rec = Make(s, e, (_ctx?.BatchNo ?? 0) + i, complete ? "COMPLETE" : "INCOMPLETE_MULTI", K, 1, d);
            if (!complete && rec.Items.All(x => x.ActualKg <= 0)) continue;   // cycle never started
            res.Add(rec);
        }
        return res;
    }
}
