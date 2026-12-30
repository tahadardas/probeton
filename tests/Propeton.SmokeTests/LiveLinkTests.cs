using Propeton.Domain;
using Propeton.Infrastructure.Diagnostics;
using Propeton.Infrastructure.Database;
using Propeton.Infrastructure.Plc;
using Propeton.TestSupport;

public static class LiveLinkTests
{
    public static async Task RunAsync(Action<bool, string> check, TagCatalog cat)
    {
        var reg = CommandRegistry.Build(cat); var allowed = PlcLink.AllowedWrites(reg, cat);
        string w = HostLink.BuildWriteDm(0, 576, 1);
        check(w == OmronHostLinkCodec.AddFcs("@00WD05760001") && w.Length == 17, "Live: WD frame layout and FCS");
        check(allowed.Contains((576, 1)) && allowed.Contains((578, 1)) && !allowed.Any(a => a.Word is 589 or 590 or 585), "Live: writable set = registry commands only; mixer words excluded");
        check(HostLink.IsAllowedWriteFrame(w, allowed, out _), "Live: registered command frame is allowed");
        check(!HostLink.IsAllowedWriteFrame(HostLink.BuildWriteDm(0, 576, 2), allowed, out _), "Live: wrong value for a registered word is refused");
        check(!HostLink.IsAllowedWriteFrame(HostLink.BuildWriteDm(0, 100, 1), allowed, out _), "Live: arbitrary address is refused");
        check(!HostLink.IsAllowedWriteFrame(HostLink.BuildWriteDm(0, 589, 1), allowed, out _), "Live: mixer word is refused");

        // ---- receiving a reply has a limit even when the driver call never returns ----
        {
            var ok = new Queue<char>("@00RD00*\r"); var text = new System.Text.StringBuilder();
            await SerialTransportFactory.ReceiveAsync(() => ok.Count, () => ok.Dequeue(), text, TimeSpan.FromMilliseconds(500));
            check(text.ToString() == "@00RD00*\r", "Serial: a complete reply is returned");
            bool silent = false; try { await SerialTransportFactory.ReceiveAsync(() => 0, () => 0, new System.Text.StringBuilder(), TimeSpan.FromMilliseconds(200)); }
            catch (TimeoutException e) { silent = e is not SerialHungException; }
            check(silent, "Serial: a silent PLC is an ordinary timeout");
            using var release = new ManualResetEventSlim(); var sw = System.Diagnostics.Stopwatch.StartNew(); bool hung = false;
            var call = SerialTransportFactory.ReceiveAsync(() => { release.Wait(TimeSpan.FromSeconds(30)); return 0; }, () => 0, new System.Text.StringBuilder(), TimeSpan.FromMilliseconds(200));
            try { await call; } catch (SerialHungException) { hung = true; }
            check(hung && sw.Elapsed < TimeSpan.FromSeconds(5), "Serial: a driver that never returns is given up on (" + sw.ElapsedMilliseconds + " ms)");
            release.Set();
        }

        var fake = new FakeHostLinkPlc(); var g = SerialTransportFactory.Wrap(fake, allowed);
        bool blocked = false; try { await g.ExchangeAsync(HostLink.BuildWriteDm(0, 100, 1), TimeSpan.FromSeconds(1)); } catch (InvalidOperationException) { blocked = true; }
        check(blocked && fake.Frames.Count == 0, "Live: guard stops an unregistered write before it reaches the wire");
        check(PlcTimeSync.ToWord(20m, 10, out _) == 200 && PlcTimeSync.ToWord(18m, 10, out _) == 180 && PlcTimeSync.ToWord(2m, 10, out _) == 20, "Time: seconds -> plain binary words (0.1 s units)");
        check(PlcTimeSync.FromWord(180, 10) == 18m && PlcTimeSync.FromWord(20000, 10) is null && PlcTimeSync.ToWord(1000m, 10, out var te) is null && te is not null, "Time: decode, and values above 9999 rejected");
        check(PlcTimeTable.Derived.Count == 9 && PlcTimeTable.All.Count == 75 && PlcTimeTable.All.Select(x => x.Word).Distinct().Count() == 75 && PlcTimeTable.All.All(x => SettingsCatalog.Find(x.Key) is not null), "Time: 75 PLC time words, each an editable setting");
        var tf = new FakeHostLinkPlc(); var tg = SerialTransportFactory.Wrap(tf, allowed);
        await tg.ExchangeAsync(HostLink.BuildWriteDm(0, 208, 200), TimeSpan.FromSeconds(1));
        bool badVal = false, badWord = false;
        try { await tg.ExchangeAsync(HostLink.BuildWriteDm(0, 208, 10000), TimeSpan.FromSeconds(1)); } catch (InvalidOperationException) { badVal = true; }
        try { await tg.ExchangeAsync(HostLink.BuildWriteDm(0, 283, 1), TimeSpan.FromSeconds(1)); } catch (InvalidOperationException) { badWord = true; }
        check(tf.Frames.Count == 1 && badVal && badWord, "Time: guard allows D208..D282 up to 9999; 10000 and D283 refused");
        {
            var fcat = TagCatalog.LoadEmbedded();
            check(PlcFaultRules.Tags.All(n => fcat.TryGet(n, out _)), "Faults: every fault tag exists in the catalog");
            var bits = PlcFaultRules.Tags.ToDictionary(n => n, _ => false); bits["ISYSOK"] = true; bits["IMXUCGN"] = true;
            check(PlcFaultRules.Evaluate(bits, true, false).Count == 0, "Faults: healthy plant -> no alarm");
            bits["TR_WB1"] = true; bits["IKMPFLT"] = true; bits["ISYSOK"] = false; bits["GEN_ARZ"] = true;
            var f = PlcFaultRules.Evaluate(bits, true, false);
            check(f.Count(x => x.Severity == Severity.Critical) == 2 && f.Any(x => x.Code == "PLC_TR_WB1" && x.Title.Contains("سير الوزن")) && !f.Any(x => x.Code is "PLC_ISYSOK" or "PLC_GEN_ARZ"), "Faults: thermal + air pressure critical (Arabic), no duplicate generic alarms");
            bits = PlcFaultRules.Tags.ToDictionary(n => n, _ => false); bits["ISYSOK"] = true; bits["IMXUCGN"] = false;
            check(PlcFaultRules.Evaluate(bits, true, false).Single().Code == "PLC_IMXUCGN" && PlcFaultRules.Evaluate(bits, true, true).Single().Code == "PLC_MIXER_BYPASS_NOT_WIRED" && PlcFaultRules.Evaluate(bits, false, true).Count == 0, "Faults: mixer delta warning / bypass reminder / quiet when idle");
        }
        {
            var t0 = DateTimeOffset.UtcNow; var gw = new Propeton.Infrastructure.Diagnostics.GateWatch();
            IReadOnlyList<DesiredAlarm> none;
            bool[] GG(int open) => Enumerable.Range(0, 4).Select(k => k == open).ToArray();
            // healthy: gate 1 opens, weight rises
            gw.Update(t0, GG(0), 0m, true, out none); gw.Update(t0.AddSeconds(2), GG(0), 20m, true, out none);
            var ok = gw.Update(t0.AddSeconds(8), GG(0), 80m, true, out none);
            check(ok.Count == 0 && none.Count == 0, "GateWatch: gate opens and the scale rises -> no alarm");
            // stuck closed: gate 2 opens, scale flat
            gw.Update(t0.AddSeconds(9), GG(1), 80m, true, out none); gw.Update(t0.AddSeconds(12), GG(1), 80.5m, true, out none);
            var st = gw.Update(t0.AddSeconds(15), GG(1), 81m, true, out none);
            check(none.Count == 1 && none[0].Severity == Severity.Critical && none[0].Code == "PLC_GATE_STUCK_CLOSED_2" && none[0].Title.Contains("بنكر المازار") && st.Count == 1, "GateWatch: gate open 5 s with no weight gain -> critical alarm naming bunker 2");
            check(gw.Update(t0.AddSeconds(17), GG(1), 81m, true, out none).Count == 1 && none.Count == 0, "GateWatch: alarm stays latched but is not raised twice");
            // stuck open: all outputs off, scale keeps rising
            var g2 = new Propeton.Infrastructure.Diagnostics.GateWatch(); var u = t0.AddMinutes(1);
            g2.Update(u, GG(2), 0m, true, out none); g2.Update(u.AddSeconds(1), GG(2), 30m, true, out none); g2.Update(u.AddSeconds(2), GG(-1), 40m, true, out none);
            var lk = g2.Update(u.AddSeconds(5), GG(-1), 60m, true, out none);
            check(lk.Count == 0, "GateWatch: one higher reading is not yet proof of a leak");
            lk = g2.Update(u.AddSeconds(5.5), GG(-1), 75m, true, out none);
            check(none.Count == 1 && none[0].Code == "PLC_GATE_STUCK_OPEN_3" && none[0].Title.Contains("بنكر الفولي"), "GateWatch: weight keeps rising after closing -> stuck-open alarm");
            g2.Update(u.AddSeconds(6), GG(-1), 90m, true, out none);
            check(none.Count == 0, "GateWatch: a confirmed leak is raised once");
            // seen on site: the next gate opened and closed between two polls, so the scale jumped once and then stood still
            var g4 = new Propeton.Infrastructure.Diagnostics.GateWatch();
            g4.Update(u, GG(1), 1400m, true, out none); g4.Update(u.AddSeconds(1), GG(1), 1990m, true, out none); g4.Update(u.AddSeconds(2), GG(-1), 2000m, true, out none);
            var j1 = g4.Update(u.AddSeconds(6), GG(-1), 2722.3m, true, out none);
            var j2 = g4.Update(u.AddSeconds(9), GG(-1), 2723m, true, out none);
            check(j1.Count == 0 && j2.Count == 0, "False alarm: one weight jump between two polls is not a stuck-open gate");
            // illogical numbers never make a notification; the batch asks for 3800 kg of aggregate
            var need = new decimal[] { 1400, 600, 1070, 730 };
            Propeton.Infrastructure.Diagnostics.GateWatch Closed(decimal at) { var g = new Propeton.Infrastructure.Diagnostics.GateWatch(); g.Update(u, GG(-1), 0m, true, out _, need); g.Update(u.AddSeconds(1), GG(0), 100m, true, out _, need); g.Update(u.AddSeconds(2), GG(-1), at, true, out _, need); return g; }
            var w1 = Closed(1400m); w1.Update(u.AddSeconds(5), GG(-1), 1700m, true, out _, need);
            check(w1.Update(u.AddSeconds(6), GG(-1), 2000m, true, out none, need).Count == 0, "False alarm: a rise that stays inside what the batch needs is not a stuck gate");
            var w2 = Closed(3800m); w2.Update(u.AddSeconds(5), GG(-1), 3900m, true, out _, need);
            check(w2.Update(u.AddSeconds(6), GG(-1), 4000m, true, out none, need).Count == 1 && none[0].Code == "PLC_GATE_STUCK_OPEN_1", "GateWatch: flowing past the batch total is still a stuck-open gate");
            var w3 = new Propeton.Infrastructure.Diagnostics.GateWatch(); var noLentil = new decimal[] { 1400, 600, 1070, 0 };
            w3.Update(u, GG(3), 50m, true, out _, noLentil);
            check(w3.Update(u.AddSeconds(6), GG(3), 50m, true, out none, noLentil).Count == 0, "False alarm: a gate of a material set to 0 is not «not delivering»");
            var w4 = new Propeton.Infrastructure.Diagnostics.GateWatch();
            w4.Update(u, GG(0), 3000m, true, out _, need);
            check(w4.Update(u.AddSeconds(6), GG(0), 40m, true, out none, need).Count == 0, "False alarm: the scale emptied between two polls is not a blocked gate");
            var w5 = new Propeton.Infrastructure.Diagnostics.GateWatch();
            w5.Update(u, GG(0), 40m, true, out _, need);
            check(w5.Update(u.AddSeconds(60), GG(0), 40m, true, out none, need).Count == 0, "False alarm: after a gap in the readings the gate is timed again");
            var w6 = new Propeton.Infrastructure.Diagnostics.GateWatch(); bool[] Six(int open) => Enumerable.Range(0, 6).Select(k => k == open).ToArray();
            w6.Update(u, Six(1), 0m, true, out _); w6.Update(u.AddSeconds(1), Six(-1), 100m, true, out _); w6.Update(u.AddSeconds(4), Six(-1), 200m, true, out _);
            check(w6.Update(u.AddSeconds(5), Six(4), 300m, true, out none).Count == 0, "False alarm: gate output 5 or 6 explains a rising scale");
            var g3 = new Propeton.Infrastructure.Diagnostics.GateWatch();
            g3.Update(u, GG(0), 0m, true, out none); g3.Update(u.AddSeconds(1), GG(0), 30m, true, out none); g3.Update(u.AddSeconds(2), GG(-1), 33m, true, out none);
            check(g3.Update(u.AddSeconds(6), GG(-1), 36m, true, out none).Count == 0, "GateWatch: small settling after close is not an alarm");
            check(g3.Update(u.AddSeconds(7), GG(1), 0m, false, out none).Count == 0, "GateWatch: idle PLC -> silent");
        }
        check(HostLink.IsAllowedWriteFrame(HostLink.BuildWriteDm(0, 623, 1), allowed, out _) && !HostLink.IsAllowedWriteFrame(HostLink.BuildWriteDm(0, 623, 2), allowed, out _), "Discharge: guard allows MBOSALT D623=1 only");

        PlcLink Make(FakeHostLinkPlc f, bool writes = true) => new(new SerialSettings("COM9", 19200, 'E', 7, 2), 0, TimeSpan.FromSeconds(1), cat, reg, writes, (s, a) => SerialTransportFactory.Wrap(f, a));
        var link = Make(fake);
        var t = await link.TestAsync();
        check(t.Ok && t.Word == 0, "Live: connection test reads D576 with valid FCS/EndCode");
        var vals = await link.Reader.ReadAsync(new[] { "MURTBAS", "MSTART" });
        check(vals["MURTBAS"].Quality == SignalQuality.Fresh && vals["MSTART"].Value == 0, "Live: reader returns Fresh values from the wire");

        // ---- live stage map ----
        check(StageMap.AllBits.All(n => cat.TryGet(n, out var t) && t.Address.Area == PlcArea.Cio && t.Address.IsBit && t.Address.Word is >= 72 and <= 75), "Stage map: every stage output is a CIO 72-75 bit present in the catalog");
        check(StageMap.AllWeightTags.All(n => cat.TryGet(n, out var t) && t.Address.Area == PlcArea.Dm && t.Address.Word is >= 128 and <= 141), "Stage map: measured weights are D0-D13 words present in the catalog");
        // ---- fast read: weights + stage outputs are fetched in a few block frames, not one frame per word ----
        var fastPlc = new FakeHostLinkPlc(); var fastLink = Make(fastPlc);
        int before = fastLink.Reader.Exchanges;
        var fastVals = await fastLink.Reader.ReadAsync(StageMap.AllBits.Concat(StageMap.AllWeightTags).ToArray());
        int used = fastLink.Reader.Exchanges - before;
        check(used <= 3 && fastVals.Values.All(v => v.Quality == SignalQuality.Fresh), $"Live: all stage bits + D0-D13 weights read in {used} frame(s) (<=3), all Fresh");
        // ---- plant health (read-only diagnostics) ----
        check(PlantLayout.Tags.All(n => cat.TryGet(n, out _)), "Health: every diagnostic tag exists in the catalog");
        check(LadderFacts.NeverRaised.Contains("GBESKAY") && LadderFacts.NoProducer.Contains("GWB1KAY"), "Health: ladder facts know the disabled belt-slip protection and flags nobody raises");
        {
            var ev = new PlantHealthEvaluator(); var t0 = DateTimeOffset.UtcNow;
            IReadOnlyDictionary<string, TagValue> V(params (string n, long v)[] x) { var d = PlantLayout.Tags.ToDictionary(n => n, n => new TagValue(n, 0, SignalQuality.Fresh, t0), StringComparer.OrdinalIgnoreCase); foreach (var (n, v) in x) d[n] = new TagValue(n, v, SignalQuality.Fresh, t0); return d; }
            ComponentStatus Get(HealthReport r, string id) => r.Components.First(c => c.Def.Id == id);
            check(Get(ev.Evaluate(V(), null, t0), "estop").State == Health.Off, "Health: idle plant is Off, not a fault");
            check(Get(ev.Evaluate(V(("GACIL", 1)), null, t0), "estop").State == Health.Fault, "Health: ladder alarm flag => Fault");
            ev = new PlantHealthEvaluator();
            ev.Evaluate(V(("QBESLST", 1)), null, t0);
            check(Get(ev.Evaluate(V(("QBESLST", 1)), null, t0.AddSeconds(2)), "bes").State == Health.Active, "Health: belt command ON, within grace => Active");
            check(Get(ev.Evaluate(V(("QBESLST", 1)), null, t0.AddSeconds(9)), "bes").State == Health.Warning, "Health: belt command ON without IBESLOK feedback => Warning");
            check(Get(ev.Evaluate(V(("QBESLST", 1), ("IBESLOK", 1)), null, t0.AddSeconds(10)), "bes").State == Health.Ok, "Health: belt command + feedback => Ok");
            ev = new PlantHealthEvaluator();
            ev.Evaluate(V(("QAG11AC", 1), ("AGR1LCR", 100)), null, t0);
            check(Get(ev.Evaluate(V(("QAG11AC", 1), ("AGR1LCR", 160)), null, t0.AddSeconds(7)), "agg1").State != Health.Warning, "Health: bin gate open and weight rising => no warning");
            check(Get(ev.Evaluate(V(("QAG11AC", 1), ("AGR1LCR", 160)), null, t0.AddSeconds(18)), "agg1").State == Health.Warning, "Health: bin gate open but weight stuck => Warning");
            var lost = ev.Evaluate(new Dictionary<string, TagValue>(), null, t0);
            check(lost.Components.All(c => c.State == Health.Unknown), "Health: no PLC data => Unknown, never a false Fault");
        }
        // ---- overweight guard ----
        {
            { var tolGuard = new OverweightGuard { PauseOver = 20, AlarmOver = 50, ToleranceKg = k => k.StartsWith("AGG") ? 150 : k.StartsWith("CEM") ? 10 : k == "WAT" ? 5 : 0 }; var nn = new HashSet<string>();
              OverInput[] mk(decimal ag, decimal ce, decimal wa) => new[] { new OverInput("AGG3", "ركام 3", 750, ag, true), new OverInput("CEM1", "سمنت 1", 100, ce, true), new OverInput("WAT", "ماء", 150, wa, true) };
              tolGuard.Evaluate(true, mk(0, 0, 0), nn);
              tolGuard.Evaluate(true, mk(828, 108, 154), nn); var s2 = tolGuard.Evaluate(true, mk(828, 108, 154), nn);
              check(s2.Level == OverLevel.None, "Guard: per-material tolerance (aggregate +78 kg of 150, cement +8 of 10, water +4 of 5) does not pause");
              tolGuard.Evaluate(true, mk(828, 112, 156), nn); var s3 = tolGuard.Evaluate(true, mk(828, 112, 156), nn);
              check(s3.Level == OverLevel.Pause && s3.Items.Select(x => x.Key).OrderBy(x => x).SequenceEqual(new[] { "CEM1", "WAT" }), "Guard: cement +12 and water +6 pause while aggregate within its 150 kg"); }
            var og = new OverweightGuard(); var none = new HashSet<string>(); var gate1 = new HashSet<string> { "QAG11AC" };
            OverInput In(string k, decimal req, decimal mea) => new(k, "رمل", req, mea, true);
            check(og.Evaluate(false, new[] { In("AGG1", 1000, 5000) }, none).Level == OverLevel.None, "Over: idle plant never alarms");
            og.Reset();
            check(og.Evaluate(true, new[] { In("AGG1", 1000, 700) }, none).Level == OverLevel.None, "Over: below target is fine");
            check(og.Evaluate(true, new[] { In("AGG1", 1000, 1006) }, none).Level == OverLevel.None, "Over: normal +6 kg end overshoot does not pause");
            check(og.Evaluate(true, new[] { In("AGG1", 1000, 1030) }, none).Level == OverLevel.None, "Over: one over-threshold sample is debounced");
            var p1 = og.Evaluate(true, new[] { In("AGG1", 1000, 1032) }, gate1);
            check(p1.Level == OverLevel.Pause && p1.Escalated && p1.Items[0].OpenOutputs.Contains("QAG11AC"), "Over: +20 kg for two samples => Pause, names the open gate output");
            check(!og.Evaluate(true, new[] { In("AGG1", 1000, 1040) }, gate1).Escalated, "Over: staying at Pause level does not re-escalate");
            var a0 = og.Evaluate(true, new[] { In("AGG1", 1000, 1055) }, none); var a1 = og.Evaluate(true, new[] { In("AGG1", 1000, 1090) }, none);
            check(a0.Escalated && a1.Level == OverLevel.Alarm && a1.Items[0].Over == 90 && a1.Items[0].OpenOutputs.Count == 0 && a1.Items[0].Diagnosis.Contains("عالقة"), "Over: +50 kg => Alarm; closed output + rising weight => stuck-gate diagnosis");
            check(og.Evaluate(true, new[] { In("AGG1", 1000, 700) }, none).Level == OverLevel.Alarm, "Over: alarm stays latched even if the reading drops");
            og.Acknowledge();
            check(og.Evaluate(true, new[] { In("AGG1", 1000, 1100), In("AGG2", 500, 480) }, none).Level == OverLevel.None, "Over: acknowledged material does not re-alarm while still over");
            og.Reset();
            check(og.Evaluate(true, new[] { In("AGG3", 0, 400) }, none).Level == OverLevel.None, "Over: stale words from the previous batch are ignored at arming");
            og.Reset(); og.Evaluate(true, new[] { new OverInput("AGG4", "عدسي", 0, 60, true) }, none); var unused = og.Evaluate(true, new[] { new OverInput("AGG4", "عدسي", 0, 70, true) }, none);
            check(unused.Level == OverLevel.None, "Over: a bin already over at arming is stale (not a new fault)");
            og.Reset(); og.Evaluate(true, new[] { In("AGG4", 0, 0) }, none); og.Evaluate(true, new[] { In("AGG4", 0, 60) }, none);
            check(og.Evaluate(true, new[] { In("AGG4", 0, 75) }, none).Level == OverLevel.Alarm, "Over: unused bin (target 0) pouring material raises the alarm");
            og.Reset(); og.Evaluate(true, new[] { new OverInput("AGG1", "رمل", 1000, 1000, true) }, none);
            check(og.Evaluate(true, new[] { new OverInput("AGG1", "رمل", 1000, 1500, false) }, none).Level == OverLevel.None, "Over: stale/unverified readings never alarm");
        }
        // ---- consumption recorder + reports ----
        var cr = new ConsumptionRecorder(); var tnow = DateTimeOffset.UtcNow;
        IReadOnlyDictionary<string, TagValue> Lv(int ag, int cm, int su, int kt) => new Dictionary<string, TagValue>(StringComparer.OrdinalIgnoreCase)
        { ["AG1OLC"] = new("AG1OLC", ag, SignalQuality.Fresh, tnow), ["CM1OLC"] = new("CM1OLC", cm, SignalQuality.Fresh, tnow), ["SU1OLC"] = new("SU1OLC", su, SignalQuality.Fresh, tnow), ["KT1OLC"] = new("KT1OLC", kt, SignalQuality.Fresh, tnow) };
        var bctx = new BatchContext(5, 1, "C25 test", 1.5m, "زبون", "موقع", "T1", "سائق", "7", new decimal[] { 150, 0, 0, 0 }, new decimal[] { 75, 0, 0, 0 }, 30, 1);
        cr.Observe(BatchState.Idle, Lv(0, 0, 0, 0), tnow, () => bctx, 1);
        cr.Observe(BatchState.Running, Lv(100, 0, 0, 0), tnow, () => bctx, 1); cr.Observe(BatchState.Running, Lv(152, 76, 30, 1), tnow, () => bctx, 1); cr.Observe(BatchState.Running, Lv(0, 76, 30, 1), tnow, () => bctx, 1);
        var done = cr.Observe(BatchState.Discharged, Lv(0, 0, 0, 0), tnow, () => bctx, 1);
        check(done is not null && done.Actual("AGG") == 152 && done.Actual("CEM") == 76 && done.Actual("WAT") == 30 && done.Actual("ADD") == 1 && done.Target("AGG") == 150 && done.Status == "COMPLETE", "Report: recorder keeps the peak of each weighing word and finishes on MURTBIT");
        check(cr.Observe(BatchState.Ended, Lv(0, 0, 0, 0), tnow, () => bctx, 1) is null, "Report: a finished batch is recorded only once");
        var cr2 = new ConsumptionRecorder(); cr2.Observe(BatchState.Idle, Lv(0, 0, 0, 0), tnow, () => null, 1); cr2.Observe(BatchState.Running, Lv(40, 0, 0, 0), tnow, () => null, 1);
        var part = cr2.Observe(BatchState.Idle, Lv(0, 0, 0, 0), tnow, () => null, 1);
        check(part is { Status: "INCOMPLETE_PANEL" } && part.Actual("AGG") == 40, "Report: batch aborted back to Idle is kept as INCOMPLETE (panel-started: no targets)");
        // ---- multi-cycle run (D31 = N): the ladder's run totals (*TOP) are split into one record per cycle ----
        {
            var mtm = DateTimeOffset.UtcNow;
            IReadOnlyDictionary<string, TagValue> Mv(int ag, int cm, int su, int mx) => new Dictionary<string, TagValue>(StringComparer.OrdinalIgnoreCase)
            { ["AG1TOP"] = new("AG1TOP", ag, SignalQuality.Fresh, mtm), ["CM1TOP"] = new("CM1TOP", cm, SignalQuality.Fresh, mtm), ["SU1TOP"] = new("SU1TOP", su, SignalQuality.Fresh, mtm), ["MXPER"] = new("MXPER", mx, SignalQuality.Fresh, mtm) };
            var mctx = new BatchContext(9, 1, "C25", 1m, "زبون", "موقع", "T1", "سائق", "7", new decimal[] { 100, 0, 0, 0 }, new decimal[] { 50, 0, 0, 0 }, 20, null, 3);
            var mr = new ConsumptionRecorder();
            mr.ObserveRun(BatchState.Idle, Mv(0, 0, 0, 0), mtm, () => mctx, 1);
            mr.ObserveRun(BatchState.Running, Mv(0, 0, 0, 1), mtm, () => mctx, 1);
            mr.ObserveRun(BatchState.Running, Mv(100, 50, 20, 1), mtm.AddSeconds(30), () => mctx, 1);
            mr.ObserveRun(BatchState.Running, Mv(100, 50, 20, 2), mtm.AddSeconds(40), () => mctx, 1);
            mr.ObserveRun(BatchState.Running, Mv(202, 101, 40, 2), mtm.AddSeconds(70), () => mctx, 1);
            mr.ObserveRun(BatchState.Running, Mv(202, 101, 40, 3), mtm.AddSeconds(80), () => mctx, 1);
            mr.ObserveRun(BatchState.Running, Mv(303, 150, 61, 3), mtm.AddSeconds(110), () => mctx, 1);
            var run = mr.ObserveRun(BatchState.Ended, Mv(303, 150, 61, 3), mtm.AddSeconds(120), () => mctx, 1);
            check(run.Count == 3 && run.Select(x => x.BatchNo).SequenceEqual(new[] { 1, 2, 3 }) && run.All(x => x.Status == "COMPLETE" && x.VolumeM3 == 1m && x.Target("AGG") == 100),
                "Cycles: a 3-cycle run is stored as 3 batch records (numbers 1..3, per-cycle volume and targets)");
            check(run.Select(x => x.Actual("AGG")).SequenceEqual(new[] { 100m, 102m, 101m }) && run.Select(x => x.Actual("CEM")).SequenceEqual(new[] { 50m, 51m, 49m }) && run.Select(x => x.Actual("WAT")).SequenceEqual(new[] { 20m, 20m, 21m }),
                "Cycles: each rise of the ladder run total is that cycle's own weight (exact per-cycle consumption)");
            check(run[0].EndedUtc == run[1].StartedUtc && run[1].EndedUtc == run[2].StartedUtc && run[0].StartedUtc < run[0].EndedUtc, "Cycles: cycle times follow the PLC cycle counter");
            check(ConsumptionRecorder.Combine(run).Actual("AGG") == 303 && ConsumptionRecorder.Combine(run).VolumeM3 == 3m && mr.ObserveRun(BatchState.Ended, Mv(303, 150, 61, 3), mtm, () => mctx, 1).Count == 0, "Cycles: combined run total is exact and a finished run is recorded only once");
            // the plant case: the first batch of sand is already in the total at the first reading (screen 6680, report said 5364)
            {
                var five = mctx with { Cycles = 5 }; int[] sand = { 1316, 1340, 1345, 1340, 1339 };
                List<decimal> Sand(IReadOnlyList<ConsumptionRecord> r) => r.Select(x => x.Actual("AGG")).ToList();
                IReadOnlyList<ConsumptionRecord> Run5(ConsumptionRecorder rec, int stale, bool cleared)
                {
                    int sum = 0; if (stale > 0) rec.ObserveRun(BatchState.Running, Mv(stale, 0, 0, 1), mtm, () => five, 1);
                    if (cleared) rec.ObserveRun(BatchState.Running, Mv(0, 0, 0, 1), mtm, () => five, 1);
                    for (int i = 0; i < 5; i++) { sum += sand[i]; rec.ObserveRun(BatchState.Running, Mv((cleared ? 0 : stale) + sum, 0, 0, i + 1), mtm, () => five, 1); }
                    return rec.ObserveRun(BatchState.Completed, Mv((cleared ? 0 : stale) + sum, 0, 0, 6), mtm, () => five, 1);
                }
                var late = Sand(Run5(new ConsumptionRecorder(), 0, false));
                check(late.SequenceEqual(sand.Select(x => (decimal)x)), "Cycles: a first batch weighed before the first reading is counted (" + string.Join(", ", late) + ")");
                var old = Sand(Run5(new ConsumptionRecorder(), 9000, true));
                check(old.Sum() == 6680, "Cycles: the previous run's total, cleared after the first reading, is not counted (" + old.Sum() + ")");
                var primed = new ConsumptionRecorder(); primed.Prime(new Dictionary<string, long> { ["AG1TOP"] = 9000 });
                var kept = Sand(Run5(primed, 9000, false));
                check(kept.Sum() == 6680, "Cycles: a total the PLC never cleared is read before START and subtracted (" + kept.Sum() + ")");
            }
            // a poll that misses one rise: the exact total is shared equally, never lost
            var mr2 = new ConsumptionRecorder();
            mr2.ObserveRun(BatchState.Running, Mv(0, 0, 0, 1), mtm, () => mctx, 1); mr2.ObserveRun(BatchState.Running, Mv(200, 100, 40, 2), mtm, () => mctx, 1); mr2.ObserveRun(BatchState.Running, Mv(300, 150, 60, 3), mtm, () => mctx, 1);
            var run2 = mr2.ObserveRun(BatchState.Completed, Mv(300, 150, 60, 3), mtm, () => mctx, 1);
            check(run2.Count == 3 && run2.All(x => x.Status == "COMPLETE_ESTIMATED" && x.Actual("AGG") == 100m && x.Actual("CEM") == 50m && x.Actual("WAT") == 20m) && ConsumptionRecorder.Combine(run2).Status == "COMPLETE_ESTIMATED", "Cycles: a missed rise still gives exact totals, and the record says the split is estimated");
            // stopped after the first cycle was weighed: kept, flagged, and never offered for re-feeding as one pass
            var mr3 = new ConsumptionRecorder();
            mr3.ObserveRun(BatchState.Running, Mv(0, 0, 0, 1), mtm, () => mctx, 1); mr3.ObserveRun(BatchState.Running, Mv(100, 50, 20, 1), mtm, () => mctx, 1);
            var cp = mr3.Checkpoint(mtm, 1);
            var stopped = mr3.ObserveRun(BatchState.Idle, Mv(0, 0, 0, 0), mtm, () => mctx, 1);
            check(stopped.Count == 1 && stopped[0].Status == "INCOMPLETE_MULTI" && stopped[0].Actual("AGG") == 100 && cp is { Status: "INCOMPLETE_MULTI" } && cp.Actual("AGG") == 100 && cp.Target("AGG") == 100, "Cycles: stopped run keeps what was weighed (INCOMPLETE_MULTI), checkpoint is one combined record");
            check(BatchRecovery.Plan(stopped[0], out _) is null && BatchRecovery.Plan(cp! with { Status = "INCOMPLETE_CRASH_MULTI" }, out _) is null, "Cycles: a stopped multi-cycle run is never offered as a single-pass completion");
            // single-cycle runs are untouched (peak rule)
            var mr4 = new ConsumptionRecorder(); var one = mctx with { Cycles = 1 };
            mr4.ObserveRun(BatchState.Running, Mv(0, 0, 0, 1), mtm, () => one, 1);
            check(mr4.ObserveRun(BatchState.Ended, Mv(0, 0, 0, 1), mtm, () => one, 1).Count == 1, "Cycles: a normal 1-cycle batch still produces exactly one record");
        }
        // ---- silo changed mid-batch: 700 kg required, 300 from silo 1, then 400 from silo 2 ----
        {
            var redirected = new ConsumptionRecorder(); var sctx = new BatchContext(1, 1, "R", 2m, "", "", "", "", "", null, new[] { 700m, 0, 0, 0 }, null, null);
            var t0 = DateTimeOffset.UtcNow;
            IReadOnlyDictionary<string, TagValue> Cm(int kg) => new Dictionary<string, TagValue> { ["CM1OLC"] = new("CM1OLC", kg, SignalQuality.Fresh, t0) };
            redirected.ObserveRun(BatchState.Running, Cm(0), t0, () => sctx, 1); redirected.Redirect(2, 300);
            var cem = redirected.ObserveRun(BatchState.Completed, Cm(705), t0, () => sctx, 1)[0].Items.Where(i => i.Group == "CEM").OrderBy(i => i.Material).ToList();
            check(cem.Count == 2 && cem[0].TargetKg == 300m && cem[0].ActualKg == 300m && cem[1].TargetKg == 400m && cem[1].ActualKg == 405m,
                "Calc: a silo change moves its share of the required weight too (" + string.Join(", ", cem.Select(i => i.Material + " " + i.TargetKg + "/" + i.ActualKg)) + ")");
        }
        var recs = new[] { done!, done! with { BatchNo = 2, Customer = "آخر" } };
        var mt = Propeton.Infrastructure.Reports.ReportService.MaterialTotals(recs); var pt = Propeton.Infrastructure.Reports.ReportService.ProductionTotals(recs, Propeton.Infrastructure.Reports.GroupBy.Customer);
        check(mt.Rows.Any(r => r[0] == "ركام 1" && r[3] == "304.0") && pt.Rows.Count == 2 && pt.Totals![1] == "2", "Report: material totals and per-customer totals");
        string csv = Propeton.Infrastructure.Reports.ReportService.ToCsv(Propeton.Infrastructure.Reports.ReportService.BatchSlip(done!)); string html = Propeton.Infrastructure.Reports.ReportService.ToHtml(Propeton.Infrastructure.Reports.ReportService.BatchSlip(done!), "<b>x</b>", "p");
        check(csv.Contains("ركام 1") && html.Contains("dir=\"rtl\"") && !html.Contains("<b>x</b>"), "Report: CSV/HTML export, HTML is escaped");
        { var pour = Enumerable.Range(1, 5).Select(n => done! with { DbId = 100 + n, LiveBatchId = 9, BatchNo = n, VolumeM3 = 2m }).Append(done! with { DbId = 200, LiveBatchId = 9, BatchNo = 5, Status = "INCOMPLETE", VolumeM3 = 2m, Items = new List<ConsumptionItem>() }).Append(done! with { DbId = 300, LiveBatchId = 10, BatchNo = 1, VolumeM3 = 1m }).ToList();
          var merged = Propeton.Infrastructure.Reports.ReportService.MergeByPour(pour); var prod = Propeton.Infrastructure.Reports.ReportService.Production(merged);
          check(merged.Count == 2 && merged[0].VolumeM3 == 10m && merged[0].BatchNo == 5 && merged[0].Actual("CEM") == 76 * 5 && merged[0].Status == "COMPLETE", "Report: 5 batches of one order (+ an extra segment of batch 5) become ONE pour of 10 m3");
          check(prod.Rows.Count == 2 && prod.Rows[0][2] == "10.00" && prod.Rows[0][3] == "760.0" && prod.Rows[0][9] == "380.0" && prod.Headers.Contains("مجموع الركام كغ"), "Report: pour row = date, grade, m3, sand, gravel, lentil, mazar, water, aggregate total, cement"); }
        { var dp = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "serialdiag-" + Guid.NewGuid().ToString("N") + ".jsonl"); var oldp = Propeton.Infrastructure.Plc.SerialDiag.Path; Propeton.Infrastructure.Plc.SerialDiag.Path = dp;
          Propeton.Infrastructure.Plc.SerialDiag.Log("OUTAGE_START", new Dictionary<string, object?> { ["exception"] = "TimeoutException", ["bytesToRead"] = 0 }); Propeton.Infrastructure.Plc.SerialDiag.Path = oldp;
          string txt = System.IO.File.Exists(dp) ? System.IO.File.ReadAllText(dp) : ""; try { System.IO.File.Delete(dp); } catch { }
          check(txt.Contains("OUTAGE_START") && txt.Contains("TimeoutException") && txt.Contains("atUtc"), "Diag: serial diagnostics line is persisted as JSON"); }
        // ---- order planning ----
        var sp = OrderPlanner.Split(4.5m, 3m);
        check(sp.Split is { Count: 2, VolumeM3: 2.25m }, "Order: 4.5 m3 with 3 m3 mixer = 2 equal batches of 2.25");
        check(OrderPlanner.Split(3m, 3m).Split is { Count: 1 } && OrderPlanner.Split(0m, 3m).Error is not null && OrderPlanner.Split(1m, 0m).Error is not null, "Order: exact fit, zero quantity and missing capacity handled");
        var rpm = new RecipeForm(0, 1, "n", "C", new decimal[] { 800, 400, 300, 200 }, new decimal[] { 350, 0, 0, 0 }, 170, 2, 0);
        var sc = OrderPlanner.ForBatch(rpm, 2m, RecipeBasis.PerM3, 3m); var sb = OrderPlanner.ForBatch(rpm, 1.5m, RecipeBasis.PerBatch, 3m);
        check(sc.AggregatesKg[0] == 1600 && sc.CementKg[0] == 700 && sc.WaterKg == 340 && sb.AggregatesKg[0] == 400 && sb.WaterKg == 85, "Order: per-m3 and per-batch scaling");
        // ---- recipe basis comparison (per batch vs per m3) ----
        var cmp = RecipeBasisComparator.Compare(rpm, 3m, 3m, 1, out var cerr);
        check(cmp is not null && cerr is null && cmp.BatchCount == 1 && cmp.Rows.First(x => x.Name == "ركام 1").PerBatchKg == 800 && cmp.Rows.First(x => x.Name == "ركام 1").PerM3Kg == 2400 && cmp.Rows.First(x => x.Name == "ركام 1").Ratio == 3m, "Basis: full 3 m3 batch => per-batch sends recipe as is, per-m3 would send x3");
        var cmp2 = RecipeBasisComparator.Compare(rpm, 4.5m, 3m, 1, out _);
        check(cmp2 is { BatchCount: 2 } && cmp2.Rows.First(x => x.Name == "ماء").PerBatchKg == 127.5m && cmp2.MaxRoundingErrorKg <= 0.05m, "Basis: partial batch scales linearly, rounding error <= 0.05 kg");
        check(RecipeFormRules.Validate(new RecipeForm(0, 1, "n", "C", new decimal[4], new decimal[4], 0, 0, 0, 25m)) != null && RecipeFormRules.Validate(new RecipeForm(0, 1, new string('x', 21), "C", new decimal[4], new decimal[4], 0, 0, 0)) != null && RecipeFormRules.Validate(new RecipeForm(0, 1, "n", "C", new decimal[4], new decimal[4], 0, 0, 0, 2.5m)) == null, "Recipe: yield 0..20 m3 and name/code <= 20 chars validated");
        var ct = new CounterActivityTracker(); var tc0 = DateTimeOffset.UtcNow;
        check(ct.Update(1, 0, tc0, true, 100) == CounterState.Stopped && ct.Update(1, 40, tc0.AddSeconds(1), true, 100) == CounterState.Running && ct.Update(1, 40, tc0.AddSeconds(2), true, 100) == CounterState.Running
            && ct.Update(1, 40, tc0.AddSeconds(5), true, 100) == CounterState.Stopped && ct.Update(1, 100, tc0.AddSeconds(6), true, 100) == CounterState.Running && ct.Update(1, 100, tc0.AddSeconds(10), true, 100) == CounterState.Done
            && ct.Update(1, 100, tc0.AddSeconds(11), false, 100) == CounterState.Unknown && ct.Update(2, 0, tc0, true, 0) == CounterState.Stopped, "Counters: running=green, stopped=red, reached=blue, no link=grey");
        var sr = new RecipeForm(0, 1, "s", "S", new decimal[4], new decimal[] { 110, 0, 0, 0 }, 0, 0, 0);
        var rs3 = CementSiloRouting.Route(sr, new HashSet<int> { 3 }); var rn = CementSiloRouting.Route(sr, new HashSet<int>());
        var rm = CementSiloRouting.Route(new RecipeForm(0, 1, "s", "S", new decimal[4], new decimal[] { 50, 0, 60, 0 }, 0, 0, 0), new HashSet<int> { 1, 3 });
        var rx = CementSiloRouting.Route(new RecipeForm(0, 1, "s", "S", new decimal[4], new decimal[] { 50, 0, 60, 0 }, 0, 0, 0), new HashSet<int> { 1, 2 });
        check(rs3.Batch!.CementKg.SequenceEqual(new decimal[] { 0, 0, 110, 0 }) && rn.Batch is null && rm.Batch!.CementKg.SequenceEqual(new decimal[] { 50, 0, 60, 0 }) && rx.Batch is null
            && CementSiloRouting.Route(RecipeForm.Empty(1), new HashSet<int>()).Error is null, "Silo: one selected silo gets all cement words, none selected refused, multi keeps split inside selection");
        var ma = ConcreteMixAnalysis.Analyze(new MixInput(900, 450, 2400, 3000, 0, 3m, "XC1", "S4", 25));
        check(ma.First(x => x.Name.StartsWith("نسبة ماء")).Value == "0.50" && ma.First(x => x.Name.StartsWith("نسبة ماء")).Status == MixStatus.Ok, "Mix: w/c = water/cement = 0.50 (<=0.65 XC1)");
        check(ma.First(x => x.Name == "إسمنت لكل م³").Value.StartsWith("300"), "Mix: cement per m3 = batch/volume");
        var mb = ConcreteMixAnalysis.Analyze(new MixInput(600, 450, 2400, 3000, 0, 3m, "XC4", "S3", 25));
        check(mb.First(x => x.Name.StartsWith("نسبة ماء")).Status == MixStatus.Bad && mb.First(x => x.Name == "أدنى محتوى إسمنت").Status == MixStatus.Bad, "Mix: w/c 0.75 and 200 kg/m3 cement violate XC4 limits");
        check(ConcreteReference.AciWater("S3", 19) == 205 && ConcreteReference.AciWater("S4", 25) == 202 && ConcreteMixAnalysis.Analyze(new MixInput(1, 1, 1, 1, 0, 0)).Count == 1, "Mix: ACI 211.1 table values and zero-volume guard");
        check(RecipeBasisComparator.Compare(rpm, 0m, 3m, 1, out var e0) is null && e0 is not null && SettingsCatalog.Find("recipe.weights_basis")!.Default == "PerM3", "Basis: bad input refused; default basis is per 1 m3");
        // ---- interrupted batch recovery (pure) ----
        var irec = new ConsumptionRecord(0, 1, 2, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, "INCOMPLETE", "R", 1.5m, "c", "s", "t", "d", "9", 1, new[]
            { new ConsumptionItem("AGG", "ركام 1", 150m, 100m), new ConsumptionItem("AGG", "ركام 2", 50m, 60m), new ConsumptionItem("CEM", "سمنت 1", 75m, 75m), new ConsumptionItem("WAT", "ماء", 30m, 0m), new ConsumptionItem("ADD", "مضاف", null, 0m) });
        var rp = BatchRecovery.Plan(irec, out var rperr);
        check(rp is not null && rp.Lines.Count == 4 && rp.Lines.Single(x => x.Key == "AGG1").Remaining == 50m && rp.Lines.Single(x => x.Key == "AGG2").Remaining == 0m && rp.Lines.Single(x => x.Key == "WAT").Remaining == 30m && rp.Warnings.Any(w => w.Contains("نزل أكثر")), "Recovery: remaining = target - peak, overshoot gives zero + warning, unknown target skipped");
        check(BatchRecovery.Plan(irec with { Status = "COMPLETE" }, out _) is null && BatchRecovery.Plan(irec with { Status = "INCOMPLETE_PANEL" }, out _) is null && BatchRecovery.Plan(irec with { Items = new[] { new ConsumptionItem("AGG", "ركام 1", 10m, 10m) } }, out var rnone) is null && rnone is not null, "Recovery: only program-started interrupted batches with a remainder are offered");
        var (rb, rberr) = BatchRecovery.ToBatch(rp!, new Dictionary<string, decimal> { ["AGG1"] = 55m, ["WAT"] = 31m });
        check(rb is not null && rb.AggregatesKg[0] == 55m && rb.WaterKg == 31m && rb.CementKg[0] == 0m && BatchRecovery.ToBatch(rp!, new Dictionary<string, decimal> { ["AGG1"] = -1m }).Batch is null && BatchRecovery.ToBatch(rp!, new Dictionary<string, decimal>()).Batch is null, "Recovery: technician-edited quantities become absolute kg; negative/empty refused");
        var tdir = Path.Combine(Path.GetTempPath(), "pn_rec_" + Guid.NewGuid().ToString("N")); var rf2 = new Propeton.Infrastructure.Recovery.RecoveryFiles(tdir);
        rf2.Save(rf2.PendingPath, irec); var rback = rf2.Load(rf2.PendingPath); rf2.Delete(rf2.PendingPath);
        check(rback is not null && rback.Items.Count == 5 && rback.Items[0].ActualKg == 100m && rf2.Load(rf2.PendingPath) is null, "Recovery: pending/checkpoint files round-trip and delete"); try { Directory.Delete(tdir, true); } catch (IOException) { }
        // ---- safety alarms feed the notification center ----
        var sa = Propeton.Infrastructure.Diagnostics.SafetyAlarmRules.From(true, null);
        check(sa.Count == 1 && sa[0].Code == "LOADING_HELD" && sa[0].Severity == Severity.Warning && Propeton.Infrastructure.Diagnostics.SafetyAlarmRules.From(false, null).Count == 0, "Alarms: hold request raises a persistent warning that clears with the condition");
        // ---- per-batch recipe download ----
        var rf = new RecipeForm(0, 1, "x", "X", new decimal[] { 100, 200, 300, 400 }, new decimal[] { 50, 0, 0, 0 }, 120, 3, 0);
        var prm = new RecipeDownloadParams(1, RecipeDownloadParams.LegacyDefaults);
        var (words, perr) = RecipeDownloadPlan.Build(rf, 7, prm, cat);
        check(words is not null && perr is null && words.Single(x => x.Word == 17).Value == 200 && words.Single(x => x.Word == 30).Value == 7 && words.Single(x => x.Word == 26).Value == 120 && words.Single(x => x.Word == 20).Value == 0, "Recipe: plan maps kg to D16-D30 and batch number to D30");
        check(words!.All(x => x.Word != 27 && x.Word < 576) && words!.Single(x => x.Word == 31).Value == 1, "Recipe: D27 and handshake words are never in the plan; D31 SANAPER = 1 always sent");
        check(RecipeDownloadPlan.Build(rf, 7, new RecipeDownloadParams(1000, RecipeDownloadParams.LegacyDefaults), cat).Error is not null, "Recipe: scaled value above 32767 is rejected");
        var fr = new FakeHostLinkPlc(); var gl = Make(fr);
        var dl = await RecipeDownloader.RunAsync(gl, words!);
        check(dl.Ok && fr.Dm[16] == 100 && fr.Dm[30] == 7 && fr.Dm[489] == 20 && !fr.Dm.ContainsKey(576), "Recipe: words written and read back; no START sent");
        var gg = SerialTransportFactory.Wrap(fr, allowed); bool b2 = false;
        try { await gg.ExchangeAsync(HostLink.BuildWriteDm(0, 27, 5), TimeSpan.FromSeconds(1)); } catch (InvalidOperationException) { b2 = true; }
        bool b3 = false; try { await gg.ExchangeAsync(HostLink.BuildWriteDm(0, 602, 1), TimeSpan.FromSeconds(1)); } catch (InvalidOperationException) { b3 = true; }
        bool b4 = false; try { await gg.ExchangeAsync(HostLink.BuildWriteDm(0, 600, 2), TimeSpan.FromSeconds(1)); } catch (InvalidOperationException) { b4 = true; }
        check(b2 && b3 && b4, "Recipe: guard still refuses D27, M2P words outside the registry and silo-redirect values other than 0/1");
        var roLink = Make(new FakeHostLinkPlc(), false);
        check(!(await RecipeDownloader.RunAsync(roLink, words!)).Ok, "Recipe: read-only link cannot download");
        var tmo = new FakeHostLinkPlc { TimeoutOnWrite = true }; var tr = await RecipeDownloader.RunAsync(Make(tmo), words!);
        check(!tr.Ok && tmo.WriteCount == 1, "Recipe: timeout stops after one attempt, no resend");
        var rej = new FakeHostLinkPlc { WriteEndCode = "23" }; check(!(await RecipeDownloader.RunAsync(Make(rej), words!)).Ok, "Recipe: PLC end-code error aborts the download");

        var db = Path.Combine(Path.GetTempPath(), "propeton-live-" + Guid.NewGuid().ToString("N") + ".sqlite");
        try
        {
            var store = new SqlitePlantStore(db); store.Initialize();
            var rd = new BatchSignalReader(link.Reader, cat); var state = BatchState.Idle;
            var eng = new OperatorIdentity("eng", new HashSet<string> { "Operator", "Engineer" });
            PlcCommandCoordinator Co(PlcLink l, Func<BatchState> st) { var r = new BatchSignalReader(l.Reader, cat); return new(reg, l.Executor, store, st, ct => r.ReadAsync(ct), _ => Task.CompletedTask, liveAuthorized: () => store.IsControllerAuthorized()); }
            var co = Co(link, () => state);

            var r0 = await co.RequestAsync(eng, "START_REQUEST", "k0");
            check(r0.Outcome == CommandOutcome.Rejected && fake.WriteCount == 0, "Live: nothing is written before the engineer authorizes");
            store.AuthorizeController("eng", "", "unit-test");
            var r1 = await co.RequestAsync(eng, "START_REQUEST", "k1");
            check(r1.Outcome == CommandOutcome.Acknowledged && r1.DataMode == "LIVE" && fake.WriteCount == 1 && fake.Dm[576] == 1, "Live: START writes D576=1 once and the PLC acknowledgement (MSTART) is observed");
            var dup = await co.RequestAsync(eng, "START_REQUEST", "k1");
            check(dup.WasDuplicate && fake.WriteCount == 1, "Live: same idempotency key never rewrites");
            var mixer = await co.RequestAsync(eng, "MIXER_START", "k2");
            check(mixer.Outcome == CommandOutcome.Rejected && fake.WriteCount == 1, "Live: mixer command rejected, nothing sent");

            var noAck = new FakeHostLinkPlc { AckStart = false }; var l2 = Make(noAck); var c2 = Co(l2, () => BatchState.Idle);
            var r2 = await c2.RequestAsync(eng, "START_REQUEST", "k3");
            check(r2.Outcome == CommandOutcome.TimeoutUnknown && noAck.WriteCount == 1, "Live: no acknowledgement => TimeoutUnknown, no resend");
            var silent = new FakeHostLinkPlc { TimeoutOnWrite = true }; var c3 = Co(Make(silent), () => BatchState.Idle);
            var r3 = await c3.RequestAsync(eng, "START_REQUEST", "k4");
            check(r3.Outcome == CommandOutcome.TimeoutUnknown && silent.WriteCount == 1, "Live: write timeout => outcome unknown, single attempt");
            var refuse = new FakeHostLinkPlc { WriteEndCode = "23" }; var c4 = Co(Make(refuse), () => BatchState.Idle);
            var r4 = await c4.RequestAsync(eng, "START_REQUEST", "k5");
            check(r4.Outcome == CommandOutcome.Failed && r4.Detail.Contains("23"), "Live: PLC end code error surfaces as Failed");
            var hold = new FakeHostLinkPlc(); var c5 = Co(Make(hold), () => BatchState.Running);
            var r5 = await c5.RequestAsync(eng, "HOLD_REQUEST", "k6");
            check(r5.Outcome == CommandOutcome.SentUnverified && hold.Dm[577] == 1, "Live: command without proven ack is sent once and labelled SentUnverified");
            var ro = Make(new FakeHostLinkPlc(), writes: false); var c6 = Co(ro, () => BatchState.Idle);
            var r6 = await c6.RequestAsync(eng, "START_REQUEST", "k7");
            check(r6.Outcome == CommandOutcome.Rejected, "Live: read-only mode cannot write");
            store.RevokeControllerAuthorization("eng");
            var r7 = await Co(Make(new FakeHostLinkPlc()), () => BatchState.Idle).RequestAsync(eng, "START_REQUEST", "k8");
            check(r7.Outcome == CommandOutcome.Rejected && !store.IsControllerAuthorized(), "Live: revoking the authorization closes the write path");
            var lb = store.CreateLiveBatch(new RecipeForm(0, 1, "t", "T1", new decimal[] { 1, 0, 0, 0 }, new decimal[] { 1, 0, 0, 0 }, 1, 0, 0), 1, "eng");
            store.UpdateLiveBatch(lb, "STARTED_ACKNOWLEDGED", "k1", "Acknowledged", null);
            store.SetLiveBatchesStarted(lb, 1);
            bool invalidCountersBlocked = false; try { store.SetLiveBatchesDone(lb, 2); } catch (Microsoft.Data.Sqlite.SqliteException) { invalidCountersBlocked = true; }
            check(invalidCountersBlocked && store.Count("live_batches") == 1 && store.GetLiveBatches()[0] is { Started: 1, Done: 0 } && store.Count("command_attempts") >= 8,
                "Live: counter constraints block completed > started; every attempt audited");
            int cid = store.SaveConsumption(done! with { LiveBatchId = lb });
            int duplicateCid = store.SaveConsumption(done! with { LiveBatchId = lb });
            store.SetLiveBatchesDone(lb, 1);
            var back = store.LoadConsumption(DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddHours(1));
            check(cid > 0 && duplicateCid == cid && back.Count == 1 && store.GetLiveBatches()[0] is { Started: 1, Done: 1 }
                && back[0].Items.Count == done!.Items.Count && back[0].Actual("AGG") == 152 && back[0].Target("CEM") == 75 && back[0].Customer == "زبون",
                "Report: consumption is idempotent; completion counter advances after durable PLC completion");
            check(store.LoadConsumption(DateTimeOffset.UtcNow.AddDays(1), DateTimeOffset.UtcNow.AddDays(2)).Count == 0, "Report: period filter excludes other days");
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); foreach (var x in new[] { db, db + "-wal", db + "-shm" }) { try { File.Delete(x); } catch { } } }
    }
}
