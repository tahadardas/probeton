using System.IO;
using Propeton.Domain;
using Propeton.Infrastructure.Database;
using Propeton.Infrastructure.Diagnostics;
using Propeton.Infrastructure.Plc;

namespace Propeton.Desktop.ViewModels;

/// <summary>What to tell the operator about material that fell into the aggregate scale after the weighing.</summary>
public sealed record AggExcessInfo(decimal Kg, bool CanCompensate, bool Holding, IReadOnlyList<(int Number, string Name)> Materials, bool Uncounted = true, int Id = 0);

/// <summary>Asked for is not done: the hold of the excess alarm counts only once the PLC shows it and the loading outputs are off.</summary>
public enum HoldState { None, Requested, Confirmed, Unverified, Failed }

public sealed partial class MonitorViewModel
{
    public HoldState ExcessHoldState { get; private set; }
    /// <summary>A compensation of this excess has left for the PLC (confirmed or not): it is not sent again.</summary>
    public bool ExcessCompensationSent => _excessCompensated;
    public const string ExcessMaterial = ConsumptionRecorder.ExcessItem;
    private const string ExcessKey = "safety.agg_excess_kg";
    private static readonly string[] AggNames = { "رمل", "مازار", "فولي", "عدسي" };
    private static readonly string[] ExcessReadTags = Enumerable.Range(1, 4).SelectMany(k => new[] { $"AG{k}TOP", $"AG{k}IST", $"AG{k}HATA" })
        .Concat(new[] { "AGR1PER", "ANAPER", "AG1DARA", "AGR1LCR", "MBBAC" }).ToArray();
    private readonly AggExcessWatch _excess = new();
    private bool _excessCompensated, _compensating, _excessWantsHold;
    private int _excessId;   // which alarm a window belongs to
    private int _excessCycle;
    public event Action<AggExcessInfo>? AggExcessRaised;
    public Task ExcessHold { get; private set; } = Task.CompletedTask;
    private bool _excessHeld;
    /// <summary>The operator asked for it: while there is a decision to take, the mixer waits (the same hold as the screen button, D577).</summary>
    private async Task HoldForExcessAsync()
    {
        await Task.Yield();   // raised inside a PLC read: send after it
        if (_held || _excessHeld) return;    // already waiting on someone's order: not ours to release
        ExcessHoldState = HoldState.Requested;
        var pause = await PauseAsync("زيادة في ميزان الحصى", interactive: false);
        _excessHeld = pause.Sent;
        ExcessHoldState = !pause.Sent ? HoldState.Failed : _held && pause.StillOn.Count == 0 ? HoldState.Confirmed : HoldState.Unverified;
    }
    /// <summary>The decision is taken: continue from where the ladder stopped. Does nothing unless the hold was put by the excess alarm.</summary>
    public async Task<string> ContinueAfterExcessAsync()
    {
        if (_compensating) return "التعويض قيد التنفيذ؛ انتظر نتيجته قبل المتابعة.";
        await ExcessHold;
        if (!_excessHeld) return _held ? "المجبل في وضع الانتظار بأمر آخر؛ استعمل زر المتابعة عندما تريد." : "";
        return await ResumeAsync();
    }

    private IEnumerable<string> ExcessTags() => _sm.State != BatchState.Idle && _settings.GetInt(ExcessKey) > 0 ? ExcessReadTags : Array.Empty<string>();

    private int _excessLastCycle; private int[] _excessTargets = new int[4];

    /// <summary>Identity of the PLC run going on: made once, kept in the database until the PLC is seen finished or idle, or the program starts
    /// another run, so a restart or a power cut in the middle of a run finds the same one. Null when it cannot be read or kept: then there is no
    /// identity to compensate under, and no other one is made up.</summary>
    private string? _runId; private bool _runIdKept = true;
    private const string RunIdKey = "run_id";
    private string? RunIdFile => Recovery is null ? null : Path.Combine(Path.GetDirectoryName(Recovery.RunStatePath)!, "run_id.txt");   // 0.10.53
    private string? RunId()
    {
        if (_runId is not null) return _runId;
        try
        {
            var kept = _store.GetRuntime(RunIdKey);
            if (kept is null && RunIdFile is { } p && File.Exists(p)) kept = File.ReadAllText(p).Trim();
            var id = string.IsNullOrEmpty(kept) ? Guid.NewGuid().ToString("N") : kept;
            _store.SetRuntime(RunIdKey, id); _runIdKept = true;
            return _runId = id;
        }
        catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException or IOException or UnauthorizedAccessException) { ApplicationFailureLog.Write("RUN_ID", ex); return null; }
    }
    private void ForgetRunId()
    {
        _runId = null;
        if (!_runIdKept) return;   // this runs on every idle read: write only when there is something to drop
        try { _store.SetRuntime(RunIdKey, null); if (RunIdFile is { } p) Recovery!.Delete(p); _runIdKept = false; }
        catch (Microsoft.Data.Sqlite.SqliteException ex) { ApplicationFailureLog.Write("RUN_ID", ex); }
    }

    /// <summary>Screen hook: the authorised operator says they checked the material after a compensation nobody confirmed. False = not reviewed.</summary>
    public Func<CompensationOp, bool>? ConfirmCompensationReview { get; set; }
    /// <summary>The unreviewed unconfirmed compensation of the run going on; one of an earlier run does not hold this one.</summary>
    private CompensationOp? PendingReview()
    {
        var id = _runId ?? _store.GetRuntime(RunIdKey);
        return id is null ? null : _store.UnreviewedCompensation(id);
    }

    private void ObserveExcess(IReadOnlyDictionary<string, TagValue> live)
    {
        if (_connected && _sm.State is BatchState.Idle or BatchState.Completed) ForgetRunId();   // the run is over
        if (!_connected || _sm.State == BatchState.Idle) { _excess.Reset(); _excessCycle = 0; _excessId++; return; }
        if (!ExcessReadTags.All(t => live.TryGetValue(t, out var v) && v.Quality == SignalQuality.Fresh)) return;
        int V(string t) => (short)(ushort)live[t].Value;
        int[] Four(string suffix) => Enumerable.Range(1, 4).Select(k => V($"AG{k}{suffix}")).ToArray();
        int cycle = V("AGR1PER");
        if (cycle != _excessCycle) { _excessCycle = cycle; _excessCompensated = false; if (!_held) { _excessHeld = false; ExcessHoldState = HoldState.None; } _excessWantsHold = false; _excessId++; }
        _excessLastCycle = V("ANAPER"); _excessTargets = Four("IST");
        int threshold = (int)(_settings.Read().ToUnits(WeightKind.Aggregate, _settings.GetInt(ExcessKey)) ?? _settings.GetInt(ExcessKey) * Math.Max(1, _settings.GetInt("plc.weight_divisor")));
        var first = _excess.Observe(cycle, Enumerable.Range(1, 4).Select(k => live[$"AG{k}TOP"].Value).ToArray(), _excessTargets,
            V("AG1DARA"), V("AGR1LCR"), live["MBBAC"].Value != 0, threshold, Four("HATA"));
        if (_excess.Current is { } over) _recorder.NoteExcess(over.Cycle, ExcessKg(over.Raw));
        if (first is not null) RaiseExcess(first);
    }

    /// <summary>Every fresh scale reading, between the full status reads too: the stop must not wait for them.</summary>
    private void ObserveExcessReading(IReadOnlyDictionary<string, TagValue> live)
    {
        if (!_connected || _sm.State == BatchState.Idle || _settings.GetInt(ExcessKey) <= 0) return;
        if (live.TryGetValue("AGR1LCR", out var v) && v.Quality == SignalQuality.Fresh && _excess.ObserveReading((short)(ushort)v.Value) is { } total) RaiseExcess(total);
    }

    private void RaiseExcess(AggExcess first)
    {
        SerialDiag.Log("AGG_EXCESS", new Dictionary<string, object?> { ["cycle"] = first.Cycle, ["raw"] = first.Raw, ["kg"] = ExcessKg(first.Raw), ["uncounted"] = first.Uncounted });
        bool writes = _link?.WritesAllowed == true;
        bool canCompensate = first.Uncounted && first.Cycle < _excessLastCycle && writes;
        bool hold = writes && _settings.GetBool("safety.agg_excess_hold");
        _excessWantsHold = hold;
        if (hold && ExcessHold.IsCompleted) ExcessHold = HoldForExcessAsync();
        AggExcessRaised?.Invoke(new(ExcessKg(first.Raw), canCompensate, hold,
            Enumerable.Range(1, 4).Where(k => _excessTargets[k - 1] > 0).Select(k => (k, AggNames[k - 1])).ToList(), first.Uncounted, _excessId));
    }

    private decimal ExcessKg(int raw) => Math.Round(_settings.Read().ToKg(WeightKind.Aggregate, raw), 0, MidpointRounding.AwayFromZero);

    /// <summary>On the operator's word that <paramref name="material"/> leaked: adds the quantity to the ladder's own correction word of that material
    /// (AG*HATA, the next batch is cut off at target minus HATA). Only while the next weighing has not started, never above 90% of the target,
    /// never less than asked without saying so, and ONE write per excess: a write whose result is unknown is not sent again.</summary>
    public async Task<(bool Ok, string Detail)> CompensateAggAsync(int material, decimal? kg = null, int? id = null)
    {
        if (_compensating) return (false, "طلب تعويض قيد التنفيذ؛ لم يُرسل طلب ثانٍ.");
        if (_releasing) return (false, "طلب المتابعة قيد التنفيذ؛ لم يُرسل تعويض.");
        _compensating = true;
        try { return await CompensateOnceAsync(material, kg, id); }
        finally { _compensating = false; }
    }

    private async Task<(bool Ok, string Detail)> CompensateOnceAsync(int material, decimal? kg, int? id)
    {
        if (_link is not { WritesAllowed: true } link || !_connected || material is < 1 or > 4) return (false, "لا يمكن الكتابة في الـPLC الآن؛ لم يُرسل شيء.");
        if (id is { } window && window != _excessId) return (false, "هذه نافذة زيادة سابقة (انتقل التشغيل إلى خلطة أخرى)؛ لم يُرسل شيء.");
        if (_excess.Current is not { } over || _sm.State == BatchState.Idle) return (false, "لا توجد زيادة حالية لتعويضها؛ لم يُرسل شيء.");
        if (_excessCompensated) return (false, "أُرسل تعويض لهذه الزيادة سابقاً؛ لا يُرسل مرة ثانية.");
        // the operator may put only part of it on this material, never more than the scale read
        if (kg is { } asked && (asked <= 0 || asked > ExcessKg(over.Raw))) return (false, $"اكتب رقماً بين 1 و{ExcessKg(over.Raw):0} كغ (الزيادة المقروءة). لم يُرسل شيء.");
        int raw = kg is not { } part ? over.Raw : Math.Min(over.Raw, (int)(_settings.Read().ToUnits(WeightKind.Aggregate, part) ?? part * Math.Max(1, _settings.GetInt("plc.weight_divisor"))));
        if (raw <= 0) return (false, "الكمية أصغر من دقة الميزان؛ لم يُرسل شيء.");
        if (!await AuthorizedAsync()) return (false, "لم يُعتمد التحكم الفعلي من المهندس؛ لم يُرسل شيء.");
        if (_excessWantsHold) await ExcessHold;
        bool sent = false; int word = 0, hata = 0, value = 0; string operation = "";
        string Event(string result) => $"{result}: {AggNames[material - 1]} — خلطة {over.Cycle}، طلبية {Order?.RowId.ToString() ?? "-"}، زيادة {ExcessKg(over.Raw):0} كغ، المطلوب {(kg ?? ExcessKg(over.Raw)):0.#} كغ، D{word}: {hata} → {value} — {LoginName}";
        try
        {
            if (await HoldProblemAsync() is { } notHeld) return (false, "لم يتأكد وقوف المجبل (الانتظار): " + notHeld + " لم يُرسل شيء. أوقفه (زر المسافة) وتأكد ثم أعد المحاولة.");
            int now = await link.ReadWordAsync(_catalog.Get("AGR1PER").Address.Word), last = await link.ReadWordAsync(_catalog.Get("ANAPER").Address.Word);
            if (now != over.Cycle) return (false, "فات الوقت: بدأ وزن الخلطة التالية. لم يُرسل شيء.");
            if (over.Cycle >= last) return (false, "هذه آخر خلطة في التشغيل؛ لا توجد خلطة تالية لتعويضها.");
            word = _catalog.Get($"AG{material}HATA").Address.Word;
            hata = unchecked((short)await link.ReadWordAsync(word));
            int target = unchecked((short)await link.ReadWordAsync(_catalog.Get($"AG{material}IST").Address.Word));
            int room = target * 9 / 10 - hata;
            if (room <= 0) return (false, "لا يمكن إنقاص هذه المادة أكثر؛ لم يُرسل شيء.");
            if (raw > room) return (false, $"أقصى ما يمكن إنقاصه من {AggNames[material - 1]} هو {ExcessKg(room):0} كغ (90% من وزنه). اكتب {ExcessKg(room):0} أو أقل؛ لم يُرسل شيء.");
            value = hata + raw;
            int? order = PanelRun ? null : Order?.RowId;
            int batch = (order is null ? 1 : Order!.CurrentNo) + over.Cycle - 1;
            var at = DateTimeOffset.UtcNow;
            operation = Guid.NewGuid().ToString("N");
            // on disk before the PLC, and one per run and cycle whatever the time passed or the restarts in between
            if (RunId() is not { } run) { operation = ""; return (false, "تعذر حفظ هوية هذا التشغيل؛ لم يُرسل تعويض."); }
            if (!_store.TryReserveCompensation(new CompensationOp(operation, run, order, batch, material, ExcessKg(over.Raw), kg ?? ExcessKg(over.Raw), null,
                hata, value, LoginName ?? "", at, at, "Pending", over.Cycle)))
            { operation = ""; return (false, "سبق إرسال تعويض لهذه الزيادة (راجع تقرير التعويضات)؛ لم يُرسل شيء."); }
            _store.RecordConnectionEvent("AGG_COMP_PENDING", Event("سيُرسل"));
            // the awaits above took time: the alarm, the run, the weighing and the link must still be the same ones
            if (!_connected || _sm.State == BatchState.Idle || (id is { } w2 && w2 != _excessId) || _excess.Current is not { } still || still.Cycle != over.Cycle
                || await link.ReadWordAsync(_catalog.Get("AGR1PER").Address.Word) != over.Cycle)
            {
                _store.SetCompensationStatus(operation, "Cancelled");
                return (false, "تغيّر التشغيل أثناء الطلب؛ لم يُرسل شيء.");
            }
            _store.SetCompensationStatus(operation, "Writing");
            _excessCompensated = sent = true;
            await link.WriteWordAsync(word, unchecked((ushort)value));
            if (unchecked((short)await link.ReadWordAsync(word)) != value) return Unknown();
            SerialDiag.Log("AGG_COMP", new Dictionary<string, object?> { ["word"] = word, ["from"] = hata, ["to"] = value, ["excessRaw"] = over.Raw });
            try { _store.SetCompensationStatus(operation, "Verified", ExcessKg(raw)); _store.RecordConnectionEvent("AGG_COMP", Event("نُفّذ وتأكد")); }
            catch (Exception ex) { ApplicationFailureLog.Write("COMPENSATION", ex); }
            var later = _excess.Current is { } more && more.Raw > over.Raw ? $" (الميزان يقرأ الآن زيادة {ExcessKg(more.Raw):0} كغ)" : "";
            return (true, $"{AggNames[material - 1]}: ستنقص الخلطة التالية {ExcessKg(raw):0} كغ (من زيادة {ExcessKg(over.Raw):0} كغ){later} — {LoginName}");
        }
        catch (Exception ex) when (ex is HostLinkException or TimeoutException or IOException or InvalidOperationException or Microsoft.Data.Sqlite.SqliteException)
        {
            if (sent) return Unknown();
            if (operation.Length > 0) try { _store.SetCompensationStatus(operation, "Cancelled"); } catch (Exception e2) { ApplicationFailureLog.Write("COMPENSATION", e2); }
            return (false, "تعذّر التعويض، لم يُرسل شيء: " + PlcErrorTranslator.Short(ex.Message));
        }

        (bool, string) Unknown()
        {
            try { _store.SetCompensationStatus(operation, "Unknown"); _store.RecordConnectionEvent("AGG_COMP_UNKNOWN", Event("نتيجة مجهولة")); }
            catch (Exception ex) { ApplicationFailureLog.Write("COMPENSATION", ex); }
            return (false, "⚠ نتيجة التعويض مجهولة: أُرسل ولم يتأكد. لن يعيد البرنامج إرساله. راقب وزن المادة في الخلطة التالية.");
        }
    }

    /// <summary>Read now, all of it: the hold word or bit is set and every loading output is read and off. Null when so, else why not.</summary>
    private async Task<string?> HoldProblemAsync()
    {
        var names = StageMap.AllBits.Where(IsLoadingOutput).Concat(new[] { "MURTBEK", "MPLCBEK" }).ToArray();
        var v = await _liveReader.ReadAsync(names);
        if (!names.All(n => v.TryGetValue(n, out var x) && x.Quality == SignalQuality.Fresh)) return "تعذرت قراءة كل المخارج.";
        if (v["MURTBEK"].Value == 0 && v["MPLCBEK"].Value == 0) return "المجبل ليس في وضع الانتظار.";
        var on = names.Where(n => IsLoadingOutput(n) && v[n].Value != 0).ToList();
        return on.Count == 0 ? null : "ما زالت تعمل: " + string.Join("، ", on) + ".";
    }
}
