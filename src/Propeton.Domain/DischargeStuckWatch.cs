namespace Propeton.Domain;

/// <summary>What the ladder has confirmed so far at the end of a batch (MAIN#512/#524/#530/#540 discharge flags, #545 MURTSON, #582 MURTBIT).</summary>
public sealed record DischargeFlags(bool Aggregate, bool Cement, bool Water, bool Additive, bool Ended, bool Completed);

public enum StuckPart { Aggregate, Cement, Water, Additive, Mixer }

/// <summary>
/// The batch ends only when ALL four discharge flags are set (rung 541) and then the mixer discharge is confirmed (MURTBIT). This reports what is still
/// missing when nothing has changed for a while. Pure, time passed in, reports once per situation.
/// </summary>
public sealed class DischargeStuckWatch
{
    private DischargeFlags? _last; private DateTimeOffset _since; private bool _raised;

    public IReadOnlyList<StuckPart> Missing { get; private set; } = Array.Empty<StuckPart>();

    public void Observe(DischargeFlags f, DateTimeOffset now, TimeSpan partLimit, TimeSpan mixerLimit)
    {
        if (f != _last) { _last = f; _since = now; _raised = false; Missing = Array.Empty<StuckPart>(); return; }
        if (_raised) return;
        var done = new[] { f.Aggregate, f.Cement, f.Water, f.Additive };
        if (done.Any(x => x) && !done.All(x => x) && now - _since >= partLimit)
            Missing = Enumerable.Range(0, 4).Where(i => !done[i]).Select(i => (StuckPart)i).ToArray();
        else if (f.Ended && !f.Completed && now - _since >= mixerLimit) Missing = new[] { StuckPart.Mixer };
        else return;
        _raised = true;
    }

    public void Reset() { _last = null; _raised = false; Missing = Array.Empty<StuckPart>(); }
}
