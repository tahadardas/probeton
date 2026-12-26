// «Press the material to close its gate», from the running monitor down to the words on the wire (fake PLC).
using System.IO;
using Propeton.Desktop.ViewModels;
using Propeton.Domain;
using Propeton.Infrastructure.Database;
using Propeton.Infrastructure.Plc;
using Propeton.Infrastructure.Reports;
using Propeton.TestSupport;

static class CutSim
{
    public static async Task RunAsync(Action<bool, string> check, TagCatalog cat)
    {
        var db = Path.Combine(Path.GetTempPath(), "cut-" + Guid.NewGuid().ToString("N") + ".sqlite");
        var store = new SqlitePlantStore(db); store.Initialize();
        var s = new SettingsService(store); s.Set("plc.gain_agg", "0.28125", "sim");
        store.AuthorizeController("sim", new string('a', 64), "ref");
        for (int i = 1; i <= 4; i++) store.SetSiloSelected(i, i == 4);
        var fake = new FakeHostLinkPlc { ResetClears = true }; fake.Cio[64] = 0b11; fake.Dm[144] = 20;
        var vm = new MonitorViewModel(cat, store, s, (x, a) => SerialTransportFactory.Wrap(fake, a)) { LicenceCheck = () => true };
        var settled = new List<bool>(); vm.MaterialCutSettled += (ok, _) => settled.Add(ok);
        await vm.ConnectAndVerifyAsync(); await vm.TickAsync();
        var recipe = new RecipeForm(0, 50, "300", "300", new decimal[] { 710, 300, 525, 500 }, new decimal[] { 0, 0, 0, 260 }, 215, 1.5m, 0);
        var start = await vm.StartProductionAsync(recipe, new ProductionOrder(2m, "", "", "", "", ""));
        check(start?.Outcome == CommandOutcome.Acknowledged, "Cut sim: the order starts (" + vm.CommandMessage + ")"); await vm.TickAsync(); await vm.TickAsync();
        check(vm.CuttableRows().Count == 0, "Cut sim: nothing to press before a gate opens");
        // aggregate 4 (lentil) is being weighed: tare, gate open, the scale rises
        fake.Dm[672] = 20; fake.Dm[144] = 1442; fake.Dm[131] = 1422; fake.Cio[72] = 1 << 6; await vm.TickAsync();
        var rows = vm.CuttableRows();
        check(rows.Count == 1 && rows.ContainsKey("AGG4"), "Cut sim: only the material being weighed can be pressed (" + string.Join(",", rows.Keys) + ")");
        fake.Dm[371] = 5;
        var required = vm.Table!.Rows.First(r => r.Key == "AGG4").Required;
        check(required > 0, $"Cut sim: the table shows the target while weighing (required {required}, D19={fake.Dm.GetValueOrDefault(19)})");
        var (ok, message) = await vm.CutMaterialAsync("AGG4", "sim");
        check(ok && fake.Dm.GetValueOrDefault(640) == 1, "Cut sim: the press closes it through D640 (" + message + ")");
        check(vm.CuttableRows().Count == 0, "Cut sim: it cannot be pressed a second time while the PLC finishes");
        // the ladder: gates off, weight stored, shortfall booked as an error and a new correction, word cleared
        fake.Cio[72] = 0; fake.Dm[640] = 0; fake.Dm[38] = 1422; fake.Dm[681] = 65180; fake.Dm[371] = 65000; await vm.TickAsync(); await vm.TickAsync();
        check(settled.SequenceEqual(new[] { true }) && fake.Dm[681] == 0 && fake.Dm[371] == 5, $"Cut sim: the shortfall is not added to the next batch (D681={fake.Dm[681]}, D371={fake.Dm[371]})");
        vm.Disconnect();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); foreach (var f in new[] { db, db + "-wal", db + "-shm" }) { try { File.Delete(f); } catch { } }
    }
}
