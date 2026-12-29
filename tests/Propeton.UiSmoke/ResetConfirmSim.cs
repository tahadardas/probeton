// «إعادة البدء» at the end of a run the PLC never ends: the record must be saved before the order is cleared, and the operator may confirm it was emptied.
using System.IO;
using Microsoft.Data.Sqlite;
using Propeton.Desktop.ViewModels;
using Propeton.Domain;
using Propeton.Infrastructure.Database;
using Propeton.Infrastructure.Plc;
using Propeton.Infrastructure.Reports;
using Propeton.TestSupport;

static class ResetConfirmSim
{
    public static async Task RunAsync(Action<bool, string> check, TagCatalog cat)
    {
        var db = Path.Combine(Path.GetTempPath(), "confirm-" + Guid.NewGuid().ToString("N") + ".sqlite");
        var store = new SqlitePlantStore(db); store.Initialize();
        store.AuthorizeController("sim", new string('a', 64), "ref");
        for (int i = 1; i <= 4; i++) store.SetSiloSelected(i, i == 4);
        var fake = new FakeHostLinkPlc(); fake.Cio[64] = 0b11; var line = new SlowLine(fake) { ClearAfterMs = 0 };
        var vm = new MonitorViewModel(cat, store, new SettingsService(store), (x, a) => SerialTransportFactory.Wrap(line, a)) { LicenceCheck = () => true };
        var logs = Directory.CreateTempSubdirectory("confirm-log").FullName; vm.StartAbortPath = Path.Combine(logs, "start-abort.jsonl");
        await vm.ConnectAndVerifyAsync(); await vm.TickAsync();
        var recipe = new RecipeForm(0, 50, "300", "300", new decimal[] { 710, 300, 525, 500 }, new decimal[] { 0, 0, 0, 260 }, 215, 1.5m, 0);
        var weights = StageMap.AggWeights.Concat(StageMap.CemWeights).Concat(StageMap.WatWeights).Select(n => cat.Get(n).Address.Word).ToArray();

        (string Status, int Done) Live()
        {
            using var c = new SqliteConnection("Data Source=" + db); c.Open();
            using var q = c.CreateCommand(); q.CommandText = "SELECT status, batches_done FROM live_batches ORDER BY id DESC LIMIT 1";
            using var r = q.ExecuteReader(); r.Read(); return (r.GetString(0), r.GetInt32(1));
        }
        ConsumptionRecord? Last() => store.LoadConsumption(DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddHours(1)).OrderByDescending(r => r.DbId).FirstOrDefault();

        foreach (bool confirm in new[] { false, true })
        {
            await vm.StartProductionAsync(recipe, new ProductionOrder(0.5m, "", "", "", "", "")); await vm.TickAsync();
            check(!vm.CanConfirmDischarged, "Reset confirm: not offered before anything is weighed");
            foreach (var w in weights) fake.Dm[w] = 8000;
            await vm.TickAsync();
            check(vm.CanConfirmDischarged, "Reset confirm: offered once everything is weighed and the PLC has not ended the run");
            var before = Last()?.DbId ?? 0;
            if (confirm) vm.ConfirmDischarged(true);
            var r = await vm.SendAsync("FULL_RESET", interactive: false);
            var rec = Last();
            check(r?.Outcome == CommandOutcome.Acknowledged && rec is { } && rec.DbId > before && rec.LiveBatchId is not null,
                $"Reset confirm: the run is saved before the reset returns ({rec?.Status})");
            vm.CancelOrder(); foreach (var w in weights) fake.Dm[w] = 0; await vm.TickAsync();
            var live = Live(); rec = Last();
            if (confirm) check(rec!.Status.StartsWith("COMPLETE", StringComparison.Ordinal) && live is ("COMPLETED", 1), $"Reset confirm: yes -> complete ({rec.Status}, order {live.Status} {live.Done}/1)");
            else check(rec!.Status.StartsWith("INCOMPLETE", StringComparison.Ordinal) && live is ("OPERATOR_CANCELLED", 0), $"Reset confirm: no -> stays incomplete ({rec.Status}, order {live.Status})");
        }
        var log = Path.Combine(logs, "reset-running.jsonl"); var lines = File.Exists(log) ? File.ReadAllLines(log) : Array.Empty<string>();
        check(lines.Length == 2 && lines[0].Contains("\"MABOSOK\"") && lines[0].Contains("\"CM1OLC\":8000") && lines[0].Contains("\"MXPER\""),
            $"Reset confirm: a reset during a run logs the discharge confirmations and scales ({lines.Length} lines)");
        vm.Disconnect();
        SqliteConnection.ClearAllPools(); foreach (var f in new[] { db, db + "-wal", db + "-shm" }) { try { File.Delete(f); } catch { } }
    }
}
