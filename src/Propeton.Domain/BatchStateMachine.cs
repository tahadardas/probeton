namespace Propeton.Domain;

/// <summary>
/// Observed batch states, derived from what the PLC ladder (PI150-04T MAIN, see artifacts/PI15004_LADDER_TRACE.md) does with the signals.
/// This is an OBSERVER: it never commands the PLC. Field behaviour is UNVERIFIED until SAT.
/// </summary>
public enum BatchState
{
    Idle,
    StartRequested,   // D576 (MURTBAS) = 1 seen
    Started,          // 59.01 MSTART
    Running,          // 59.02 MPLCBAS (set in the cement subroutine)
    Waiting,          // 59.03 MPLCBEK
    Discharged,       // 59.04 MURTBIT
    Ended,            // 59.00 MURTSON (MAIN#545: set with _494M after the last cycle's discharge)
    Completed,        // 59.00 MURTSON + 59.04 MURTBIT (MAIN#582: MURTBIT follows MURTSON once MMIX1RES is true)
    UnknownUntilReconciled
}

public sealed record BatchSignals(
    int StartRequestWord,   // MURTBAS D576
    int HoldWord,           // MURTBEK D577
    int ResetWord,          // MURTRES D578
    bool MStart,            // 59.01
    bool MPlcBas,           // 59.02
    bool MPlcBek,           // 59.03
    bool MUrtBit,           // 59.04
    bool MUrtSon,           // 59.00
    bool MUpdate,           // 59.05 five-second pulse requesting next batch data
    SignalQuality Quality);

public sealed record BatchTransition(DateTimeOffset AtUtc, BatchState From, BatchState To, string Reason);

public sealed class BatchStateMachine
{
    private bool _lastUpdate;
    public BatchState State { get; private set; } = BatchState.Idle;
    public int NextBatchRequests { get; private set; }
    public bool ReconciliationRequired => State == BatchState.UnknownUntilReconciled;
    public event Action<BatchTransition>? Transitioned;

    /// <summary>
    /// Feeds one observation. Anything that is not a fresh/simulated reading moves to UnknownUntilReconciled and never
    /// resumes or completes a batch on its own: only a <see cref="Reconcile"/> call against a fresh reading does (made by the monitor on the first Fresh reading, or by the operator).
    /// </summary>
    public void Observe(BatchSignals s, DateTimeOffset nowUtc)
    {
        if (s.Quality is SignalQuality.Stale or SignalQuality.Unverified)
        {
            Move(BatchState.UnknownUntilReconciled, nowUtc, "signal quality " + s.Quality);
            return;
        }
        if (State == BatchState.UnknownUntilReconciled) return; // needs Reconcile

        if (s.MUpdate && !_lastUpdate) NextBatchRequests++;
        _lastUpdate = s.MUpdate;

        BatchState target = Derive(s);
        if (target != State) Move(target, nowUtc, Describe(target));
    }

    /// <summary>Re-establish state from a fresh reading after a connection loss. Never infers completion. The monitor calls this automatically on the first Fresh reading after an outage (MonitorViewModel.RefreshAsync); what stops an automatic next batch after an outage is the INCOMPLETE consumption record (order.Interrupted), not this state.</summary>
    public void Reconcile(BatchSignals freshReading, DateTimeOffset nowUtc)
    {
        if (freshReading.Quality is SignalQuality.Stale or SignalQuality.Unverified)
            throw new InvalidOperationException("Cannot reconcile from a stale/unverified reading");
        _lastUpdate = freshReading.MUpdate;
        Move(Derive(freshReading), nowUtc, "reconciled from fresh PLC reading");
    }

    private BatchState Derive(BatchSignals s)
    {
        if (s.MUrtSon && s.MUrtBit) return BatchState.Completed;
        if (s.MUrtSon) return BatchState.Ended;
        if (s.MUrtBit) return BatchState.Discharged;
        if (s.MPlcBek) return BatchState.Waiting;
        if (s.MPlcBas) return BatchState.Running;
        if (s.MStart) return BatchState.Started;
        if (s.StartRequestWord == 1) return BatchState.StartRequested;
        return BatchState.Idle;
    }

    private static string Describe(BatchState t) => t switch
    {
        BatchState.StartRequested => "D576=1 start request word seen",
        BatchState.Started => "59.01 MSTART set",
        BatchState.Running => "59.02 MPLCBAS set (production begun)",
        BatchState.Waiting => "59.03 MPLCBEK set (wait)",
        BatchState.Discharged => "59.04 MURTBIT set (batch complete)",
        BatchState.Ended => "59.00 MURTSON set (production end)",
        BatchState.Completed => "59.04 MURTBIT set after MURTSON (cycle complete)",
        _ => "no active signals"
    };

    private void Move(BatchState to, DateTimeOffset at, string reason)
    {
        if (to == State) return;
        var t = new BatchTransition(at, State, to, reason);
        State = to;
        Transitioned?.Invoke(t);
    }
}
