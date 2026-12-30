using System.IO;
using System.Text.Json;
using Propeton.Domain;
using Propeton.Infrastructure.Plc;

namespace Propeton.Desktop.ViewModels;

/// <summary>A start the PLC takes back by itself goes to logs\start-abort.jsonl with what the PLC showed just before. Read-only.</summary>
public sealed partial class MonitorViewModel
{
    // MCMPRES (full reset asked), MURTRES (end/next reset asked), MGENRES (general reset running), then what stops outputs.
    private static readonly string[] AbortTags =
    {
        "MURTBAS", "MURTBEK", "MURTRES", "MGENRES", "MCMPRES", "MSTART", "MPLCBAS", "MPLCBEK", "MURTBIT", "MURTSON",
        "ISYSOK", "IOTOMOD", "_1I", "_2I", "MSYS1KV", "PANEL_OK", "MBESLST", "QBESLST", "MMIX1RES",
    };
    private readonly StartAbortRecorder _abort = new();
    public const string AbortedReason = "ألغى الـPLC البدء قبل وزن أي مادة. لم تُحسب الخلطة.";
    public string StartAbortPath { get; set; } = Path.Combine(Path.GetDirectoryName(SerialDiag.Path)!, "start-abort.jsonl");

    /// <summary>A reset in the middle of a run: note which discharge confirmation the PLC never set, and what each scale still showed.</summary>
    private async Task LogResetDuringRunAsync()
    {
        if (_link is null || !_connected || _sm.State is not (BatchState.Started or BatchState.Running or BatchState.Waiting)) return;
        try
        {
            var v = await _link.Reader.ReadAsync(DoneTags.Concat(SonagTags).Concat(StageMap.AllWeightTags).Concat(new[] { "MXPER", "ANAPER", "MBESLST", "QBESLST", "MMIXKRST" }).Where(n => _catalog.TryGet(n, out _)).ToArray());
            var values = v.Values.Where(t => t.Quality == SignalQuality.Fresh).ToDictionary(t => t.Name, t => t.Value);
            var path = Path.Combine(Path.GetDirectoryName(StartAbortPath)!, "reset-running.jsonl");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.AppendAllText(path, JsonSerializer.Serialize(new { atUtc = DateTimeOffset.UtcNow.ToString("O"), order = Order?.RowId, weighedAll = CanConfirmDischarged, values }) + Environment.NewLine);
        }
        catch (Exception) { }   // whatever goes wrong here, a diagnostic must never block the reset
    }

    /// <summary>Called twice per refresh while a start is fresh: the reset request only stands for 0.8 s in the PLC. It only feeds the log, and
    /// its frames slow every poll, so it runs when asked for; a start taken back is noticed and handled without it.</summary>
    private async Task SampleStartAsync()
    {
        if (!_abort.Watching || !_connected || _link is null || !_settings.GetBool("plc.start_abort_samples")) return;
        var v = await _link.Reader.ReadAsync(AbortTags);
        _abort.Sample(DateTimeOffset.UtcNow, v.Values.Where(t => t.Quality == SignalQuality.Fresh).ToDictionary(t => t.Name, t => t.Value));
    }

    private ActiveOrder? _aborted; private bool _abortLoaded;

    private void WatchStartAbort()
    {
        // a gate that opened during this start may have put material in the plant, even if no weight shows yet
        if (_abort.Watching && _lastLit.Any(n => IsLoadingOutput(n) && !n.StartsWith("QWB"))) _abortLoaded = true;
        GiveBackAbortedBatches();
        if (!_connected) return;
        bool watching = _abort.Watching;
        var a = _abort.State(_sm.State, DateTimeOffset.UtcNow);
        if (!watching) _abortLoaded = false;
        if (a is null) return;
        if (!_abortLoaded && _recorder.NothingWeighed) _aborted = Order;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(StartAbortPath)!);
            File.AppendAllText(StartAbortPath, JsonSerializer.Serialize(new { atUtc = a.At.ToString("O"), secondsAfterStart = a.SecondsAfterStart, order = Order?.RowId, nothingWeighed = _aborted is not null, samples = a.Samples }) + Environment.NewLine);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }   // a diagnostic must never disturb the plant
        GiveBackAbortedBatches();
    }

    /// <summary>The batches of a cancelled start were not made: give them back to the order and ask the operator. Never starts by itself.</summary>
    private void GiveBackAbortedBatches()
    {
        if (_aborted is not { } o || _starting) return;   // a start still in flight counts its batches when it returns
        _aborted = null;
        if (!ReferenceEquals(o, Order) || o.Started < o.CurrentNo || o.Completed >= o.CurrentNo) return;
        _recorder.Discard(); Recovery?.Delete(Recovery.InflightPath);
        o.Started = o.CurrentNo - 1; o.Held = AbortedReason; o.SawNonIdle = false;
        _store.SetLiveBatchesStarted(o.RowId, o.Started);
        _store.UpdateLiveBatch(o.RowId, "PLC_START_ABORTED", null, null, $"batch {o.CurrentNo}/{o.Split.Count}");
        SaveRunState();
    }
}
