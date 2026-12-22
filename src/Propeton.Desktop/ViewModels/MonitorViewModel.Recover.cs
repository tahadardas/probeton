using Propeton.Domain;

namespace Propeton.Desktop.ViewModels;

/// <summary>
/// A start cut off before it began (link lost, PLC not ready) leaves the start request standing in the PLC, and every new start is refused.
/// When that has lasted a while with nothing moving and nothing weighed, the program clears it with the same full reset as «إعادة البدء», once,
/// and then asks the operator. It never starts anything by itself.
/// </summary>
public sealed partial class MonitorViewModel
{
    private DateTimeOffset? _stuckSince; private bool _recoveryTried, _recovering;
    public const string RecoveredReason = "علق طلب البدء في الـPLC دون أن تبدأ الخلطة، فصُفّر تلقائياً. لم يبدأ شيء.";
    /// <summary>Set once per automatic recovery, for the window to tell the operator.</summary>
    public event Action<string>? Recovered;

    private void WatchStuckStart(BatchSignals s)
    {
        if (_sm.State == BatchState.Idle) _recoveryTried = false;
        bool stuck = _connected && _settings.GetBool("safety.auto_recover_stuck_start") && !_recoveryTried && !_recovering && _sending == 0 && !_held
            && _sm.State is BatchState.StartRequested or BatchState.Started && !s.MPlcBas && !_lastLit.Any(IsLoadingOutput) && _recorder.NothingWeighed;
        if (!stuck) { _stuckSince = null; return; }
        _stuckSince ??= DateTimeOffset.UtcNow;
        if (DateTimeOffset.UtcNow - _stuckSince < TimeSpan.FromSeconds(Math.Clamp(_settings.GetInt("safety.stuck_start_seconds"), 5, 300))) return;
        _recoveryTried = true; _recovering = true; _ = RecoverStuckStartAsync();
    }

    private async Task RecoverStuckStartAsync()
    {
        try
        {
            var o = Order;
            if (o is not null) o.Held = RecoveredReason;   // before the reset: an Idle PLC must not be taken as «go on to the next batch»
            var r = await SendAsync("FULL_RESET", interactive: false);
            if (r?.Outcome is not (CommandOutcome.Acknowledged or CommandOutcome.SentUnverified))
            {
                Recovered?.Invoke("علق طلب البدء ولم ينجح التصفير التلقائي: " + CommandMessage + " اضغط «إعادة البدء».");
                return;
            }
            _recorder.Discard(); Recovery?.Delete(Recovery.InflightPath);   // nothing was weighed: there is no batch to record
            if (o is not null && ReferenceEquals(o, Order))
            {
                if (o.Started >= o.CurrentNo && o.CurrentNo > o.Completed) { o.Started = o.CurrentNo - 1; _store.SetLiveBatchesStarted(o.RowId, o.Started); }
                o.Held = RecoveredReason; o.SawNonIdle = false;
                _store.UpdateLiveBatch(o.RowId, "AUTO_RECOVERED_STUCK_START", null, null, $"batch {o.CurrentNo}/{o.Split.Count}");
            }
            SaveRunState();
            Recovered?.Invoke(RecoveredReason);
        }
        finally { _recovering = false; }
    }
}
