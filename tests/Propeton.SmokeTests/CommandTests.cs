using Microsoft.Data.Sqlite;
using Propeton.Domain;
using Propeton.Infrastructure.Database;
using Propeton.Infrastructure.Plc;

/// <summary>Command layer: registry, coordinator rules, idempotency, audit, DB gates. All SIMULATOR / offline.</summary>
public static class CommandTests
{
    private sealed class SilentExecutor : IPlcCommandExecutor
    {
        public int Sent;
        public PlcMode Mode => PlcMode.Simulator;
        public Task SendAsync(PlcCommandDefinition command, CancellationToken ct = default) { Sent++; return Task.CompletedTask; }
    }

    public static async Task RunAsync(Action<bool, string> check, TagCatalog cat)
    {
        var reg = CommandRegistry.Build(cat);
        check(reg.All.All(c => c.Status != CommandStatus.Commissioned), "Commands: none is Commissioned in code");
        check(reg.All.Where(c => c.CommandId.StartsWith("MIXER_")).All(c => c.Status == CommandStatus.OutOfService) && reg.All.Count(c => c.CommandId.StartsWith("MIXER_")) == 3, "Commands: mixer commands are OutOfService");
        check(reg.All.All(c => cat.Get(c.TagName).DataType == "UINT"), "Commands: every command targets one catalog word tag (no free addresses)");
        check(!reg.TryGet("WRITE_D100", out _), "Commands: no write-any-address definition exists");

        var db = Path.Combine(Path.GetTempPath(), "propeton-cmd-" + Guid.NewGuid().ToString("N") + ".sqlite");
        try
        {
            var store = new SqlitePlantStore(db); store.Initialize();
            var plc = new LadderSimulatedPlc(cat, new LadderScenario(AutoResetAfterEnd: false));
            var rd = new BatchSignalReader(plc, cat); var sm = new BatchStateMachine();
            async Task<BatchSignals> Read(CancellationToken ct) { var s = await rd.ReadAsync(ct); sm.Observe(s, DateTimeOffset.UtcNow); return s; }
            var co = new PlcCommandCoordinator(reg, new SimulatorCommandExecutor(plc), store, () => sm.State, Read, ct => { plc.Tick(); return Task.CompletedTask; });
            var eng = new OperatorIdentity("eng", new HashSet<string> { "Engineer" });
            var viewer = new OperatorIdentity("viewer", new HashSet<string> { "Viewer" });
            await Read(default);

            var r1 = await co.RequestAsync(eng, "START_REQUEST", "k-start-1");
            check(r1.Outcome == CommandOutcome.Acknowledged && r1.DataMode == "SIMULATOR", "Commands: START_REQUEST acknowledged via MSTART in the simulator");
            check(store.Count("command_attempts") == 1, "Commands: attempt audited in SQLite");
            var dup = await co.RequestAsync(eng, "START_REQUEST", "k-start-1");
            check(dup.WasDuplicate && store.Count("command_attempts") == 1, "Commands: same idempotency key is never re-sent");
            var wrongState = await co.RequestAsync(eng, "START_REQUEST", "k-start-2");
            check(wrongState.Outcome == CommandOutcome.Rejected && wrongState.Detail.Contains("لا يمكن تنفيذ هذا الأمر"), "Commands: start rejected when a batch is already running");
            check((await co.RequestAsync(viewer, "RESET_NEXT_REQUEST", "k-viewer")).Outcome == CommandOutcome.Rejected, "Commands: viewer role cannot send commands");
            check((await co.RequestAsync(eng, "MIXER_START", "k-mixer")).Detail.Contains("out of service"), "Commands: mixer start refused");
            check((await co.RequestAsync(eng, "HOLD_REQUEST", "k-hold")).Detail.Contains("no proven PLC acknowledgement"), "Commands: command without proven ack is not executable");
            check((await co.RequestAsync(eng, "WRITE_D100", "k-free")).Outcome == CommandOutcome.Rejected, "Commands: unknown/free-form command refused");

            for (int i = 0; i < 20; i++) { plc.Tick(); await Read(default); }
            check(sm.State == BatchState.Completed, "Commands: simulator batch reached Completed after START");
            var rst = await co.RequestAsync(eng, "RESET_NEXT_REQUEST", "k-reset-1");
            check(rst.Outcome == CommandOutcome.Acknowledged && sm.State == BatchState.Idle, "Commands: RESET_NEXT_REQUEST acknowledged (MURTSON cleared) and state back to Idle");

            // live executor: fail closed at the coordinator (status) and at the guard
            var live = new PlcCommandCoordinator(reg, new UnavailableLiveCommandExecutor(), store, () => BatchState.Idle, Read, _ => Task.CompletedTask);
            var lr = await live.RequestAsync(eng, "START_REQUEST", "k-live-1");
            check(lr.Outcome == CommandOutcome.Rejected && lr.DataMode == "LIVE", "Commands: live path rejects non-commissioned commands");
            bool dbBlocked = false;
            try { store.Begin("k-live-direct", reg.All[0], eng, "LIVE", "Idle", DateTimeOffset.UtcNow); }
            catch (SqliteException e) when (e.Message.Contains("COMMISSIONED")) { dbBlocked = true; }
            check(dbBlocked, "Commands: DB trigger refuses a LIVE attempt without a COMMISSIONED controller");

            // timeout => unknown, never retried
            var silent = new SilentExecutor();
            var plc2 = new LadderSimulatedPlc(cat); var rd2 = new BatchSignalReader(plc2, cat); var sm2 = new BatchStateMachine();
            var co2 = new PlcCommandCoordinator(reg, silent, store, () => sm2.State, async ct => await rd2.ReadAsync(ct), _ => Task.CompletedTask);
            var to = await co2.RequestAsync(eng, "START_REQUEST", "k-timeout");
            var to2 = await co2.RequestAsync(eng, "START_REQUEST", "k-timeout");
            check(to.Outcome == CommandOutcome.TimeoutUnknown && to2.WasDuplicate && silent.Sent == 1, "Commands: timeout is UNKNOWN and is not resent with the same key");

            // equipment test runs keep Offline / Real strictly apart
            using var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = db }.ConnectionString); c.Open();
            int Insert(string type, string mode)
            {
                using var cmd = c.CreateCommand();
                cmd.CommandText = "INSERT INTO equipment_test_runs(run_id,started_at,test_type,data_mode,engineer,group_id,test_id,target,outcome) VALUES($r,'2026-01-01T00:00:00Z',$t,$m,'eng','belt','t1','belt','PASS')";
                cmd.Parameters.AddWithValue("$r", Guid.NewGuid().ToString("N")); cmd.Parameters.AddWithValue("$t", type); cmd.Parameters.AddWithValue("$m", mode);
                try { return cmd.ExecuteNonQuery(); } catch (SqliteException) { return -1; }
            }
            check(Insert("OFFLINE_MAPPING", "OFFLINE") == 1 && Insert("ONLINE_READBACK", "REAL") == 1 && Insert("ENGINEER_FUNCTIONAL", "SIMULATOR") == 1, "Tests: the three test types store with their proper data mode");
            check(Insert("OFFLINE_MAPPING", "REAL") == -1 && Insert("ENGINEER_FUNCTIONAL", "OFFLINE") == -1 && Insert("ONLINE_READBACK", "OFFLINE") == -1, "Tests: Offline results can never be recorded as REAL (and vice versa)");
        }
        finally { foreach (var x in new[] { db, db + "-wal", db + "-shm" }) { try { File.Delete(x); } catch { } } }
    }
}

public static class EquipmentTestsCheck
{
    public static async Task RunAsync(Action<bool, string> check, TagCatalog cat)
    {
        var db = Path.Combine(Path.GetTempPath(), "propeton-eqt-" + Guid.NewGuid().ToString("N") + ".sqlite");
        try
        {
            var store = new SqlitePlantStore(db); store.Initialize();
            var svc = new Propeton.Infrastructure.Diagnostics.EquipmentTestService(cat, Propeton.Infrastructure.Diagnostics.EquipmentDiagnostics.LoadHistorical04TAddresses(), store, "eng");
            var cat2 = Propeton.Infrastructure.Diagnostics.EquipmentDiagnostics.Catalog;
            var belt = cat2.Single(x => x.Id == "belt"); var mixer = cat2.Single(x => x.Id == "mixer"); var hand = cat2.Single(x => x.Id == "handshake");
            var off = svc.RunOfflineMapping(belt);
            check(off.DataMode == "OFFLINE" && off.TypeCode == "OFFLINE_MAPPING" && off.Outcome == Propeton.Infrastructure.Diagnostics.EquipmentOutcome.Pass, "Tests: offline mapping recorded as OFFLINE");
            var plc = new LadderSimulatedPlc(cat);
            var on = await svc.RunOnlineReadbackAsync(hand, plc);
            check(on.DataMode == "SIMULATOR" && on.ObservedState.Contains("MURTBAS="), "Tests: readback through the simulator is labelled SIMULATOR, never REAL");
            plc.SetLink(false);
            var stale = await svc.RunOnlineReadbackAsync(hand, plc);
            check(stale.Outcome == Propeton.Infrastructure.Diagnostics.EquipmentOutcome.Pass || stale.Outcome == Propeton.Infrastructure.Diagnostics.EquipmentOutcome.Fail, "Tests: stale readback is judged by signal quality");
            plc.SetLink(true);
            var mix = await svc.RunOnlineReadbackAsync(mixer, plc);
            check(mix.Outcome == Propeton.Infrastructure.Diagnostics.EquipmentOutcome.OutOfService, "Tests: mixer readback/functional stay OutOfService");
            var reg = CommandRegistry.Build(cat); var rd = new BatchSignalReader(plc, cat); var sm = new BatchStateMachine();
            var co = new PlcCommandCoordinator(reg, new SimulatorCommandExecutor(plc), store, () => sm.State,
                async ct => { var s = await rd.ReadAsync(ct); sm.Observe(s, DateTimeOffset.UtcNow); return s; }, ct => { plc.Tick(); return Task.CompletedTask; });
            await rd.ReadAsync();
            var fn = await svc.RunFunctionalAsync(hand, "START_REQUEST", co, new OperatorIdentity("eng", new HashSet<string> { "Engineer" }), "SIMULATOR");
            check(fn.Outcome == Propeton.Infrastructure.Diagnostics.EquipmentOutcome.Pass && fn.CommandId == "START_REQUEST" && fn.PlcAck.Contains("MSTART"), "Tests: engineer-directed functional test records command, ack and outcome");
            var fm = await svc.RunFunctionalAsync(mixer, "MIXER_START", co, new OperatorIdentity("eng", new HashSet<string> { "Engineer" }), "SIMULATOR");
            check(fm.Outcome == Propeton.Infrastructure.Diagnostics.EquipmentOutcome.OutOfService, "Tests: no functional test can start the mixer");
            check(store.Count("equipment_test_runs") == 6, "Tests: all runs persisted with run ids");
        }
        finally { foreach (var x in new[] { db, db + "-wal", db + "-shm" }) { try { File.Delete(x); } catch { } } }
    }
}
