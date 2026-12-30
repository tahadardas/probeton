// The PLC takes a start back by itself (general reset): the running monitor must leave a record of what it saw (fake PLC).
using System.IO;
using Propeton.Desktop.ViewModels;
using Propeton.Domain;
using Propeton.Infrastructure.Database;
using Propeton.Infrastructure.Plc;
using Propeton.Infrastructure.Reports;
using Propeton.TestSupport;

static class StartAbortSim
{
    public static async Task RunAsync(Action<bool, string> check, TagCatalog cat)
    {
        var db = Path.Combine(Path.GetTempPath(), "abort-" + Guid.NewGuid().ToString("N") + ".sqlite");
        var log = Path.Combine(Path.GetTempPath(), "abort-" + Guid.NewGuid().ToString("N") + ".jsonl");
        var store = new SqlitePlantStore(db); store.Initialize();
        var fake = new FakeHostLinkPlc(); fake.Cio[64] = 0b11; fake.Cio[0] = 0b11;
        var settings = new SettingsService(store);
        var vm = new MonitorViewModel(cat, store, settings, (x, a) => SerialTransportFactory.Wrap(fake, a)) { LicenceCheck = () => true, StartAbortPath = log };
        store.AuthorizeController("sim", new string('a', 64), "ref");
        await vm.ConnectAndVerifyAsync(); await vm.TickAsync();
        void PlcClears() { for (int w = 576; w <= 588; w++) fake.Dm[w] = 0; fake.Cio[59] = 0; }

        await vm.SendAsync("START_REQUEST", interactive: false); await vm.TickAsync();
        await vm.SendAsync("FULL_RESET", interactive: false); PlcClears(); await vm.TickAsync();
        check(!File.Exists(log), "Abort sim: the program's own reset leaves no record");

        // the sampling recorder costs frames on every poll of a fresh start: off unless asked for
        async Task<int> FramesAfterStart()
        {
            await vm.SendAsync("START_REQUEST", interactive: false); await vm.TickAsync();
            int mark = fake.Frames.Count; for (int i = 0; i < 3; i++) await vm.TickAsync(); int n = fake.Frames.Count - mark;
            await vm.SendAsync("FULL_RESET", interactive: false); PlcClears(); await vm.TickAsync();
            return n;
        }
        int off = await FramesAfterStart();
        settings.Set("plc.start_abort_samples", "true", "sim"); int on = await FramesAfterStart();
        check(SettingsCatalog.Find("plc.start_abort_samples")?.Default == "false" && on - off >= 15,
            $"Abort sim: by default a fresh start is polled without the extra sampling reads (3 polls: {off} frames, {on} with the recorder on)");

        await vm.SendAsync("START_REQUEST", interactive: false); await vm.TickAsync();
        fake.Dm[586] = 1; fake.Dm[584] = 1; await vm.TickAsync();     // somebody else asks for the reset
        int writes = fake.WriteCount; PlcClears(); await vm.TickAsync();
        var text = File.Exists(log) ? File.ReadAllText(log) : "";
        check(text.Contains("\"MCMPRES\":1") && text.Contains("\"MGENRES\":1") && text.Contains("\"ISYSOK\":1") && text.Contains("\"_2I\":1"), "Abort sim: a reset from outside is recorded with what the PLC showed before it");
        check(fake.WriteCount == writes, "Abort sim: recording writes nothing to the PLC");
        settings.Set("plc.start_abort_samples", "false", "sim");   // from here: as shipped
        // an order: a start the PLC takes back before anything was weighed must not use up its batches
        await vm.SendAsync("FULL_RESET", interactive: false); PlcClears(); await vm.TickAsync();
        var s = settings; s.Set("production.multi_cycle", "true", "sim"); s.Set("plc.gain_agg", "0.28125", "sim");
        for (int i = 1; i <= 4; i++) store.SetSiloSelected(i, i == 4);
        var recipe = new RecipeForm(0, 50, "300", "300", new decimal[] { 710, 300, 525, 500 }, new decimal[] { 0, 0, 0, 260 }, 215, 1.5m, 0);
        var start = await vm.StartProductionAsync(recipe, new ProductionOrder(4m, "", "", "", "", "")); await vm.TickAsync();
        check(start?.Outcome == CommandOutcome.Acknowledged && vm.Order is { Started: 2 }, "Abort sim: a two-batch order starts (" + vm.CommandMessage + ")");
        PlcClears(); await vm.TickAsync();
        check(vm.Order is { Started: 0, Remaining: 2 } && vm.OrderHeld == MonitorViewModel.AbortedReason && !vm.NextBatchDue,
            $"Abort sim: the batches are given back and the operator is asked (started {vm.Order?.Started}, held {vm.OrderHeld}, due {vm.NextBatchDue})");
        int before = fake.WriteCount; await vm.TickAsync(); await vm.TickAsync();
        check(fake.WriteCount == before, "Abort sim: nothing is sent again by itself");
        var again = await vm.StartNextBatchAsync(); await vm.TickAsync();
        check(again?.Outcome == CommandOutcome.Acknowledged && vm.Order is { Started: 2, CurrentNo: 1 } && vm.OrderHeld is null, "Abort sim: the retry starts the same first batch (" + vm.CommandMessage + ")");
        // a gate has opened: something may be in the plant, so no retry is offered
        fake.Dm[672] = 20; fake.Dm[144] = 1442; fake.Dm[131] = 1422; fake.Cio[72] = 1 << 6; await vm.TickAsync(); await vm.TickAsync();
        fake.Cio[72] = 0; PlcClears(); await vm.TickAsync();
        check(vm.OrderHeld != MonitorViewModel.AbortedReason && vm.Order is { Started: 2 }, $"Abort sim: after material moved no retry is offered (started {vm.Order?.Started})");
        vm.Disconnect();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); foreach (var f in new[] { db, db + "-wal", db + "-shm", log }) { try { File.Delete(f); } catch { } }
    }
}
