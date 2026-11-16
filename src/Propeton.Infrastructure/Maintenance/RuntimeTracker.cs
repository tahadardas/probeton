using Propeton.Domain;
using Propeton.Infrastructure.Database;

namespace Propeton.Infrastructure.Maintenance;

/// <summary>
/// Counts how long each tracked machine's PLC output bit was on (read-only, from the same lit-output set the plant picture uses).
/// Approximate by design: only while this program is running and the PLC link is fresh, sampled at the poll rate; long gaps are not counted.
/// </summary>
public sealed class RuntimeTracker
{
    private readonly SqlitePlantStore _store; private readonly Dictionary<int, string[]> _bits = new(); private readonly Dictionary<int, double> _pending = new();
    private DateTime? _last; private DateTime _flushed = DateTime.UtcNow; public const double MaxGapSeconds = 10;

    public RuntimeTracker(SqlitePlantStore store) { _store = store; Reload(); }

    public void Reload()
    {
        _bits.Clear();
        foreach (var e in _store.ListEquipment()) if (e.RuntimeBits.Count > 0) _bits[e.Id] = e.RuntimeBits.ToArray();
    }

    /// <summary>Call from the polling tick. <paramref name="lit"/> = PLC output names currently on (null/not connected = nothing is counted).</summary>
    public void Tick(IReadOnlySet<string>? lit, bool connected, DateTime nowUtc)
    {
        var prev = _last; _last = nowUtc;
        if (prev is null || !connected || lit is null) return;
        double dt = (nowUtc - prev.Value).TotalSeconds;
        if (dt <= 0 || dt > MaxGapSeconds) return;
        foreach (var (id, bits) in _bits)
            if (bits.Any(b => lit.Contains(b))) _pending[id] = _pending.GetValueOrDefault(id) + dt;
        if ((nowUtc - _flushed).TotalSeconds >= 60) Flush(nowUtc);
    }

    public void Flush() => Flush(DateTime.UtcNow);
    private void Flush(DateTime now)
    {
        _flushed = now; if (_pending.Count == 0) return;
        try { _store.AddRuntimeSeconds(new Dictionary<int, double>(_pending)); _pending.Clear(); } catch { /* keep the seconds and retry on the next flush */ }
    }
}
