using System.Diagnostics;
using System.Globalization;
using Propeton.Domain;
using Propeton.Infrastructure.Database;
using Propeton.Infrastructure.Plc;

namespace Propeton.Infrastructure.Diagnostics;

/// <summary>The three kinds of equipment result. They are never mixed and are stored with a strict data mode.</summary>
public enum EquipmentTestType { OfflineMapping, OnlineReadback, EngineerFunctional }
public enum EquipmentOutcome { Pass, Fail, NotRun, FieldRequired, OutOfService }

public sealed record EquipmentTestRun(string RunId, DateTimeOffset StartedAtUtc, long ElapsedMs, EquipmentTestType Type, string DataMode,
    string Engineer, string GroupId, string TestId, string Target, string ObservedState, string? CommandId, string Preconditions,
    string PlcAck, EquipmentOutcome Outcome, string Evidence, string Notes)
{
    public string TypeCode => Type switch { EquipmentTestType.OfflineMapping => "OFFLINE_MAPPING", EquipmentTestType.OnlineReadback => "ONLINE_READBACK", _ => "ENGINEER_FUNCTIONAL" };
    public string OutcomeCode => Outcome switch { EquipmentOutcome.Pass => "PASS", EquipmentOutcome.Fail => "FAIL", EquipmentOutcome.NotRun => "NOT_RUN", EquipmentOutcome.FieldRequired => "FIELD_REQUIRED", _ => "OUT_OF_SERVICE" };
}

/// <summary>
/// Runs and records equipment tests. OfflineMapping never touches a PLC; OnlineReadback only reads tags (DataMode REAL only when the reader
/// is a hardware gateway); EngineerFunctional sends exactly one registered command through the coordinator and records the PLC acknowledgement.
/// </summary>
public sealed class EquipmentTestService(TagCatalog catalog, IReadOnlyDictionary<string, string> reference04T, SqlitePlantStore store, string engineer, string profile = "PI150-04T")
{
    private EquipmentTestRun Finish(Stopwatch sw, DateTimeOffset start, EquipmentTestType type, string mode, EquipmentDiagnostic d, string observed,
        string? cmd, string pre, string ack, EquipmentOutcome outcome, string evidence, string notes)
    {
        var run = new EquipmentTestRun(Guid.NewGuid().ToString("N"), start, sw.ElapsedMilliseconds, type, mode, engineer, d.Id, d.Id + "." + type, d.Title, observed, cmd, pre, ack, outcome, evidence, notes);
        store.RecordEquipmentTestRun(run, profile);
        return run;
    }

    public EquipmentTestRun RunOfflineMapping(EquipmentDiagnostic d)
    {
        var sw = Stopwatch.StartNew(); var start = DateTimeOffset.UtcNow;
        var c = EquipmentDiagnostics.CheckHistoricalDefinition(d, catalog, reference04T);
        var outcome = c.Verdict switch
        {
            DiagnosticVerdict.HistoricalSymbolMatch => EquipmentOutcome.Pass, DiagnosticVerdict.SymbolMismatch => EquipmentOutcome.Fail,
            DiagnosticVerdict.MixerOutOfService => EquipmentOutcome.OutOfService, _ => EquipmentOutcome.FieldRequired
        };
        return Finish(sw, start, EquipmentTestType.OfflineMapping, "OFFLINE", d, "", null, "", "", outcome, c.Reference, c.Details);
    }

    public async Task<EquipmentTestRun> RunOnlineReadbackAsync(EquipmentDiagnostic d, ITagReader reader, CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew(); var start = DateTimeOffset.UtcNow;
        string mode = reader.Mode == PlcMode.Simulator ? "SIMULATOR" : "REAL";
        if (d.LockedOut) return Finish(sw, start, EquipmentTestType.OnlineReadback, mode, d, "", null, "", "", EquipmentOutcome.OutOfService, "owner statement", "الخلاط معطّل؛ لا قراءة ولا تشغيل.");
        if (d.SymbolNames.Count == 0) return Finish(sw, start, EquipmentTestType.OnlineReadback, mode, d, "", null, "", "", EquipmentOutcome.FieldRequired, "no symbol map", "لا توجد إشارات معرّفة لهذه المجموعة.");
        try
        {
            var vals = await reader.ReadAsync(d.SymbolNames, ct);
            string observed = string.Join("; ", d.SymbolNames.Select(n => vals.TryGetValue(n, out var v) ? $"{n}={v.Value.ToString(CultureInfo.InvariantCulture)} [{v.Quality}]" : n + "=?"));
            bool fresh = d.SymbolNames.All(n => vals.TryGetValue(n, out var v) && v.Quality is SignalQuality.Fresh or SignalQuality.Simulator);
            return Finish(sw, start, EquipmentTestType.OnlineReadback, mode, d, observed, null, "قراءة فقط", "", fresh ? EquipmentOutcome.Pass : EquipmentOutcome.Fail,
                "tag readback", fresh ? "تمت القراءة بجودة سليمة. هذا لا يثبت سلامة الجهاز الفيزيائي." : "جودة الإشارة غير سليمة (Stale/Unverified).");
        }
        catch (Exception e) { return Finish(sw, start, EquipmentTestType.OnlineReadback, mode, d, "", null, "قراءة فقط", "", EquipmentOutcome.Fail, "tag readback", "فشلت القراءة: " + e.Message); }
    }

    public async Task<EquipmentTestRun> RunFunctionalAsync(EquipmentDiagnostic d, string commandId, PlcCommandCoordinator coordinator, OperatorIdentity who, string dataMode, CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew(); var start = DateTimeOffset.UtcNow;
        if (d.LockedOut) return Finish(sw, start, EquipmentTestType.EngineerFunctional, dataMode, d, "", commandId, "", "", EquipmentOutcome.OutOfService, "owner statement", "الخلاط معطّل؛ لا أمر.");
        var r = await coordinator.RequestAsync(who, commandId, "func-" + Guid.NewGuid().ToString("N"), ct);
        var outcome = r.Outcome switch { CommandOutcome.Acknowledged => EquipmentOutcome.Pass, CommandOutcome.Rejected => EquipmentOutcome.NotRun, CommandOutcome.SentUnverified => EquipmentOutcome.FieldRequired, _ => EquipmentOutcome.Fail };
        return Finish(sw, start, EquipmentTestType.EngineerFunctional, dataMode, d, r.Outcome.ToString(), commandId, "أمر واحد مسجّل؛ بلا تجاوز تشابكات", r.Detail, outcome, "coordinator receipt " + r.CorrelationId, r.Detail);
    }
}
