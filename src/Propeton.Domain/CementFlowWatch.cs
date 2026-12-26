namespace Propeton.Domain;

/// <summary>A cement screw has been running for <paramref name="Seconds"/> without the cement scale rising: the silo is empty, bridged, or the weighing has a fault.</summary>
public sealed record CementStall(int Silo, int Seconds, decimal ScaleKg);

/// <summary>Pure, time passed in. Edge-triggered: reports once, re-arms when cement flows again, the screw changes or stops.</summary>
public sealed class CementFlowWatch
{
    private int _silo; private decimal _base; private DateTimeOffset _since; private bool _raised;
    public void Reset() { _silo = 0; _raised = false; }
    /// <summary>A screw is running and has been reported stuck; false again once the scale moves or the screw stops.</summary>
    public bool Stalled => _raised;

    /// <param name="screw">Silo whose screw output is ON now (1..4), 0 when none.</param>
    public CementStall? Observe(int screw, decimal scaleKg, DateTimeOffset now, TimeSpan limit, decimal minRiseKg)
    {
        if (screw == 0) { Reset(); return null; }
        if (screw != _silo || scaleKg >= _base + minRiseKg || scaleKg < _base - minRiseKg)
        {
            _silo = screw; _base = scaleKg; _since = now; _raised = false; return null;
        }
        if (_raised || now - _since < limit) return null;
        _raised = true;
        return new CementStall(screw, (int)(now - _since).TotalSeconds, scaleKg);
    }
}
