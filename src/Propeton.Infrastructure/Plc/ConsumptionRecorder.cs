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
    private DateTimeOffset _seenAt; private bool _blind;   // the weights were not read for a long stretch of this run
    // the same per material the recipe asks for: one scale may go unread while the others answer
    private readonly Dictionary<string, DateTimeOffset> _materialSeen = new(); private readonly HashSet<string> _blindMaterials = new();
    private bool _lost;   // a material of a multi-cycle run whose run total was never read: its split per batch is unknown
    // Run totals as they stood just before START (normally zero: the ladder clears them when a run ends), and which totals have risen since we began reading.
    private readonly Dictionary<string, long> _prime = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _confirmed = new(StringComparer.OrdinalIgnoreCase);
    private bool _active, _armed = true; private DateTimeOffset _start; private BatchContext? _ctx;
    public bool Active => _active;
    /// <summary>The operator says the run was emptied although the PLC never ended it: the reset that follows records it as complete.</summary>
    public bool OperatorConfirmed { get; set; }
    private readonly Dictionary<int, decimal> _over = new();   // cycle of the run (1-based) -> kg that fell in after its weighing
    public void NoteExcess(int cycle, decimal kg) { if (_active && cycle > 0 && kg > 0) _over[cycle] = Math.Max(kg, _over.GetValueOrDefault(cycle)); }
    /// <summary>When the running batch/run was first seen started (null when idle).</summary>
    public DateTimeOffset? StartedAt => _active ? _start : null;
    /// <summary>Per-scale word→kg gains; when null the legacy integer divisor is used.</summary>
    public WeightScale? Scale { get; set; }

    /// <summary>What a run total stands at for this run: without what was on it before START, and never less than already counted.</summary>
    public long RunTotal(string topTag, long current)
    {
        if (!_active) return Math.Max(0, current);
        if (_topNow.TryGetValue(topTag, out var seen) && current < seen && _confirmed.Contains(topTag)) current = seen;
        long start = _topBase.TryGetValue(topTag, out var b) ? b : _prime.GetValueOrDefault(topTag);
        return Math.Max(0, current >= start ? current - start : current);
    }
    /// <summary>Cycles of the run being tracked (1 for a normal batch).</summary>
    public int Cycles => Math.Max(1, _ctx?.Cycles ?? 1);

    public ConsumptionRecord? Observe(BatchState state, IReadOnlyDictionary<string, TagValue> live, DateTimeOffset now, Func<BatchContext?> context, int divisor)
        => ObserveRun(state, live, now, context, divisor).FirstOrDefault();

    public IReadOnlyList<ConsumptionRecord> ObserveRun(BatchState state, IReadOnlyDictionary<string, TagValue> live, DateTimeOffset now, Func<BatchContext?> context, int divisor)
    {
        if (state == BatchState.Idle) { _armed = true; return _active ? Finish(now, OperatorConfirmed ? "COMPLETE" : "INCOMPLETE", divisor) : None; }
        if (!_active && _armed && state is BatchState.Started or BatchState.Running or BatchState.Waiting)
        {
            _active = true; _start = now; _peak.Clear(); _ctx = context(); _redirects.Clear();
            _topNow.Clear(); _topBase.Clear(); _topDeltas.Clear(); _cycleMarks.Clear(); _lastMx = 0; _confirmed.Clear(); OperatorConfirmed = false; _over.Clear(); _blind = false; _seenAt = now; _materialSeen.Clear(); _blindMaterials.Clear(); _lost = false; _runKey = Guid.NewGuid().ToString("N");
        }
        if (!_active) return None;
        if (StageMap.AllWeightTags.Concat(StageMap.AllTopTags).Any(n => live.TryGetValue(n, out var seen) && seen.Quality == SignalQuality.Fresh)) { NoteBlind(now); _seenAt = now; }
        foreach (var m in Required())
            if (m.Tags.All(n => live.TryGetValue(n, out var x) && x.Quality == SignalQuality.Fresh)) { NoteUnread(m.Key, now); _materialSeen[m.Key] = now; }
        foreach (var n in StageMap.AllWeightTags)
            if (live.TryGetValue(n, out var v) && v.Quality == SignalQuality.Fresh)
            { int w = (short)(ushort)v.Value; if (!_peak.TryGetValue(n, out var p) || w > p) _peak[n] = w; }
        if (Cycles > 1) TrackCycles(live, now);
        if (state is BatchState.Discharged or BatchState.Ended or BatchState.Completed) { _armed = false; return Finish(now, "COMPLETE", divisor); }
        return None;
    }

    public const string Unwatched = "COMPLETE_UNWATCHED";
    private string? _runKey;

    /// <summary>Materials the recipe asks for: the words that show them (run totals for several cycles, else finished weights), the planned kg of the
    /// run and the record items that hold them. The cement silos are one material: a silo change moves it between words.</summary>
    private IEnumerable<(string Key, string[] Tags, decimal Planned, Func<ConsumptionItem, bool> Item)> Required()
    {
        if (_ctx is not { } c) yield break;
        bool multi = Cycles > 1; var agg = multi ? StageMap.AggTops : StageMap.AggWeights;
        for (int i = 0; i < agg.Length; i++)
            if (c.AggTarget is { } a && i < a.Length && a[i] > 0)
            { var name = "ركام " + (i + 1); yield return ("AGG" + i, new[] { agg[i] }, a[i] * Cycles, x => x.Material == name); }
        if (c.CemTarget?.Sum() is > 0 and var cem)
        {   // another silo answering says nothing about the one in use (recipe silos and those switched to)
            var tags = multi ? StageMap.CemTops : StageMap.CemWeights;
            for (int i = 0; i < tags.Length; i++)
                if ((c.CemTarget is { } t && i < t.Length && t[i] > 0) || _redirects.Any(r => r.Silo == i + 1))
                    yield return ("CEM" + i, new[] { tags[i] }, cem * Cycles, x => x.Group == "CEM");
        }
        if (c.AdditiveTarget is > 0 and var add) yield return ("ADD", multi ? StageMap.AddTops : StageMap.AddWeights, add * Cycles, x => x.Group == "ADD");
        if (c.WaterTarget is > 0 and var water) yield return ("WAT", multi ? StageMap.WatTops : StageMap.WatWeights, water * Cycles, x => x.Group == "WAT");
    }
    private void NoteUnread(string key, DateTimeOffset now) { if (now - _materialSeen.GetValueOrDefault(key, _start) > TimeSpan.FromSeconds(30)) _blindMaterials.Add(key); }
    private void NoteBlind(DateTimeOffset now) { if (now - _seenAt > TimeSpan.FromSeconds(30)) _blind = true; }

    /// <summary>A run the PLC finished while the program was not reading, whose weights add up to clearly less than the recipe: the PLC clears
    /// its totals at the end of a run, so what was weighed meanwhile is gone. The batches were made; their weights are not to be believed.</summary>
    private IReadOnlyList<ConsumptionRecord> MarkUnwatched(IReadOnlyList<ConsumptionRecord> recs)
    {
        if (_ctx is not { } c) return recs;
        decimal planned = ((c.AggTarget?.Sum() ?? 0) + (c.CemTarget?.Sum() ?? 0) + (c.WaterTarget ?? 0)) * Cycles;
        decimal seen = recs.Sum(r => r.Items.Where(i => i.Group is "AGG" or "CEM" or "WAT").Sum(i => i.ActualKg));
        bool shortRun = _blind && planned > 0 && seen < planned * 0.9m;
        bool shortMaterial = Required().Any(m => _blindMaterials.Contains(m.Key) && recs.Sum(r => r.Items.Where(m.Item).Sum(i => i.ActualKg)) < m.Planned * 0.9m);
        if (!shortRun && !shortMaterial && !_lost) return recs;
        return recs.Select(r => r.Status.StartsWith("COMPLETE", StringComparison.Ordinal) && !r.Status.EndsWith("_PANEL", StringComparison.Ordinal) ? r with { Status = Unwatched } : r).ToList();
    }

    private static readonly IReadOnlyList<ConsumptionRecord> None = Array.Empty<ConsumptionRecord>();

    private void TrackCycles(IReadOnlyDictionary<string, TagValue> live, DateTimeOffset now)
    {
        foreach (var n in StageMap.AllTopTags)
        {
            if (!live.TryGetValue(n, out var v) || v.Quality != SignalQuality.Fresh) continue;
            long cur = v.Value;
            // The base is what the total was BEFORE the start, never our first reading: a batch weighed before that reading must be counted.
            bool first = !_topNow.TryGetValue(n, out var prev);
            if (first) { prev = _prime.GetValueOrDefault(n); _topBase[n] = prev; }
            if (cur < prev)
            {
                if (_confirmed.Contains(n)) continue;          // cleared after real weighings: keep what was counted
                _topDeltas.Remove(n); _topBase[n] = 0; prev = 0;   // a left-over total was cleared: count from zero
            }
            if (cur > prev) { if (!_topDeltas.TryGetValue(n, out var l)) _topDeltas[n] = l = new(); l.Add(cur - prev); if (!first) _confirmed.Add(n); }
            _topNow[n] = cur;
        }
        if (live.TryGetValue(StageMap.CycleTag, out var m) && m.Quality == SignalQuality.Fresh)
        {
            int mx = (int)m.Value;
            if (_lastMx == 0 && mx > 0) _lastMx = mx;
            else if (mx > _lastMx && mx <= Cycles + 1) { for (int i = _lastMx; i < mx; i++) _cycleMarks.Add(now); _lastMx = mx; }
        }
    }

    /// <summary>True while no scale of the tracked run has shown any finished weight.</summary>
    public bool NothingWeighed => !_active || _peak.Values.All(p => p <= 0);
    /// <summary>Drops a run in which nothing was weighed (a start that never began).</summary>
    public void Discard() { if (NothingWeighed) { _active = false; _ctx = null; _prime.Clear(); } }

    /// <summary>Call just before START with the run totals read then.</summary>
    public void Prime(IReadOnlyDictionary<string, long> totals) { _prime.Clear(); foreach (var p in totals) _prime[p.Key] = p.Value; }

    /// <summary>Link closed/lost while a batch was being tracked.</summary>
    public ConsumptionRecord? Abort(DateTimeOffset now, int divisor) => AbortRun(now, divisor).FirstOrDefault();
    public IReadOnlyList<ConsumptionRecord> AbortRun(DateTimeOffset now, int divisor) => _active ? Finish(now, "INCOMPLETE", divisor) : None;

    /// <summary>Snapshot of the run being tracked (status INCOMPLETE) without ending it; used for crash-safe checkpoints. A multi-cycle run is one combined record.</summary>
    public ConsumptionRecord? Checkpoint(DateTimeOffset now, int divisor)
    {
        if (!_active) return null;
        // a crash record must say the same about the silos as the finished one would
        if (Cycles == 1) return Build(now, "INCOMPLETE", divisor) is { } one && _redirects.Count > 0 ? BookRedirects(one, 0) : Build(now, "INCOMPLETE", divisor);
        var list = BuildCycles(now, "INCOMPLETE", divisor);
        if (_redirects.Count > 0) list = list.Select((x, i) => BookRedirects(x, i)).ToArray();
        return list.Count == 0 ? null : Combine(list, "INCOMPLETE_MULTI");
    }

    /// <summary>One record that sums the given per-cycle records (used for checkpoints and the single run summary shown to the operator).</summary>
    public static ConsumptionRecord Combine(IReadOnlyList<ConsumptionRecord> list, string? status = null)
    {
        var first = list[0]; var items = new List<ConsumptionItem>();
        foreach (var g in list.SelectMany(r => r.Items).GroupBy(i => (i.Group, i.Material)))
            items.Add(new ConsumptionItem(g.Key.Group, g.Key.Material, g.Any(x => x.TargetKg is not null) ? g.Sum(x => x.TargetKg ?? 0) : null, g.Sum(x => x.ActualKg)));
        return first with { EndedUtc = list.Max(r => r.EndedUtc), VolumeM3 = list.Sum(r => r.VolumeM3), Status = status ?? (list.All(r => r.Status.StartsWith("COMPLETE", StringComparison.Ordinal)) ? list.Any(r => r.Status == Unwatched) ? Unwatched : list.Any(r => r.Status == "COMPLETE_ESTIMATED") ? "COMPLETE_ESTIMATED" : "COMPLETE" : list[^1].Status), Items = items };
    }

    /// <summary>Everything needed to go on tracking a run after the program restarts.</summary>
    public sealed record Saved(DateTimeOffset Start, BatchContext? Context, Dictionary<string, int> Peak, Dictionary<string, long> TopNow, Dictionary<string, long> TopBase,
        Dictionary<string, List<long>> TopDeltas, List<DateTimeOffset> CycleMarks, int LastMx, List<int[]> Redirects, Dictionary<int, decimal>? Over = null, List<string>? Blind = null,
        DateTimeOffset? SeenAt = null, Dictionary<string, DateTimeOffset>? MaterialSeen = null, List<string>? Confirmed = null, bool WatchLost = false, bool Lost = false, Dictionary<string, long>? Prime = null, string? RunKey = null);   // Over: null in files written by older versions
    public Saved? Export() => !_active ? null : new(_start, _ctx, new(_peak), new(_topNow), new(_topBase), _topDeltas.ToDictionary(x => x.Key, x => x.Value.ToList()), _cycleMarks.ToList(), _lastMx,
        _redirects.Select(x => new[] { x.Silo, x.Raw, x.Cycle }).ToList(), new(_over), _blindMaterials.ToList(),
        _seenAt, new(_materialSeen), _confirmed.ToList(), _blind, _lost, new(_prime), _runKey);
    public void Import(Saved s)
    {
        _active = true; _armed = true; _start = s.Start; _ctx = s.Context; _lastMx = s.LastMx;
        _peak.Clear(); foreach (var p in s.Peak) _peak[p.Key] = p.Value;
        _topNow.Clear(); foreach (var p in s.TopNow) _topNow[p.Key] = p.Value;
        _topBase.Clear(); foreach (var p in s.TopBase) _topBase[p.Key] = p.Value;
        _topDeltas.Clear(); foreach (var p in s.TopDeltas) _topDeltas[p.Key] = p.Value.ToList();
        _cycleMarks.Clear(); _cycleMarks.AddRange(s.CycleMarks);
        // files of older versions have no list: a rise seen is then taken as confirmed, as before
        _confirmed.Clear(); foreach (var k in s.Confirmed ?? _topDeltas.Keys.ToList()) _confirmed.Add(k);
        // the totals read before START: a material not yet weighed must still not count the run before
        _prime.Clear(); foreach (var p in s.Prime ?? new()) _prime[p.Key] = p.Value;
        _runKey = s.RunKey; OperatorConfirmed = false;   // nothing that allows an action comes back from a file
        // the time the program was closed counts as not watched: the last reading is the one from before
        _seenAt = s.SeenAt ?? s.Start; _blind = s.WatchLost; _lost = s.Lost;
        _materialSeen.Clear(); foreach (var p in s.MaterialSeen ?? new()) _materialSeen[p.Key] = p.Value;
        _redirects.Clear(); _redirects.AddRange(s.Redirects.Select(x => (x[0], x[1], x[2])));
        _over.Clear(); foreach (var p in s.Over ?? new()) _over[p.Key] = p.Value;
        _blindMaterials.Clear(); _blindMaterials.UnionWith(s.Blind ?? new());
    }

    // «Change silo» during a run: which screw actually delivered the cement. KgBefore = weight in the cement scale when the screw changed.
    private readonly List<(int Silo, int Raw, int Cycle)> _redirects = new();

    /// <summary>Call after the PLC accepted a silo change. <paramref name="rawNet"/> is the cement scale (gross - tare) read at that moment.
    /// Returns false when no run is tracked.</summary>
    public bool Redirect(int silo, int rawNet)
    {
        if (!_active) return false;
        _redirects.Add((silo, Math.Max(0, rawNet), RedirectCycle()));
        return true;
    }
    /// <summary>The PLC accepted a silo change but the weight at that moment was not read: the total stays true, its split between the silos
    /// is unknown and is not made up.</summary>
    public bool RedirectUnknown(int silo)
    {
        if (!_active) return false;
        _redirects.Add((silo, -1, RedirectCycle()));
        return true;
    }
    private int RedirectCycle() => Cycles > 1 ? Math.Clamp(_lastMx - 1, 0, Cycles - 1) : 0;

    private decimal Kg(int raw, int divisor) => Scale is { } sc ? sc.ToKg(WeightScale.KindOf(StageMap.CemWeights[0]), raw) : raw / (decimal)Math.Max(1, divisor);

    private ConsumptionRecord BookRedirects(ConsumptionRecord rec, int cycle)
    {
        var cem = rec.Items.Where(x => x.Group == "CEM").ToList();
        decimal total = cem.Sum(x => x.ActualKg);
        var main = cem.OrderByDescending(x => x.TargetKg ?? 0).ThenByDescending(x => x.ActualKg).FirstOrDefault();
        if (main is null || total <= 0) return rec;
        var kg = new Dictionary<string, decimal>(); string source = main.Material; decimal done = 0; bool mixed = false;
        foreach (var s in _redirects)
        {
            if (s.Cycle > cycle) break;
            if (s.Cycle == cycle)
            {
                if (s.Raw < 0) mixed = true;   // from here to the next weight that was read, which silo is unknown
                else
                {
                    decimal part = Math.Clamp(Kg(s.Raw, rec.WeightDivisor) - done, 0, total - done);
                    var into = mixed ? ConsumptionItem.UnallocatedCement : source;
                    kg[into] = kg.GetValueOrDefault(into) + part; done += part; mixed = false;
                }
            }
            source = "سمنت " + s.Silo;
        }
        var last = mixed ? ConsumptionItem.UnallocatedCement : source;
        kg[last] = kg.GetValueOrDefault(last) + (total - done);
        var items = rec.Items.Select(x => x.Group == "CEM" ? x with { ActualKg = kg.GetValueOrDefault(x.Material) } : x).ToList();
        items.AddRange(kg.Where(p => p.Value > 0 && cem.All(x => x.Material != p.Key)).Select(p => new ConsumptionItem("CEM", p.Key, null, p.Value)));
        // The required weight follows the cement (reports, and the remainder of a stopped batch): each earlier silo owed what it delivered,
        // the one in use at the end owes the rest, so any excess or shortage shows on it.
        var used = kg.Where(p => p.Value > 0 || p.Key == main.Material).Select(p => p.Key).ToList();
        if (!kg.ContainsKey(ConsumptionItem.UnallocatedCement) && main.TargetKg is { } owed && used.Count > 1 && cem.Count(x => x.TargetKg > 0) == 1)
            for (int i = 0; i < used.Count; i++)
            {
                decimal share = i == used.Count - 1 ? owed : Math.Min(kg[used[i]], owed); owed -= share;
                int at = items.FindIndex(x => x.Group == "CEM" && x.Material == used[i]);
                items[at] = items[at] with { TargetKg = share };
            }
        return rec with { Items = items };
    }

    private IReadOnlyList<ConsumptionRecord> Finish(DateTimeOffset now, string status, int divisor)
    {
        NoteBlind(now); foreach (var m in Required().ToList()) NoteUnread(m.Key, now);
        _active = false;
        var recs = Cycles == 1 ? (Build(now, status, divisor) is { } r ? new[] { r } : None) : BuildCycles(now, status, divisor);
        if (_redirects.Count > 0) recs = recs.Select((x, i) => BookRedirects(x, i)).ToArray();
        if (_over.Count > 0) recs = recs.Select(x => _over.TryGetValue(x.BatchNo - (recs[0].BatchNo - 1), out var kg)
            ? x with { Items = x.Items.Append(new ConsumptionItem("AGG", ExcessItem, null, kg)).ToList() } : x).ToArray();
        recs = MarkUnwatched(recs);
        _ctx = null; _prime.Clear(); OperatorConfirmed = false; return recs;
    }

    public const string ExcessItem = "زيادة بعد الوزن";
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
            c?.Customer ?? "", c?.Site ?? "", c?.Truck ?? "", c?.Driver ?? "", c?.OrderNo ?? "", d, items) { RunKey = _runKey };
    }

    /// <summary>Weight (kg) of one item in cycle <paramref name="i"/> of the run.</summary>
    private decimal CycleKg(string outTag, string topTag, int i, int cycles, bool complete, int shareOver)
    {
        if (_topNow.ContainsKey(topTag))
        {
            if (shareOver > 0) return i < shareOver ? KgOf(topTag, (decimal)(_topNow[topTag] - _topBase[topTag]) / shareOver) : 0;
            var deltas = _topDeltas.TryGetValue(topTag, out var l) ? l : new List<long>();
            if (deltas.Count == cycles || !complete) return i < deltas.Count ? KgOf(topTag, deltas[i]) : 0;   // exact: k-th rise of the total = cycle k
            decimal total = _topNow[topTag] - _topBase[topTag];                                                 // missed/duplicate rise: share the exact total equally
            return KgOf(topTag, total / cycles);
        }
        // The run total was never read. The biggest single weight seen is one batch's, not every batch's: a finished run books nothing and says so.
        if (complete) { if (_peak.GetValueOrDefault(outTag) > 0) _lost = true; return 0; }
        return i == 0 && _peak.TryGetValue(outTag, out var p) ? KgOf(outTag, p) : 0;
    }

    /// <summary>A single rise of a run total that holds more than one and a half batches means the program did not watch every weighing:
    /// which batch got what is unknown. Returns the number of batches to share the exact totals between, or 0 when the rises can be trusted.</summary>
    private int UnwatchedShare(int cycles, bool complete)
    {
        if (_ctx is not { } c) return 0;
        var groups = new List<(string[] Tops, decimal Target)>();
        for (int i = 0; i < StageMap.AggTops.Length; i++) if (c.AggTarget is { } a && i < a.Length) groups.Add((new[] { StageMap.AggTops[i] }, a[i]));
        for (int i = 0; i < StageMap.CemTops.Length; i++) if (c.CemTarget is { } m && i < m.Length) groups.Add((new[] { StageMap.CemTops[i] }, m[i]));
        groups.Add((StageMap.WatTops, c.WaterTarget ?? 0));
        groups.RemoveAll(g => g.Target <= 0);
        bool merged = groups.Any(g => g.Tops.Any(t => _topDeltas.TryGetValue(t, out var l) && l.Count < cycles && l.Any(x => KgOf(t, x) > g.Target * 1.5m)));
        if (!merged) return 0;
        if (complete) return cycles;
        var batches = groups.Select(g => (int)Math.Round(g.Tops.Where(_topNow.ContainsKey).Sum(t => KgOf(t, _topNow[t] - _topBase[t])) / g.Target, MidpointRounding.AwayFromZero)).DefaultIfEmpty(1).Max();
        return Math.Clamp(batches, 1, cycles);
    }

    private IReadOnlyList<ConsumptionRecord> BuildCycles(DateTimeOffset now, string status, int divisor)
    {
        int cycles = Cycles, d = Math.Max(1, divisor); _div = d; bool complete = status == "COMPLETE";
        if (!complete && _peak.Values.All(p => p <= 0) && _topNow.Values.All(v => v <= 0) && _ctx is null) return None;
        var tops = StageMap.AggWeights.Zip(StageMap.AggTops).Concat(StageMap.CemWeights.Zip(StageMap.CemTops)).Concat(StageMap.WatWeights.Zip(StageMap.WatTops)).Concat(StageMap.AddWeights.Zip(StageMap.AddTops))
            .ToDictionary(x => x.First, x => x.Second, StringComparer.OrdinalIgnoreCase);
        var res = new List<ConsumptionRecord>();
        int shareOver = UnwatchedShare(cycles, complete);
        // A total that did not rise once per cycle is still exact for the run, but its split between the cycles is only an even share: say so.
        bool estimated = complete && (shareOver > 0 || _topNow.Any(t => t.Value > _topBase[t.Key] && (_topDeltas.TryGetValue(t.Key, out var rises) ? rises.Count : 0) != cycles));
        for (int i = 0; i < cycles; i++)
        {
            int ii = i;
            decimal K(string outTag) => CycleKg(outTag, tops[outTag], ii, cycles, complete, shareOver);
            var s = i == 0 ? _start : i - 1 < _cycleMarks.Count ? _cycleMarks[i - 1] : _start + (now - _start) * i / cycles;
            var e = i == cycles - 1 ? now : i < _cycleMarks.Count ? _cycleMarks[i] : _start + (now - _start) * (i + 1) / cycles;
            if (e < s) e = s;
            var rec = Make(s, e, (_ctx?.BatchNo ?? 0) + i, complete ? estimated ? "COMPLETE_ESTIMATED" : "COMPLETE" : "INCOMPLETE_MULTI", K, 1, d);
            if (!complete && rec.Items.All(x => x.ActualKg <= 0)) continue;   // cycle never started
            res.Add(rec);
        }
        return res;
    }
}
