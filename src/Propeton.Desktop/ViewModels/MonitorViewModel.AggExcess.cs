using System.IO;
using Propeton.Domain;
using Propeton.Infrastructure.Database;
using Propeton.Infrastructure.Diagnostics;
using Propeton.Infrastructure.Plc;

namespace Propeton.Desktop.ViewModels;

/// <summary>What to tell the operator about material that fell into the aggregate scale after the weighing.</summary>
public sealed record AggExcessInfo(decimal Kg, bool CanCompensate, bool Holding, IReadOnlyList<(int Number, string Name)> Materials, bool Uncounted = true);

public sealed partial class MonitorViewModel
{
    public const string ExcessMaterial = ConsumptionRecorder.ExcessItem;
    private const string ExcessKey = "safety.agg_excess_kg";
    private static readonly string[] AggNames = { "رمل", "مازار", "فولي", "عدسي" };
    private static readonly string[] ExcessReadTags = Enumerable.Range(1, 4).SelectMany(k => new[] { $"AG{k}TOP", $"AG{k}IST", $"AG{k}HATA" })
        .Concat(new[] { "AGR1PER", "ANAPER", "AG1DARA", "AGR1LCR", "MBBAC" }).ToArray();
    private readonly AggExcessWatch _excess = new();
    private bool _excessCompensated;
    private int _excessCycle;
    public event Action<AggExcessInfo>? AggExcessRaised;
    public Task ExcessHold { get; private set; } = Task.CompletedTask;
    private bool _excessHeld;
    /// <summary>The operator asked for it: while there is a decision to take, the mixer waits (the same hold as the screen button, D577).</summary>
    private async Task HoldForExcessAsync()
    {
        await Task.Yield();   // raised inside a PLC read: send after it
        if (_held || _excessHeld) return;    // already waiting on someone's order: not ours to release
        _excessHeld = (await PauseAsync("زيادة في ميزان الحصى", interactive: false)).Sent;
    }
    /// <summary>The decision is taken: continue from where the ladder stopped. Does nothing unless the hold was put by the excess alarm.</summary>
    public async Task<string> ContinueAfterExcessAsync()
    {
        await ExcessHold;
        if (!_excessHeld) return "";
        _excessHeld = false;
        return await ResumeAsync();
    }

    private IEnumerable<string> ExcessTags() => _sm.State != BatchState.Idle && _settings.GetInt(ExcessKey) > 0 ? ExcessReadTags : Array.Empty<string>();

    private int _excessLastCycle; private int[] _excessTargets = new int[4];

    private void ObserveExcess(IReadOnlyDictionary<string, TagValue> live)
    {
        if (!_connected || _sm.State == BatchState.Idle) { _excess.Reset(); _excessCycle = 0; return; }
        if (!ExcessReadTags.All(t => live.TryGetValue(t, out var v) && v.Quality == SignalQuality.Fresh)) return;
        int V(string t) => (short)(ushort)live[t].Value;
        int[] Four(string suffix) => Enumerable.Range(1, 4).Select(k => V($"AG{k}{suffix}")).ToArray();
        int cycle = V("AGR1PER");
        if (cycle != _excessCycle) { _excessCycle = cycle; _excessCompensated = false; _excessHeld = false; }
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
        if (hold && ExcessHold.IsCompleted) ExcessHold = HoldForExcessAsync();
        AggExcessRaised?.Invoke(new(ExcessKg(first.Raw), canCompensate, hold,
            Enumerable.Range(1, 4).Where(k => _excessTargets[k - 1] > 0).Select(k => (k, AggNames[k - 1])).ToList(), first.Uncounted));
    }

    private decimal ExcessKg(int raw) => Math.Round(_settings.Read().ToKg(WeightKind.Aggregate, raw), 0, MidpointRounding.AwayFromZero);

    /// <summary>On the operator's word that <paramref name="material"/> leaked: adds the excess to the ladder's own correction word of that material
    /// (AG*HATA, the next batch is cut off at target minus HATA). Only while the next weighing has not started; never above 90% of the target.</summary>
    public async Task<(bool Ok, string Detail)> CompensateAggAsync(int material, decimal? kg = null)
    {
        if (_link is not { WritesAllowed: true } link || !_connected || material is < 1 or > 4) return (false, "لا يمكن الكتابة في الـPLC الآن؛ لم يُرسل شيء.");
        if (_excess.Current is not { } over || _sm.State == BatchState.Idle) return (false, "لا توجد زيادة حالية لتعويضها؛ لم يُرسل شيء.");
        if (_excessCompensated) return (false, "عُوِّضت هذه الزيادة سابقاً.");
        // the operator may put only part of it on this material, never more than the scale read
        if (kg is { } asked && (asked <= 0 || asked > ExcessKg(over.Raw))) return (false, $"اكتب رقماً بين 1 و{ExcessKg(over.Raw):0} كغ (الزيادة المقروءة). لم يُرسل شيء.");
        int raw = kg is not { } part ? over.Raw : Math.Min(over.Raw, (int)(_settings.Read().ToUnits(WeightKind.Aggregate, part) ?? part * Math.Max(1, _settings.GetInt("plc.weight_divisor"))));
        if (!await AuthorizedAsync()) return (false, "لم يُعتمد التحكم الفعلي من المهندس؛ لم يُرسل شيء.");
        try
        {
            int now = await link.ReadWordAsync(_catalog.Get("AGR1PER").Address.Word), last = await link.ReadWordAsync(_catalog.Get("ANAPER").Address.Word);
            if (now != over.Cycle) return (false, "فات الوقت: بدأ وزن الخلطة التالية. لم يُرسل شيء.");
            if (over.Cycle >= last) return (false, "هذه آخر خلطة في التشغيل؛ لا توجد خلطة تالية لتعويضها.");
            int word = _catalog.Get($"AG{material}HATA").Address.Word;
            int hata = unchecked((short)await link.ReadWordAsync(word)), target = unchecked((short)await link.ReadWordAsync(_catalog.Get($"AG{material}IST").Address.Word));
            int value = Math.Min(hata + raw, target * 9 / 10);
            if (value <= hata) return (false, "لا يمكن إنقاص هذه المادة أكثر؛ لم يُرسل شيء.");
            await link.WriteWordAsync(word, unchecked((ushort)value));
            if (unchecked((short)await link.ReadWordAsync(word)) != value) return (false, "القراءة لا تطابق المكتوب؛ تحقق من الوزن في الخلطة التالية.");
            _excessCompensated = true;
            var text = $"{AggNames[material - 1]}: ستنقص الخلطة التالية {ExcessKg(value - hata):0} كغ (من زيادة {ExcessKg(over.Raw):0} كغ) — {LoginName}";
            SerialDiag.Log("AGG_COMP", new Dictionary<string, object?> { ["word"] = word, ["from"] = hata, ["to"] = value, ["excessRaw"] = over.Raw });
            try { _store.RecordConnectionEvent("AGG_COMP", text); } catch { }
            return (true, text);
        }
        catch (Exception ex) when (ex is HostLinkException or TimeoutException or IOException or InvalidOperationException)
        { return (false, "تعذّر التعويض: " + PlcErrorTranslator.Short(ex.Message)); }
    }
}
