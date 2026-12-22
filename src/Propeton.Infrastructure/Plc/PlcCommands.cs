using Propeton.Domain;

namespace Propeton.Infrastructure.Plc;

/// <summary>
/// Named PC→PLC commands derived from the PI150-04T ladder trace (artifacts/PI15004_COMMANDS.md).
/// Every entry is validated against the embedded catalog at build time of the registry; none is Commissioned.
/// </summary>
public sealed class CommandRegistry
{
    private readonly Dictionary<string, PlcCommandDefinition> _byId;
    public IReadOnlyList<PlcCommandDefinition> All { get; }

    private CommandRegistry(IReadOnlyList<PlcCommandDefinition> all) { All = all; _byId = all.ToDictionary(c => c.CommandId, StringComparer.Ordinal); }
    public bool TryGet(string id, out PlcCommandDefinition def) => _byId.TryGetValue(id, out def!);

    public static CommandRegistry Build(TagCatalog cat)
    {
        static BatchState[] S(params BatchState[] s) => s;
        const string Ev = "ladder PI150-04T; NOT captured from Probeton; NOT site-tested";
        var list = new List<PlcCommandDefinition>
        {
            new("START_REQUEST", "طلب بدء الصبّة", "MURTBAS", 1, S(BatchState.Idle), "MSTART", 1, 6, CommandStatus.NeedsOnsiteVerification,
                "MAIN#19 MURTBAS==1 → MURTBASB; MAIN#26 run enable (ISYSOK, mode, not hold); MAIN#619 SET MSTART. " + Ev),
            new("RESET_NEXT_REQUEST", "إعادة ضبط / الدفعة التالية", "MURTRES", 1, S(BatchState.Ended, BatchState.Completed), "MURTSON", 0, 8, CommandStatus.NeedsOnsiteVerification,
                "MAIN#21 MURTRES==1 → MURTRESB; MAIN#546 MGENRES; MAIN#46 T0046 0.8 s; MAIN#47 clears D576.. and 59.00-59.04. " + Ev),
            // Full PLC reset ("إعادة البدء"): MCMPRES D586 -> MAIN#42/43 (MCMPRESB): MGENRES=1, clears MHAZIR/_504M/SEND_OK/URT*, sets MMIX1RES;
            // MAIN#46/47 (T0046 0.8 s) then zero D576..D588 (incl. D586 itself) and 59.00-59.04. Self-clearing pulse. Ack = MPLCBAS back to 0.
            new("FULL_RESET", "إعادة البدء (تصفير PLC)", "MCMPRES", 1,
                S(BatchState.StartRequested, BatchState.Started, BatchState.Running, BatchState.Waiting, BatchState.Discharged, BatchState.Ended, BatchState.Completed, BatchState.UnknownUntilReconciled),
                "MPLCBAS", 0, 10, CommandStatus.NeedsOnsiteVerification,
                "MAIN#42 MCMPRES==1 -> MCMPRESB; MAIN#43 resets state/flags and sets MGENRES; MAIN#46/47 clear D576..D588 after 0.8 s. Reported working by the operator on the live plant 2026-11-08. " + Ev),
            // No proven acknowledgement in the ladder -> AckSignal null -> never executable until site evidence exists.
            new("NEXT_BATCH_ENABLE", "تفعيل الإنتاج المتتالي (MSURT)", "MSURT", 1, S(BatchState.Idle), null, 0, 0, CommandStatus.NeedsOnsiteVerification,
                "MAIN#22 MSURT==1 → MMSURT; MAIN#23 MUPDATE only with MURTRESB. No acknowledgement signal. " + Ev),
            new("HOLD_REQUEST", "طلب انتظار (إيقاف مؤقت)", "MURTBEK", 1, S(BatchState.Started, BatchState.Running), null, 0, 0, CommandStatus.NeedsOnsiteVerification,
                "MAIN#592 MURTBEK==1 → MURTBEKB blocks run enable (MAIN#26). MPLCBEK is set by other conditions (MAIN#621), so no proven ack. " + Ev),
            new("HOLD_RELEASE_REQUEST", "طلب متابعة بعد الانتظار", "MBEKCOZ", 1, S(BatchState.Waiting), null, 0, 0, CommandStatus.NeedsOnsiteVerification,
                "MAIN#593 MBEKCOZ==1 → MBEKCOZB; MAIN#622 clears MURTBEK/MPLCBEK. Ack would be MPLCBEK=0 but ordering is not proven. " + Ev),
            // PC mode: ladder sets MHAZIR 59.07 when weighing is done; the mixer door (MMIX1AC, MAIN#540) opens only after the PC writes MBOSALT D623=1 (_504M, MAIN#539/560). Ladder clears D623 afterwards; BatchSignals has no ack for it.
            new("APPROVE_DISCHARGE", "تصديق التفريغ (فتح باب الخلاط)", "MBOSALT", 1, S(BatchState.Started, BatchState.Running, BatchState.Waiting, BatchState.Discharged), null, 0, 0, CommandStatus.NeedsOnsiteVerification,
                "MAIN#539 MBOSALT==1 sets _504M; MAIN#540 MMIX1AC requires _504M; MAIN#560 clears D623; MHAZIR 59.07 = ready for discharge approval (SYSBIT BOSALTIM_ONAYI). " + Ev),
            new("MIXER_START", "تشغيل الخلاط", "MMIXSTR", 1, S(), null, 0, 0, CommandStatus.OutOfService, "Mixer runs automatically from the PLC ladder; no ladder reader for this word — not a PC command."),
            new("MIXER_STOP", "إيقاف الخلاط", "MMIXSTP", 1, S(), null, 0, 0, CommandStatus.OutOfService, "Mixer runs automatically from the PLC ladder; no ladder reader for this word — not a PC command."),
            new("MIXER_RESET", "إعادة ضبط الخلاط", "MMIXRES", 1, S(), null, 0, 0, CommandStatus.OutOfService, "Mixer runs automatically from the PLC ladder; no ladder reader for this word — not a PC command."),
        };
        foreach (var c in list)
        {
            if (!cat.TryGet(c.TagName, out var tag)) throw new InvalidOperationException($"Command {c.CommandId}: tag {c.TagName} missing from the 04T catalog");
            if (c.AckSignal is not null && !cat.TryGet(c.AckSignal, out _)) throw new InvalidOperationException($"Command {c.CommandId}: ack {c.AckSignal} missing");
            if (c.Status == CommandStatus.Commissioned) throw new InvalidOperationException("No command may be Commissioned in code; commissioning is a signed site process.");
            _ = tag;
        }
        return new CommandRegistry(list);
    }
}


/// <summary>Fail-closed stand-in for hardware: no write transport exists until a signed commissioning process adds one.</summary>
public sealed class UnavailableLiveCommandExecutor : IPlcCommandExecutor
{
    public PlcMode Mode => PlcMode.Commissioned;
    public Task SendAsync(PlcCommandDefinition command, CancellationToken ct = default)
    {
        PhysicalPlcGuard.RejectUnverifiedCommand(command.CommandId, VerificationStatus.Candidate);
        return Task.CompletedTask;
    }
}

public sealed class PlcCommandCoordinator(CommandRegistry registry, IPlcCommandExecutor executor, ICommandAudit audit,
    Func<BatchState> currentState, Func<CancellationToken, Task<BatchSignals>> readSignals, Func<CancellationToken, Task> pollDelay,
    Func<DateTimeOffset>? clock = null, Func<bool>? liveAuthorized = null, Func<bool>? liveLinkFresh = null)
{
    private readonly Func<DateTimeOffset> _now = clock ?? (() => DateTimeOffset.UtcNow);
    private string DataMode => executor.Mode == PlcMode.Simulator ? "SIMULATOR" : "LIVE";

    public static long SignalValue(BatchSignals s, string name) => name switch
    {
        "MSTART" => s.MStart ? 1 : 0, "MPLCBAS" => s.MPlcBas ? 1 : 0, "MPLCBEK" => s.MPlcBek ? 1 : 0, "MURTBIT" => s.MUrtBit ? 1 : 0,
        "MURTSON" => s.MUrtSon ? 1 : 0, "MUPDATE" => s.MUpdate ? 1 : 0, "MURTBAS" => s.StartRequestWord, "MURTBEK" => s.HoldWord, "MURTRES" => s.ResetWord,
        _ => throw new InvalidOperationException("Unsupported acknowledgement signal " + name)
    };

    /// <summary>Validates, sends exactly once, waits for the PLC acknowledgement. Never retries: a timeout is an UNKNOWN outcome.</summary>
    public async Task<CommandReceipt> RequestAsync(OperatorIdentity who, string commandId, string idempotencyKey, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(idempotencyKey)) throw new ArgumentException("idempotency key required", nameof(idempotencyKey));
        var prior = audit.Find(idempotencyKey);
        if (prior is not null) return prior with { WasDuplicate = true };   // never resend

        var at = _now();
        CommandReceipt Reject(PlcCommandDefinition? d, string why)
        {
            audit.Reject(idempotencyKey, d, who, DataMode, why, at);
            return new(idempotencyKey, commandId, CommandOutcome.Rejected, why, false, DataMode, at);
        }
        if (!registry.TryGet(commandId, out var def)) return Reject(null, "unknown command (no free-form addresses are accepted)");
        if (def.Status == CommandStatus.OutOfService) return Reject(def, "command is out of service");
        bool engineerAuthorized = executor.Mode == PlcMode.Commissioned && liveAuthorized is not null && liveAuthorized();
        if (executor.Mode == PlcMode.ReadOnly) return Reject(def, "gateway is read-only");
        if (executor.Mode == PlcMode.Commissioned && liveLinkFresh is not null && !liveLinkFresh())
            return Reject(def, "live PLC link is not Fresh; no command was sent");
        if (def.AckSignal is null && !engineerAuthorized) return Reject(def, "no proven PLC acknowledgement for this command; NEEDS_ONSITE_VERIFICATION");
        if (executor.Mode == PlcMode.Commissioned && !(liveAuthorized is not null ? engineerAuthorized : def.Status == CommandStatus.Commissioned))
            return Reject(def, liveAuthorized is not null ? "controller not authorized for live control by an engineer" : $"command status {def.Status} is not commissioned for live hardware");
        bool roleOk = executor.Mode == PlcMode.Commissioned ? who.Has("Engineer") : who.Has("Engineer") || who.Has("Operator");
        if (!roleOk) return Reject(def, "operator role not permitted for this command");
        var st = currentState();
        if (st == BatchState.UnknownUntilReconciled) return Reject(def, "batch state unknown; reconcile with a fresh PLC reading first");
        if (!def.AllowedStates.Contains(st)) return Reject(def, "لا يمكن تنفيذ هذا الأمر الآن، فحالة المجبل: " + (st switch { BatchState.Idle => "متوقف", BatchState.StartRequested => "بانتظار البدء", BatchState.Started or BatchState.Running => "يعمل", BatchState.Waiting => "بانتظار", _ => "غير مؤكدة" }));

        try { audit.Begin(idempotencyKey, def, who, DataMode, st.ToString(), at); }
        catch (Exception e) { return new(idempotencyKey, commandId, CommandOutcome.Failed, "audit refused: " + e.Message, false, DataMode, at); }
        try { await executor.SendAsync(def, ct); }
        catch (TimeoutException e)
        {
            var m = "لم يرد الـPLC على أمر الكتابة، وقد يكون نُفّذ. انظر إلى المجبل قبل إعادة الإرسال. " + e.Message;
            audit.Complete(idempotencyKey, CommandOutcome.TimeoutUnknown, m, st.ToString(), _now());
            return new(idempotencyKey, commandId, CommandOutcome.TimeoutUnknown, m, false, DataMode, _now());
        }
        catch (Exception e)
        {
            audit.Complete(idempotencyKey, CommandOutcome.Failed, "send failed before reaching the PLC: " + e.Message, st.ToString(), _now());
            return new(idempotencyKey, commandId, CommandOutcome.Failed, "send failed: " + e.Message, false, DataMode, _now());
        }
        if (def.AckSignal is null)
        {
            const string m = "أُرسل الأمر مرة واحدة وردّ PLC بقبول الكتابة؛ لا توجد إشارة تأكيد مثبتة في Ladder 04T — تحقق من الأثر ميدانيًا.";
            audit.Complete(idempotencyKey, CommandOutcome.SentUnverified, m, st.ToString(), _now());
            return new(idempotencyKey, commandId, CommandOutcome.SentUnverified, m, false, DataMode, _now());
        }
        for (int i = 0; i <= def.AckTimeoutTicks; i++)
        {
            var sig = await readSignals(ct);
            if (sig.Quality is SignalQuality.Fresh or SignalQuality.Simulator && SignalValue(sig, def.AckSignal) == def.AckValue)
            {
                audit.Complete(idempotencyKey, CommandOutcome.Acknowledged, $"{def.AckSignal}={def.AckValue} observed", currentState().ToString(), _now());
                return new(idempotencyKey, commandId, CommandOutcome.Acknowledged, $"{def.AckSignal}={def.AckValue} observed", false, DataMode, _now());
            }
            await pollDelay(ct);
        }
        const string why = "لم يصل تأكيد من الـPLC، وقد يكون الأمر نُفّذ. انظر إلى المجبل قبل إعادة المحاولة.";
        audit.Complete(idempotencyKey, CommandOutcome.TimeoutUnknown, why, currentState().ToString(), _now());
        return new(idempotencyKey, commandId, CommandOutcome.TimeoutUnknown, why, false, DataMode, _now());
    }
}
