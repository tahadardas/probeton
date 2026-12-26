// The air-shock switch from the settings down to D264, with the running monitor (fake PLC).
using System.IO;
using Propeton.Desktop.ViewModels;
using Propeton.Infrastructure.Database;
using Propeton.Infrastructure.Plc;
using Propeton.Infrastructure.Reports;
using Propeton.TestSupport;

static class AirShockSim
{
    public static async Task RunAsync(Action<bool, string> check, TagCatalog cat)
    {
        var db = Path.Combine(Path.GetTempPath(), "air-" + Guid.NewGuid().ToString("N") + ".sqlite");
        var store = new SqlitePlantStore(db); store.Initialize();
        var s = new SettingsService(store);
        var fake = new FakeHostLinkPlc(); fake.Cio[64] = 0b11; fake.Dm[264] = 30;
        var vm = new MonitorViewModel(cat, store, s, (x, a) => SerialTransportFactory.Wrap(fake, a)) { LicenceCheck = () => true };
        await vm.ConnectAndVerifyAsync(); await vm.TickAsync();
        check(fake.Dm[264] == 30 && !fake.Frames.Any(f => f.Substring(3, 2) == "WD" && f.Substring(5, 4) == "0264"), "Air sim: by default the program does not touch D264");
        store.AuthorizeController("sim", new string('a', 64), "ref");
        check(s.Set("cement.airshock.enabled", "false", "sim") is null, "Air sim: the switch exists"); await vm.TickAsync();
        check(fake.Dm[264] == 0 && s.GetInt("cement.airshock.saved_word") == 30, $"Air sim: switched off -> D264=0, 30 kept (D264={fake.Dm[264]})");
        s.Set("cement.airshock.enabled", "true", "sim"); await vm.TickAsync();
        check(fake.Dm[264] == 30 && s.GetInt("cement.airshock.saved_word") == 0, $"Air sim: switched on -> the old time is back and the program lets go (D264={fake.Dm[264]})");
        // only when stuck
        check(s.Set("safety.cement_stall_seconds", "5", "sim") is null, "Air sim: stall limit");
        s.Set("cement.airshock.only_when_stuck", "true", "sim"); await vm.TickAsync();
        check(fake.Dm[264] == 0, "Air sim: stuck-only mode -> no shock while cement is not stuck");
        fake.Dm[146] = 2000; fake.Cio[73] = 1 << 8; await vm.TickAsync(); await Task.Delay(5500); await vm.TickAsync();
        check(fake.Dm[264] == 30, $"Air sim: the screw runs and the scale stands still -> the shock starts (D264={fake.Dm[264]})");
        fake.Dm[146] = 4000; await vm.TickAsync();
        check(fake.Dm[264] == 0, $"Air sim: cement flows again -> the shock stops (D264={fake.Dm[264]})");
        vm.Disconnect();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); foreach (var f in new[] { db, db + "-wal", db + "-shm" }) { try { File.Delete(f); } catch { } }
    }
}
