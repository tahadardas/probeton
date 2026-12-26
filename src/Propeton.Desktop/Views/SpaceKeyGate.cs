namespace Propeton.Desktop.Views;

/// <summary>The space bar as an emergency hold/resume switch: one press is one action. A held-down key or a second press within a second is ignored.</summary>
public sealed class SpaceKeyGate
{
    private DateTime _last = DateTime.MinValue;
    public bool Accept(bool isRepeat, DateTime now)
    {
        if (isRepeat || now - _last < TimeSpan.FromSeconds(1)) return false;
        _last = now; return true;
    }
}
