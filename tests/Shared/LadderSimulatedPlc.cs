using Propeton.Domain;

namespace Propeton.Infrastructure.Plc;

/// <summary>
/// Scenario knobs for <see cref="LadderSimulatedPlc"/>. Tick-based; no real time.
/// MixerFeedback models the mixer-door-closed input (_43I / IMX1OF) that MMIX1RES needs in 04T (MAIN#576):
/// with the mixer cancelled the as-built bypass is UNKNOWN, so false shows what happens without it (MURTBIT never sets).
/// </summary>
public sealed record LadderScenario(int StartDelayTicks = 1, int RunTicks = 6, int WaitAtTick = -1, int WaitTicks = 0, int DischargeTicks = 3,
    int UpdatePulseTicks = 5, bool MixerFeedback = true, int MixerResetTicks = 2, bool AutoResetAfterEnd = true, int ResetRequestDelayTicks = 2,
    int ClearDelayTicks = 1, bool SequentialProduction = true);

/// <summary>
/// Deterministic simulator of the batch handshake as the PI150-04T ladder performs it (artifacts/PI15004_LADDER_TRACE.md):
/// D576=1 -> 59.01 MSTART (MAIN#619) -> 59.02 MPLCBAS (#326) -> optional 59.03 wait (#621/#622) -> 59.00 MURTSON + _494M (#545)
/// -> 59.04 MURTBIT when MMIX1RES (#582) -> PC writes D578=1 (MURTRES, #21) -> MGENRES (#546) -> T0046 0.8 s -> clear D576.. and 59.00-59.04 (#47);
/// with D605=1 (MSURT, #22) the reset also raises 59.05 MUPDATE for 5.0 s (#23-#25).
/// Never connects to hardware. The PC's reset request is a SIMULATOR stand-in (AutoResetAfterEnd), not a proven Probeton behaviour.
/// </summary>
public sealed class LadderSimulatedPlc : ITagReader
{
    private readonly TagCatalog _catalog;
    private readonly LadderScenario _sc;
    private readonly Dictionary<string, long> _mem = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, long> _lastRead = new(StringComparer.OrdinalIgnoreCase);
    private int _ticks;          // ticks since start request accepted
    private int _waitLeft;
    private int _endTicks;       // ticks since MURTSON
    private int _mixerTicks;     // ticks since _494M
    private int _genTicks;       // ticks since MGENRES
    private int _updTicks;
    private bool _s494, _resetting;
    private bool _linkUp = true;
    public PlcMode Mode => PlcMode.Simulator;
    public int Ticks => _ticks;

    public LadderSimulatedPlc(TagCatalog catalog, LadderScenario? scenario = null)
    {
        _catalog = catalog; _sc = scenario ?? new LadderScenario();
        foreach (var n in BatchSignalReader.TagNames.Append("MSURT")) _mem[n] = 0;
    }

    /// <summary>Simulator control only (stands in for the operator/PC). Not a PLC write path.</summary>
    public void RequestStart() { _mem["MURTBAS"] = 1; if (_sc.SequentialProduction) _mem["MSURT"] = 1; }
    /// <summary>Simulator stand-in for the PC's MURTRES=1 reset/next-batch request.</summary>
    public void RequestReset() { _mem["MURTRES"] = 1; }
    /// <summary>Simulator input path used by <see cref="SimulatorCommandExecutor"/>: only the PC-owned words are accepted.</summary>
    public void ApplyPcInput(string tag, long value)
    {
        if (tag is not ("MURTBAS" or "MURTRES" or "MURTBEK" or "MSURT" or "MBEKLE" or "MBEKCOZ")) throw new InvalidOperationException("Simulator accepts PC input only for PC-owned words: " + tag);
        _mem[tag] = value;
    }
    public void SetLink(bool up) => _linkUp = up;
    public void ResetAll()
    {
        foreach (var k in _mem.Keys.ToList()) _mem[k] = 0;
        _ticks = _waitLeft = _endTicks = _mixerTicks = _genTicks = _updTicks = 0; _s494 = _resetting = false;
    }

    /// <summary>Advance one scan of the simulated ladder.</summary>
    public void Tick()
    {
        if (_mem["MURTBAS"] == 1 && _mem["MURTSON"] == 0 && !_resetting)
        {
            _ticks++;
            _mem["MSTART"] = 1;                                                    // MAIN#619
            if (_ticks > _sc.StartDelayTicks) _mem["MPLCBAS"] = 1;                 // MAIN#326
            if (_sc.WaitAtTick > 0 && _ticks == _sc.WaitAtTick) { _mem["MURTBEK"] = 1; _mem["MPLCBEK"] = 1; _waitLeft = _sc.WaitTicks; }
            if (_waitLeft > 0) { _waitLeft--; if (_waitLeft == 0) { _mem["MURTBEK"] = 0; _mem["MPLCBEK"] = 0; } }
            int done = _sc.StartDelayTicks + _sc.RunTicks + Math.Max(0, _sc.WaitTicks) + _sc.DischargeTicks;
            if (_waitLeft == 0 && _ticks >= done) { _mem["MURTSON"] = 1; _s494 = true; _endTicks = 0; _mixerTicks = 0; }   // MAIN#545
        }
        if (_s494 && _mem["MURTBIT"] == 0 && _sc.MixerFeedback && ++_mixerTicks >= _sc.MixerResetTicks) _mem["MURTBIT"] = 1;      // MAIN#582 needs MMIX1RES
        if (_mem["MURTSON"] == 1 && !_resetting)
        {
            _endTicks++;
            if (_sc.AutoResetAfterEnd && _endTicks >= _sc.ResetRequestDelayTicks) _mem["MURTRES"] = 1;
        }
        if (_mem["MURTRES"] == 1 && !_resetting)                                   // MAIN#21 -> #546 MGENRES -> T0046
        {
            _resetting = true; _genTicks = 0;
            if (_mem["MSURT"] == 1) { _mem["MUPDATE"] = 1; _updTicks = 0; }        // MAIN#23
        }
        if (_resetting && ++_genTicks > _sc.ClearDelayTicks)                       // MAIN#47 after T0046
        {
            foreach (var n in new[] { "MURTBAS", "MURTBEK", "MURTRES", "MSTART", "MPLCBAS", "MPLCBEK", "MURTBIT", "MURTSON" })
                if (_mem.ContainsKey(n)) _mem[n] = 0;
            _ticks = _waitLeft = _endTicks = _mixerTicks = 0; _s494 = _resetting = false;
        }
        if (_mem["MUPDATE"] == 1 && ++_updTicks > _sc.UpdatePulseTicks) _mem["MUPDATE"] = 0;   // T0047 5.0 s, MAIN#24-25
    }

    public Task<IReadOnlyDictionary<string, TagValue>> ReadAsync(IReadOnlyCollection<string> tagNames, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var now = DateTimeOffset.UtcNow;
        var res = new Dictionary<string, TagValue>(StringComparer.OrdinalIgnoreCase);
        foreach (var n in tagNames)
        {
            if (!_catalog.TryGet(n, out _)) throw new KeyNotFoundException("Unknown PLC tag: " + n);
            long v = _mem.TryGetValue(n, out var cur) ? cur : 0;
            if (_linkUp) _lastRead[n] = v;
            res[n] = new TagValue(n, _linkUp ? v : (_lastRead.TryGetValue(n, out var old) ? old : 0),
                _linkUp ? SignalQuality.Simulator : SignalQuality.Stale, now);
        }
        return Task.FromResult<IReadOnlyDictionary<string, TagValue>>(res);
    }
}

/// <summary>Writes only into the deterministic ladder simulator.</summary>
public sealed class SimulatorCommandExecutor(LadderSimulatedPlc plc) : IPlcCommandExecutor
{
    public PlcMode Mode => PlcMode.Simulator;
    public Task SendAsync(PlcCommandDefinition command, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        plc.ApplyPcInput(command.TagName, command.Value);
        return Task.CompletedTask;
    }
}
