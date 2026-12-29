using Propeton.Domain;

namespace Propeton.Infrastructure.Plc;

public sealed record StartAbort(DateTimeOffset At, double SecondsAfterStart, IReadOnlyList<IReadOnlyDictionary<string, long>> Samples);

/// <summary>
/// Keeps what the PLC showed in the first seconds of a start. If the PLC goes back to idle by itself (the program sent no reset),
/// the samples say what asked for it. Only remembers; it never talks to the PLC.
/// </summary>
public sealed class StartAbortRecorder
{
    public static readonly TimeSpan Window = TimeSpan.FromSeconds(30);
    private readonly List<IReadOnlyDictionary<string, long>> _samples = new();
    private DateTimeOffset? _since; private bool _idleSeen;
    public bool Watching => _since is not null;

    public void Sample(DateTimeOffset now, IReadOnlyDictionary<string, long> values)
    {
        if (_since is not { } t0) return;
        _samples.Add(new Dictionary<string, long>(values) { ["ms"] = (long)(now - t0).TotalMilliseconds });
    }

    public StartAbort? State(BatchState state, DateTimeOffset now)
    {
        if (state == BatchState.UnknownUntilReconciled) return null;   // a lost reply says nothing about the plant
        if (_since is { } t0)
        {
            if (state == BatchState.Idle)
            {
                var abort = new StartAbort(now, Math.Round((now - t0).TotalSeconds, 1), _samples.ToArray());
                Stop(); _idleSeen = true; return abort;
            }
            if (now - t0 > Window) Stop();
        }
        else if (_idleSeen && state is BatchState.StartRequested or BatchState.Started or BatchState.Running) { _since = now; _samples.Clear(); }
        _idleSeen = state == BatchState.Idle;
        return null;
    }

    /// <summary>The program is resetting the PLC itself: going idle now is expected.</summary>
    public void ProgramReset() => Stop();
    private void Stop() { _since = null; _samples.Clear(); }
}
