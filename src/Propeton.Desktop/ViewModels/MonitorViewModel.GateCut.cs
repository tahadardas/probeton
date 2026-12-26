using Propeton.Infrastructure.Diagnostics;
using Propeton.Infrastructure.Plc;

namespace Propeton.Desktop.ViewModels;

public sealed partial class MonitorViewModel
{
    private readonly Dictionary<string, DateTime> _feeding = new();   // material -> its gate/screw was last seen running
    private readonly List<(PendingCut Cut, DateTime At)> _cuts = new();
    private bool _cutting;
    /// <summary>A gate pulses while it feeds, so a material stays cuttable for a moment after its output drops.</summary>
    private static readonly TimeSpan FeedingMemory = TimeSpan.FromSeconds(4);
    /// <summary>Raised when a cut was completed (or could not be confirmed).</summary>
    public event Action<bool, string>? MaterialCutSettled;

    private void NoteFeeding(Func<string, bool> on)
    {
        var now = DateTime.UtcNow;
        for (int i = 1; i <= 4; i++)
        {
            if (on($"QAG{i}1AC") || on($"QAG{i}2AC")) _feeding["AGG" + i] = now;
            if (on($"QCM{i}ST")) _feeding["CEM" + i] = now;
        }
        if (on("QSU11AC") || on("QSU12AC")) _feeding["WAT"] = now;   // water 2 has no skip rung
        if (on("QKT1ST")) _feeding["ADD1"] = now;
        if (on("QKT2ST")) _feeding["ADD2"] = now;
    }

    /// <summary>Table rows (AGG1..ADD) whose material is being fed right now, with something on the scale, and no cut already waiting.</summary>
    public IReadOnlyDictionary<string, CutTarget> CuttableRows()
    {
        var result = new Dictionary<string, CutTarget>();
        if (!_connected || _link is null || !_link.WritesAllowed || Table is not { } t) return result;
        var now = DateTime.UtcNow;
        bool Feeding(string k) => _feeding.TryGetValue(k, out var at) && now - at <= FeedingMemory;
        void Add(string row, string target)
        {
            var g = GateCut.For(target)!;
            if (_cuts.All(c => c.Cut.Target.Key != target) && t.Rows.Any(r => r.Key == row && r.Measured > 0)) result[row] = g;
        }
        for (int i = 1; i <= 4; i++) if (Feeding("AGG" + i)) Add("AGG" + i, "AGG" + i);
        if (!_redirectSet) { for (int i = 1; i <= 4; i++) if (Feeding("CEM" + i)) Add("CEM" + i, "CEM" + i); }
        else if (Enumerable.Range(1, 4).Any(i => Feeding("CEM" + i)))
        {
            // the screw of another silo is filling for the recipe's silo: that silo's word is the one the ladder waits on
            var wanted = t.Rows.Where(r => r.Key.StartsWith("CEM", StringComparison.Ordinal) && r.Required > 0).ToList();
            if (wanted.Count == 1 && _cuts.All(c => c.Cut.Target.Key != wanted[0].Key) && t.Rows.Any(r => r.Key.StartsWith("CEM", StringComparison.Ordinal) && r.Measured > 0))
                result[wanted[0].Key] = GateCut.For(wanted[0].Key)!;
        }
        if (Feeding("WAT")) Add("WAT", "WAT");
        if (Feeding("ADD1")) Add("ADD", "ADD1"); else if (Feeding("ADD2")) Add("ADD", "ADD2");
        return result;
    }

    /// <summary>The operator cuts one material: its gate closes and what is on the scale is accepted. Never resent by itself.</summary>
    public async Task<(bool Ok, string Message)> CutMaterialAsync(string row, string user)
    {
        if (_cutting) return (false, "أمر إغلاق قيد الإرسال؛ انتظر.");
        _cutting = true;
        try
        {
            if (!CuttableRows().TryGetValue(row, out var target) || _link is null) return (false, "هذه المادة لا تُوزن الآن؛ لم يُرسل شيء.");
            if (!await AuthorizedAsync()) return (false, "لم يُعتمد التحكم الفعلي من المهندس؛ لم يُرسل شيء.");
            var r = Table!.Rows.First(x => x.Key == row);
            var (ok, detail, pending) = await GateCut.PressAsync(_link, target);
            if (pending is not null) _cuts.Add((pending, DateTime.UtcNow));
            var text = $"{r.Name} عند {r.Measured:0} من {r.Required:0} كغ — {user}: {detail}";
            SerialDiag.Log("MATERIAL_CUT", new Dictionary<string, object?> { ["row"] = row, ["measured"] = r.Measured, ["required"] = r.Required, ["user"] = user, ["ok"] = ok });
            try { _store.RecordConnectionEvent(ok ? "MATERIAL_CUT" : "MATERIAL_CUT_FAILED", text); } catch { }
            return (ok, text);
        }
        finally { _cutting = false; }
    }

    private async Task SettleCutsAsync()
    {
        if (_link is null || !_connected) return;
        foreach (var item in _cuts.ToList())
        {
            var done = await GateCut.SettleAsync(_link, item.Cut);
            if (done is null && DateTime.UtcNow - item.At < TimeSpan.FromMinutes(2)) continue;
            _cuts.Remove(item);
            var (ok, detail) = done ?? (false, "لم يُنهِ الـPLC وزن المادة خلال دقيقتين: راجع البوابة، والنقص قد يُعوَّض في التالية");
            var text = $"{item.Cut.Target.Key}: {detail}";
            try { _store.RecordConnectionEvent(ok ? "MATERIAL_CUT_DONE" : "MATERIAL_CUT_UNCONFIRMED", text); } catch { }
            MaterialCutSettled?.Invoke(ok, detail);
        }
    }
}
