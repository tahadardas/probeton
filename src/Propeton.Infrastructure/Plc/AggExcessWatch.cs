namespace Propeton.Infrastructure.Plc;

/// <summary>Two things the aggregate scale can show. <c>Uncounted</c>: material that fell in after the PLC had weighed every material of the cycle
/// (a gate that did not close). Not <c>Uncounted</c>: the scale as a whole passed what the batch asks for, seen while it is still weighing.
/// The ladder computes each weight and its correction once, when the material is finalised (MAIN _612M..), and takes the scale reading
/// of that moment as the next tare (AG1DARA): whatever arrives later is in no weight, no correction and no report.</summary>
public sealed record AggExcess(int Cycle, int Raw, bool Uncounted = true);

public sealed class AggExcessWatch
{
    private int _cycle = -1, _dara, _seen;
    private long[] _base = Array.Empty<long>();
    private bool _discharged, _reported, _totalReported;
    // The cycle's empty-scale tare and what the ladder aims to put on it, taken while nothing is finalised yet.
    private int? _tare, _tareSeen; private int _expected, _threshold, _over;
    /// <summary>The confirmed uncounted excess of the cycle being watched (raw scale units), or null.</summary>
    public AggExcess? Current { get; private set; }
    public void Reset() { _cycle = -1; Current = null; _tare = _tareSeen = null; _over = 0; }

    /// <summary>A scale reading alone (the fast poll). Compares the whole load with the whole request, so it needs no other word read at the same instant.</summary>
    public AggExcess? ObserveReading(int reading)
    {
        if (_cycle <= 0 || _tare is not { } tare || _expected <= 0 || _threshold <= 0) return null;
        int over = reading - tare - _expected;
        if (over < _threshold) { _over = 0; return null; }
        int confirmed = _over > 0 ? Math.Min(_over, over) : 0; _over = over;   // twice: a stone landing on the belt is not weight
        if (confirmed == 0 || _totalReported) return null;
        _totalReported = true; return new AggExcess(_cycle, confirmed, false);
    }

    /// <summary>A full status read. <paramref name="hata"/> = AG1HATA.. (what the ladder takes off each request). Returns the excess the first time a cycle's excess is confirmed. <paramref name="cycle"/> = AGR1PER, <paramref name="tops"/> = AG1TOP.., <paramref name="targets"/> = AG1IST..,
    /// <paramref name="dara"/> = AG1DARA, <paramref name="reading"/> = AGR1LCR, <paramref name="discharging"/> = the weigh belt is running (MBBAC).</summary>
    public AggExcess? Observe(int cycle, long[] tops, int[] targets, int dara, int reading, bool discharging, int threshold, int[] hata)
    {
        if (cycle != _cycle) { _cycle = cycle; _base = (long[])tops.Clone(); _discharged = false; _reported = false; _totalReported = false; Current = null; _seen = 0; _tare = _tareSeen = null; _over = 0; }
        _threshold = threshold;
        if (cycle > 0 && !tops.Where((t, k) => t > _base[k]).Any())
        {
            // twice the same: a tare read a moment after its first material would already hold that material
            if (_tareSeen == dara) { _tare = dara; _expected = targets.Select((t, k) => t > 0 ? Math.Max(0, t - hata[k]) : 0).Sum(); }
            _tareSeen = dara;
        }
        _discharged |= discharging;
        // Finalised = its run total rose during this cycle. Until every material with a target has, the reading above the tare is that material.
        bool done = cycle > 0 && targets.Any(t => t > 0) && !targets.Where((t, k) => t > 0 && tops[k] <= _base[k]).Any();
        var total = ObserveReading(reading);
        if (!done || _discharged || threshold <= 0) { _seen = 0; return total; }
        int over = reading - dara;
        // Twice with the same tare: a total read after the tare it belongs to would look like a whole material of excess.
        if (dara != _dara || over < threshold) { _dara = dara; _seen = over >= threshold ? over : 0; return total; }
        int confirmed = _seen > 0 ? Math.Min(_seen, over) : 0; _seen = over;
        if (confirmed == 0 || confirmed <= (Current?.Raw ?? 0)) return total;
        Current = new AggExcess(cycle, confirmed);
        if (_reported) return total;
        _reported = _totalReported = true; return Current;
    }
}
