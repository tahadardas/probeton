// A sand gate stuck open after the weighing: the PLC counts it nowhere. The program must say so, record it, and on the operator's word lower the next batch.
using System.IO;
using Propeton.Desktop.ViewModels;
using Propeton.Domain;
using Propeton.Infrastructure.Database;
using Propeton.Infrastructure.Plc;
using Propeton.Infrastructure.Reports;
using Propeton.TestSupport;

static class AggExcessSim
{
    public static async Task RunAsync(Action<bool, string> check, TagCatalog cat)
    {
        var db = Path.Combine(Path.GetTempPath(), "excess-" + Guid.NewGuid().ToString("N") + ".sqlite");
        var store = new SqlitePlantStore(db); store.Initialize();
        var s = new SettingsService(store); s.Set("production.multi_cycle", "true", "sim"); s.Set("plc.gain_agg", "0.25", "sim");
        store.AuthorizeController("sim", new string('a', 64), "ref");
        for (int i = 1; i <= 4; i++) store.SetSiloSelected(i, i == 4);
        var fake = new FakeHostLinkPlc(); fake.Cio[64] = 0b11;
        var vm = new MonitorViewModel(cat, store, s, (x, a) => SerialTransportFactory.Wrap(fake, a)) { LicenceCheck = () => true };
        check(Enumerable.Range(0, 3).All(i => Propeton.Desktop.Views.PlantGeom.BinX(i) > Propeton.Desktop.Views.PlantGeom.BinX(i + 1)), "Bins: drawn from the right as sand, mazar, gravel, lentil");
        var raised = new List<AggExcessInfo>(); vm.AggExcessRaised += x => raised.Add(x);
        await vm.ConnectAndVerifyAsync(); await vm.TickAsync();
        int Word(string n) => cat.Get(n).Address.Word;
        var recipe = new RecipeForm(0, 50, "300", "300", new decimal[] { 710, 300, 525, 500 }, new decimal[] { 0, 0, 0, 260 }, 215, 1.5m, 0);
        await vm.StartProductionAsync(recipe, new ProductionOrder(4m, "", "", "", "", ""));
        // cycle 1 starts weighing
        fake.Dm[Word("ANAPER")] = 3; fake.Dm[Word("AGR1PER")] = 1; fake.Dm[Word("MXPER")] = 1;
        for (int k = 1; k <= 4; k++) fake.Dm[Word($"AG{k}IST")] = 1000;
        await vm.TickAsync();
        // all four materials finalised: totals up, tare = what the scale reads
        for (int k = 1; k <= 4; k++) fake.Dm[Word($"AG{k}TOP")] = 1000;
        fake.Dm[Word("AG1DARA")] = 4000; fake.Dm[Word("AGR1LCR")] = 4000; fake.Dm[Word("AG2HATA")] = 40;
        await vm.TickAsync(); await vm.TickAsync(); await vm.TickAsync();
        check(raised.Count == 0, "Excess: nothing reported while the scale holds what was weighed");
        fake.Dm[Word("AGR1LCR")] = 6000;   // 2000 raw = 500 kg more
        await vm.TickAsync(); await vm.TickAsync(); await vm.TickAsync();
        check(raised.Count == 1 && raised[0].Kg == 500 && raised[0].CanCompensate && raised[0].Materials.Count == 4, $"Excess: 500 kg after weighing raises one alarm ({raised.Count}: {(raised.Count > 0 ? raised[0].Kg : 0)} kg)");
        await vm.ExcessHold;
        check(raised.Count == 1 && fake.Dm.GetValueOrDefault(577) == 1, $"Excess: the mixer is put on hold while the operator decides (D577={fake.Dm.GetValueOrDefault(577)})");
        await vm.TickAsync();
        var (ok, detail) = await vm.CompensateAggAsync(2);
        check(ok && fake.Dm[Word("AG2HATA")] == 900, $"Excess: compensation adds to the material's correction, never above 90% of its target (AG2HATA {fake.Dm[Word("AG2HATA")]}) {detail}");
        var again = await vm.CompensateAggAsync(2);
        check(!again.Ok && fake.Dm[Word("AG2HATA")] == 900, "Excess: the same excess is not compensated twice");
        await vm.ContinueAfterExcessAsync();
        check(fake.Dm.GetValueOrDefault(581) == 1, $"Excess: after the decision it continues from where it stopped (D581={fake.Dm.GetValueOrDefault(581)})");
        fake.Dm[577] = 0; fake.Dm[581] = 0; await vm.TickAsync();   // the ladder clears the hold
        // next cycle: the operator declines compensation, the plant goes on
        fake.Dm[Word("AGR1PER")] = 2; fake.Dm[Word("AGR1LCR")] = 0; fake.Dm[Word("AG1DARA")] = 0; await vm.TickAsync();
        for (int k = 1; k <= 4; k++) fake.Dm[Word($"AG{k}TOP")] = 2000;
        fake.Dm[Word("AG1DARA")] = 4000; fake.Dm[Word("AGR1LCR")] = 4000; await vm.TickAsync(); await vm.TickAsync();
        fake.Dm[Word("AGR1LCR")] = 4800; await vm.TickAsync(); await vm.TickAsync(); await vm.TickAsync();
        await vm.ExcessHold; await vm.TickAsync();
        var before = fake.Dm[Word("AG2HATA")];
        await vm.ContinueAfterExcessAsync();
        check(raised.Count == 2 && fake.Dm.GetValueOrDefault(581) == 1 && fake.Dm[Word("AG2HATA")] == before, $"Excess: «continue without compensation» resumes and writes no correction ({raised.Count} alarms)");
        fake.Dm[577] = 0; fake.Dm[581] = 0; await vm.TickAsync();
        // the operator says how much of it was this material (200 kg read, at most that)
        fake.Dm[Word("AG2HATA")] = 0;
        var tooMuch = await vm.CompensateAggAsync(2, 300m);
        check(!tooMuch.Ok && fake.Dm[Word("AG2HATA")] == 0, "Excess: a quantity above the excess read is refused " + tooMuch.Detail);
        var part = await vm.CompensateAggAsync(2, 100m);
        check(part.Ok && fake.Dm[Word("AG2HATA")] == 400, $"Excess: the quantity the operator typed is what comes off the next batch (AG2HATA {fake.Dm[Word("AG2HATA")]}) {part.Detail}");
        // a hold the operator pressed himself is never released by this window
        await vm.PauseAsync("test"); await vm.TickAsync(); fake.Dm[581] = 0; await vm.ContinueAfterExcessAsync();
        check(fake.Dm.GetValueOrDefault(581) == 0, "Excess: a hold the operator put himself is not released by the excess window");
        fake.Dm[577] = 0; await vm.TickAsync();
        // discharge, then the run is ended: the excess is in the record
        fake.Cio[50] = 1 << 3; await vm.TickAsync(); fake.Cio[50] = 0; fake.Dm[Word("AGR1LCR")] = 0; fake.Dm[Word("AG1DARA")] = 0;
        await vm.SendAsync("FULL_RESET", interactive: false);
        for (int w = 576; w <= 588; w++) fake.Dm[w] = 0; fake.Cio[59] = 0;   // the PLC's reset clears the cycle
        await vm.TickAsync();
        var rec = store.LoadConsumption(DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddHours(1)).FirstOrDefault(r => r.BatchNo == 1);
        var extra = rec?.Items.FirstOrDefault(i => i.Material == MonitorViewModel.ExcessMaterial);
        check(extra is { ActualKg: 500, TargetKg: null }, $"Excess: recorded on its batch as its own line ({extra?.ActualKg} kg)");
        vm.Disconnect();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); foreach (var f in new[] { db, db + "-wal", db + "-shm" }) { try { File.Delete(f); } catch { } }
    }

    /// <summary>The operator's order: stop the mixer as soon as the aggregates on the scale pass what the batch asks for by 150 kg, while still weighing,
    /// from the fast scale read (no full status read in between).</summary>
    public static async Task RunTotalAsync(Action<bool, string> check, TagCatalog cat)
    {
        var db = Path.Combine(Path.GetTempPath(), "total-" + Guid.NewGuid().ToString("N") + ".sqlite");
        var store = new SqlitePlantStore(db); store.Initialize();
        var s = new SettingsService(store); s.Set("production.multi_cycle", "true", "sim"); s.Set("plc.gain_agg", "0.25", "sim");
        store.AuthorizeController("sim", new string('a', 64), "ref");
        for (int i = 1; i <= 4; i++) store.SetSiloSelected(i, i == 4);
        var fake = new FakeHostLinkPlc(); fake.Cio[64] = 0b11;
        var vm = new MonitorViewModel(cat, store, s, (x, a) => SerialTransportFactory.Wrap(fake, a)) { LicenceCheck = () => true };
        var raised = new List<AggExcessInfo>(); vm.AggExcessRaised += x => raised.Add(x);
        await vm.ConnectAndVerifyAsync(); await vm.TickAsync();
        int Word(string n) => cat.Get(n).Address.Word;
        await vm.StartProductionAsync(new RecipeForm(0, 50, "300", "300", new decimal[] { 710, 300, 525, 500 }, new decimal[] { 0, 0, 0, 260 }, 215, 1.5m, 0), new ProductionOrder(4m, "", "", "", "", ""));
        // cycle 1 starts weighing: empty scale at tare 200, 4 x 1000 raw asked, the previous batch was 100 raw over on AG1 so the PLC asks 100 less
        fake.Dm[Word("ANAPER")] = 3; fake.Dm[Word("AGR1PER")] = 1; fake.Dm[Word("MXPER")] = 1;
        for (int k = 1; k <= 4; k++) fake.Dm[Word($"AG{k}IST")] = 1000;
        fake.Dm[Word("AG1HATA")] = 100; fake.Dm[Word("AG1DARA")] = 200; fake.Dm[Word("AGR1LCR")] = 200;
        await vm.TickAsync(); await vm.TickAsync(); await vm.TickAsync();
        // three materials finalised, the fourth is pouring
        for (int k = 1; k <= 3; k++) fake.Dm[Word($"AG{k}TOP")] = 1000;
        fake.Dm[Word("AG1DARA")] = 3100; fake.Dm[Word("AGR1LCR")] = 4600; await vm.TickAsync();   // 4400 of 3900 asked: 125 kg over
        await vm.FastTickAsync(); await vm.FastTickAsync();
        check(raised.Count == 0, "Excess total: 125 kg over the required total does not stop");
        fake.Dm[Word("AGR1LCR")] = 4700;   // 150 kg over
        await vm.FastTickAsync(); await vm.FastTickAsync();
        await vm.ExcessHold;
        check(raised.Count == 1 && raised[0].Kg == 150 && !raised[0].Uncounted && !raised[0].CanCompensate && raised[0].Holding && fake.Dm.GetValueOrDefault(577) == 1,
            $"Excess total: 150 kg over while weighing stops the mixer from the fast scale read ({raised.Count}: {(raised.Count > 0 ? raised[0].Kg : 0)} kg, D577={fake.Dm.GetValueOrDefault(577)})");
        check(fake.Dm[Word("AG1HATA")] == 100, "Excess total: nothing is compensated by the program while the PLC is still counting the material");
        vm.Disconnect();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); foreach (var f in new[] { db, db + "-wal", db + "-shm" }) { try { File.Delete(f); } catch { } }
    }

    /// <summary>The connection window closed by the person while the connection is still being made (station log: «DialogResult can be set only after…»).
    /// Runs on the UI thread of the caller. Returns the error it raised, or "".</summary>
    public static string CloseWhileConnecting(TagCatalog cat)
    {
        var db = Path.Combine(Path.GetTempPath(), "connwin-" + Guid.NewGuid().ToString("N") + ".sqlite");
        var store = new SqlitePlantStore(db); store.Initialize(); store.AuthorizeController("sim", new string('a', 64), "ref");
        var s = new SettingsService(store);
        var vm = new MonitorViewModel(cat, store, s, (x, a) => SerialTransportFactory.Wrap(new FakeHostLinkPlc(), a)) { LicenceCheck = () => true };
        var before = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext());
        try
        {
            const System.Reflection.BindingFlags fl = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            var t = typeof(Propeton.Desktop.Views.ConnectionSetupWindow);
            var win = new Propeton.Desktop.Views.ConnectionSetupWindow(s, vm);
            ((System.Windows.Controls.ComboBox)t.GetField("_port", fl)!.GetValue(win)!).Text = "COM6";
            win.Show();
            var connecting = (Task)t.GetMethod("ConnectAsync", fl)!.Invoke(win, null)!;
            win.Close();
            var frame = new System.Windows.Threading.DispatcherFrame();
            _ = connecting.ContinueWith(_ => frame.Continue = false, TaskScheduler.FromCurrentSynchronizationContext());
            System.Windows.Threading.Dispatcher.PushFrame(frame);
            return connecting.Exception?.GetBaseException().Message ?? "";
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(before); vm.Disconnect();
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); foreach (var f in new[] { db, db + "-wal", db + "-shm" }) { try { File.Delete(f); } catch { } }
        }
    }
}
