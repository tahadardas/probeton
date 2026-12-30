using System.IO;
using System.Text.Json;
using Propeton.Domain;
using Propeton.Infrastructure.Plc;

namespace Propeton.Desktop.ViewModels;

/// <summary>The order and the run in progress are kept in a file, so closing the program (or a power cut) does not lose them.</summary>
public sealed partial class MonitorViewModel
{
    private sealed record OrderState(int RowId, RecipeForm Recipe, ProductionOrder Order, BatchSplit Split, RecipeForm? CurrentBatch, int CurrentNo,
        int Started, int Completed, bool SawNonIdle, int RunCycles, string? Held);
    private sealed record RunState(OrderState? Order, Dictionary<string, decimal> Done, List<double[]> Batches, ConsumptionRecorder.Saved? Run, bool Redirected = false);
    private string _savedRunState = ""; private bool _checkResumedRun;
    public const string ResumedReason = "استؤنفت الطلبية بعد إعادة تشغيل البرنامج.";
    private bool ResumeEnabled => Recovery is not null && _settings.GetBool("safety.resume_after_restart");

    public void SaveRunState()
    {
        if (!ResumeEnabled) return;
        var o = Order is { } x && x.Completed < x.Split.Count ? new OrderState(x.RowId, x.Recipe, x.Order, x.Split, x.CurrentBatch, x.CurrentNo, x.Started, x.Completed, x.SawNonIdle, x.RunCycles, x.Held) : null;
        var run = _recorder.Export();
        var text = o is null && run is null && !_redirectSet ? "" : JsonSerializer.Serialize(new RunState(o, _orderDone, _orderBatches.Select(b => new[] { (double)b.M3, b.Seconds }).ToList(), run, _redirectSet));
        if (text == _savedRunState) return;
        try
        {
            if (text == "") Recovery!.Delete(Recovery.RunStatePath); else Recovery!.WriteText(Recovery.RunStatePath, text);
            _savedRunState = text;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Propeton.Infrastructure.Diagnostics.ApplicationFailureLog.Write("RUN_STATE", ex); }
    }

    /// <summary>At startup. Nothing is sent: an order with batches left waits for the operator.</summary>
    private void RestoreRunState()
    {
        if (!ResumeEnabled || Recovery!.ReadText(Recovery.RunStatePath) is not { } text) return;
        RunState? s;
        try { s = JsonSerializer.Deserialize<RunState>(text); }
        catch (JsonException ex) { Recovery.KeepDamaged(Recovery.RunStatePath); Propeton.Infrastructure.Diagnostics.ApplicationFailureLog.Write("RUN_STATE", ex); return; }
        if (s is null) return;
        _redirectSet = s.Redirected;   // a silo change left in the PLC must still be cleared before the next start
        if (s.Order is { } x)
        {
            Order = new ActiveOrder { RowId = x.RowId, Recipe = x.Recipe, Order = x.Order, Split = x.Split, CurrentBatch = x.CurrentBatch, CurrentNo = x.CurrentNo,
                Started = x.Started, Completed = x.Completed, SawNonIdle = x.SawNonIdle, RunCycles = x.RunCycles, Held = x.Held };
            if (Order.Remaining > 0) Order.Held = ResumedReason;
            _liveBatchRowId = x.RowId;
            _orderDone.Clear(); foreach (var p in s.Done) _orderDone[p.Key] = p.Value;
            _orderBatches.Clear(); _orderBatches.AddRange(s.Batches.Select(b => ((decimal)b[0], b[1])));
            RebuildOrderTotals(Order);
        }
        if (s.Run is { } run)
        {
            _recorder.Import(run); _checkResumedRun = true;
            Recovery.Delete(Recovery.InflightPath);   // the run goes on being tracked: it must not also be recorded as interrupted
        }
    }

    /// <summary>The database is the record of what was made: a power cut between a save and the next run file must not shorten the order.</summary>
    private void RebuildOrderTotals(ActiveOrder order)
    {
        var stored = _store.LoadOrderConsumption(order.RowId);
        if (stored.Count == 0) return;
        _orderDone.Clear(); _orderBatches.Clear();
        foreach (var rec in stored)
        {
            foreach (var it in rec.Items) if (ProductionTable.KeyOf(it) is { } k) _orderDone[k] = _orderDone.GetValueOrDefault(k) + it.ActualKg;
            if (rec.EndedUtc is not { } end || !rec.Status.StartsWith("COMPLETE", StringComparison.Ordinal)) continue;
            _orderBatches.Add((rec.VolumeM3, (end - rec.StartedUtc).TotalSeconds));
            order.Completed = Math.Max(order.Completed, rec.BatchNo);
        }
    }

    /// <summary>First live reading after a resume: D30 says which batch the PLC is on. Another one means ours ended unseen.</summary>
    private void VerifyResumedRun(IReadOnlyDictionary<string, TagValue> live, int div)
    {
        if (!_checkResumedRun || !_connected || !live.TryGetValue("SURTNO", out var v) || v.Quality != SignalQuality.Fresh) return;
        _checkResumedRun = false;
        if (_sm.State == BatchState.Idle || Order is not { } o || (int)v.Value == (o.RowId % 300) * 100 + o.CurrentNo) return;
        PersistRun(_recorder.AbortRun(DateTimeOffset.UtcNow, div));
    }
}
