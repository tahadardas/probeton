namespace Propeton.Domain;

public enum CounterState { Unknown, Running, Stopped, Done }

/// <summary>Colour cue for a weight counter. Running = the value rose within the last <see cref="RunWindow"/>; Stopped = connected but not rising;
/// Done = the requested quantity has been reached; Unknown = no live link (never shown as running or stopped). Pure, time passed in.</summary>
public sealed class CounterActivityTracker
{
    public static readonly TimeSpan RunWindow = TimeSpan.FromSeconds(2.5);
    public const decimal Epsilon = 0.05m;
    private readonly Dictionary<int, (decimal Value, DateTimeOffset LastRise)> _s = new();

    public CounterState Update(int id, decimal value, DateTimeOffset now, bool connected, decimal required)
    {
        if (!connected) { _s.Remove(id); return CounterState.Unknown; }
        if (!_s.TryGetValue(id, out var st)) { st = (value, DateTimeOffset.MinValue); }
        else if (value > st.Value + Epsilon) st = (value, now);
        else st = (value, st.LastRise);
        _s[id] = st;
        if (required > 0 && value >= required - Math.Max(1m, required * 0.005m) && now - st.LastRise > RunWindow) return CounterState.Done;
        return now - st.LastRise <= RunWindow ? CounterState.Running : CounterState.Stopped;
    }
}
