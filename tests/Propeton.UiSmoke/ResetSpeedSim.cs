// «إعادة البدء» over a 19200-baud link while the screen keeps polling: it must answer when the PLC has cleared, not many screen reads later.
using System.Diagnostics;
using System.IO;
using Propeton.Desktop.ViewModels;
using Propeton.Domain;
using Propeton.Infrastructure.Database;
using Propeton.Infrastructure.Plc;
using Propeton.Infrastructure.Reports;
using Propeton.TestSupport;

sealed class SlowLine(FakeHostLinkPlc plc) : ISerialTransport
{
    public int ClearAfterMs = 800;   // ladder: TIM 0046
    private long _due;
    public async Task<string> ExchangeAsync(string frame, TimeSpan timeout, CancellationToken ct = default)
    {
        var reply = await plc.ExchangeAsync(frame, timeout, ct);
        await Task.Delay((int)((frame.Length + reply.Length) * 0.57) + 20, ct);
        if (frame.Substring(3, 2) == "WD" && frame.Substring(5, 4) == "0586") _due = Environment.TickCount64 + ClearAfterMs;
        if (_due != 0 && Environment.TickCount64 >= _due) { _due = 0; for (int w = 576; w <= 588; w++) plc.Dm[w] = 0; plc.Cio[59] = 0; }
        return reply;
    }
    public ValueTask DisposeAsync() => plc.DisposeAsync();
}

static class ResetSpeedSim
{
    public static async Task RunAsync(Action<bool, string> check, TagCatalog cat)
    {
        var db = Path.Combine(Path.GetTempPath(), "speed-" + Guid.NewGuid().ToString("N") + ".sqlite");
        var store = new SqlitePlantStore(db); store.Initialize();
        store.AuthorizeController("sim", new string('a', 64), "ref");
        var fake = new FakeHostLinkPlc(); fake.Cio[64] = 0b11; var line = new SlowLine(fake);
        var vm = new MonitorViewModel(cat, store, new SettingsService(store), (x, a) => SerialTransportFactory.Wrap(line, a)) { LicenceCheck = () => true };
        await vm.ConnectAndVerifyAsync(); await vm.TickAsync();
        foreach (var (clear, limit) in new[] { (800, 3000), (6000, 12000) })
        {
            line.ClearAfterMs = clear;
            await vm.SendAsync("START_REQUEST", interactive: false); await vm.TickAsync();
            using var stop = new CancellationTokenSource();
            async Task Screen() { while (!stop.IsCancellationRequested) { await vm.TickAsync(); await Task.Delay(300); } }
            var screen = Screen();
            await Task.Delay(500); var sw = Stopwatch.StartNew();
            var r = await vm.SendAsync("FULL_RESET", interactive: false);
            var ms = sw.ElapsedMilliseconds; stop.Cancel(); await screen;
            check(r?.Outcome == CommandOutcome.Acknowledged && ms < limit, $"Reset speed: PLC clears after {clear} ms -> answered in {ms} ms, {r?.Outcome} (limit {limit})");
            await vm.TickAsync();
        }
        vm.Disconnect();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); foreach (var f in new[] { db, db + "-wal", db + "-shm" }) { try { File.Delete(f); } catch { } }
    }
}
