// A sand gate stuck open after the weighing: the PLC counts it nowhere. The program must say so, record it, and on the operator's word lower the next batch.
using Propeton.Infrastructure.Recovery;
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
        var tooMany = await vm.CompensateAggAsync(2);
        var (ok, detail) = await vm.CompensateAggAsync(2, 215m);
        check(!tooMany.Ok && ok && fake.Dm[Word("AG2HATA")] == 900, $"Excess: compensation adds to the material's correction, never above 90% of its target (AG2HATA {fake.Dm[Word("AG2HATA")]}) {detail}");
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
        // next cycle: the operator types a quantity
        fake.Dm[Word("AGR1PER")] = 3; fake.Dm[Word("ANAPER")] = 4; fake.Dm[Word("AGR1LCR")] = 0; fake.Dm[Word("AG1DARA")] = 0; await vm.TickAsync();
        for (int k = 1; k <= 4; k++) fake.Dm[Word($"AG{k}TOP")] = 3000;
        fake.Dm[Word("AG1DARA")] = 4000; fake.Dm[Word("AGR1LCR")] = 4000; await vm.TickAsync(); await vm.TickAsync();
        fake.Dm[Word("AGR1LCR")] = 4800; await vm.TickAsync(); await vm.TickAsync(); await vm.TickAsync();
        await vm.ExcessHold; await vm.TickAsync();
        // the operator says how much of it was this material (200 kg read, at most that)
        fake.Dm[Word("AG2HATA")] = 0;
        var tooMuch = await vm.CompensateAggAsync(2, 300m);
        check(!tooMuch.Ok && fake.Dm[Word("AG2HATA")] == 0, "Excess: a quantity above the excess read is refused " + tooMuch.Detail);
        var part = await vm.CompensateAggAsync(2, 100m);
        check(part.Ok && fake.Dm[Word("AG2HATA")] == 400, $"Excess: the quantity the operator typed is what comes off the next batch (AG2HATA {fake.Dm[Word("AG2HATA")]}) {part.Detail}");
        await vm.ContinueAfterExcessAsync();
        fake.Dm[577] = 0; fake.Dm[581] = 0; fake.Dm[Word("ANAPER")] = 3; await vm.TickAsync();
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

    /// <summary>One compensation per excess, never a guess: a lost reply, a double press, an old window, an unconfirmed hold, a quantity over the limit.</summary>
    public static async Task RunSafetyAsync(Action<bool, string> check, TagCatalog cat)
    {
        var db = Path.Combine(Path.GetTempPath(), "compsafe-" + Guid.NewGuid().ToString("N") + ".sqlite");
        var store = new SqlitePlantStore(db); store.Initialize();
        var s = new SettingsService(store); s.Set("production.multi_cycle", "true", "sim"); s.Set("plc.gain_agg", "0.25", "sim");
        store.AuthorizeController("sim", new string('a', 64), "ref");
        for (int i = 1; i <= 4; i++) store.SetSiloSelected(i, i == 4);
        var fake = new FakeHostLinkPlc(); fake.Cio[64] = 0b11;
        var vm = new MonitorViewModel(cat, store, s, (x, a) => SerialTransportFactory.Wrap(fake, a)) { LicenceCheck = () => true };
        var raised = new List<AggExcessInfo>(); vm.AggExcessRaised += x => raised.Add(x);
        await vm.ConnectAndVerifyAsync(); await vm.TickAsync();
        int Word(string n) => cat.Get(n).Address.Word;
        await vm.StartProductionAsync(new RecipeForm(0, 50, "300", "300", new decimal[] { 710, 300, 525, 500 }, new decimal[] { 0, 0, 0, 260 }, 215, 1.5m, 0), new ProductionOrder(8m, "", "", "", "", ""));
        fake.Dm[Word("ANAPER")] = 9; for (int k = 1; k <= 4; k++) fake.Dm[Word($"AG{k}IST")] = 1000;
        // cycle n: weighed in full, then 2000 raw (500 kg) more falls in
        async Task<AggExcessInfo> ExcessCycle(int n)
        {
            fake.Dm[577] = 0; fake.Dm[581] = 0; fake.Dm[Word("AGR1PER")] = (ushort)n; fake.Dm[Word("MXPER")] = (ushort)n; fake.Dm[Word("AGR1LCR")] = 0; fake.Dm[Word("AG1DARA")] = 0; fake.Dm[Word("AG2HATA")] = 0;
            await vm.TickAsync();
            for (int k = 1; k <= 4; k++) fake.Dm[Word($"AG{k}TOP")] = (ushort)(1000 * n);
            fake.Dm[Word("AG1DARA")] = 4000; fake.Dm[Word("AGR1LCR")] = 4000; await vm.TickAsync(); await vm.TickAsync();
            fake.Dm[Word("AGR1LCR")] = 6000; var had = raised.Count; await vm.TickAsync(); await vm.TickAsync(); await vm.TickAsync();
            await vm.ExcessHold; await vm.TickAsync();
            return raised.Count > had ? raised[^1] : new AggExcessInfo(0, false, false, Array.Empty<(int, string)>());
        }
        ushort Hata() => fake.Dm[Word("AG2HATA")];
        string Events()
        {
            using var c = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=" + db); c.Open();
            using var q = c.CreateCommand(); q.CommandText = "select group_concat(event_kind) from connection_events"; return Convert.ToString(q.ExecuteScalar()) ?? "";
        }

        var first = await ExcessCycle(1);
        var over = await vm.CompensateAggAsync(2, 300m, first.Id);
        check(!over.Ok && Hata() == 0 && over.Detail.Contains("225"), "Comp safety: more than the material allows is refused with the limit, not reduced silently " + over.Detail);
        fake.LoseWriteReply = true;
        var lost = await vm.CompensateAggAsync(2, 100m, first.Id);
        fake.LoseWriteReply = false;
        var retry = await vm.CompensateAggAsync(2, 100m, first.Id);
        check(!lost.Ok && !retry.Ok && Hata() == 400, $"Comp safety: a lost reply after the write is never sent again (AG2HATA {Hata()}) {lost.Detail} / {retry.Detail}");
        check(Events().Contains("AGG_COMP_PENDING") && Events().Contains("AGG_COMP_UNKNOWN"), "Comp safety: the attempt is recorded before the write and its unknown result after");

        var second = await ExcessCycle(2);
        var old = await vm.CompensateAggAsync(2, 100m, first.Id);
        check(!old.Ok && Hata() == 0, "Comp safety: the window of an earlier excess cannot compensate a later one " + old.Detail);
        fake.WriteDelayMs = 200;
        var both = await Task.WhenAll(vm.CompensateAggAsync(2, 100m, second.Id), vm.CompensateAggAsync(2, 100m, second.Id));
        fake.WriteDelayMs = 0;
        check(both.Count(r => r.Ok) == 1 && Hata() == 400, $"Comp safety: a double press compensates once (AG2HATA {Hata()})");

        var third = await ExcessCycle(3);
        fake.Dm[577] = 0; await vm.TickAsync();   // the PLC is not on hold after all
        var unheld = await vm.CompensateAggAsync(2, 100m, third.Id);
        check(third.Holding && !unheld.Ok && Hata() == 0, "Comp safety: nothing is written while the hold is not confirmed " + unheld.Detail);
        vm.Disconnect();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); foreach (var f in new[] { db, db + "-wal", db + "-shm" }) { try { File.Delete(f); } catch { } }
    }

    /// <summary>The compensation is a record of its own: it blocks a second send after a restart, waits for a real hold (whatever the automatic-hold
    /// setting) and takes exactly the typed 200 kg of a 500 kg excess.</summary>
    public static async Task RunDurableAsync(Action<bool, string> check, TagCatalog cat)
    {
        var db = Path.Combine(Path.GetTempPath(), "compdur-" + Guid.NewGuid().ToString("N") + ".sqlite");
        var store = new SqlitePlantStore(db); store.Initialize();
        var s = new SettingsService(store); s.Set("production.multi_cycle", "true", "sim"); s.Set("plc.gain_agg", "0.25", "sim"); s.Set("safety.agg_excess_hold", "false", "sim");
        store.AuthorizeController("sim", new string('a', 64), "ref");
        for (int i = 1; i <= 4; i++) store.SetSiloSelected(i, i == 4);
        var fake = new FakeHostLinkPlc(); fake.Cio[64] = 0b11;
        var vm = new MonitorViewModel(cat, store, s, (x, a) => SerialTransportFactory.Wrap(fake, a)) { LicenceCheck = () => true };
        var raised = new List<AggExcessInfo>(); vm.AggExcessRaised += x => raised.Add(x);
        await vm.ConnectAndVerifyAsync(); await vm.TickAsync();
        int Word(string n) => cat.Get(n).Address.Word;
        await vm.StartProductionAsync(new RecipeForm(0, 50, "300", "300", new decimal[] { 1500, 300, 525, 500 }, new decimal[] { 0, 0, 0, 260 }, 215, 1.5m, 0), new ProductionOrder(8m, "", "", "", "", ""));
        fake.Dm[Word("ANAPER")] = 9; for (int k = 1; k <= 4; k++) fake.Dm[Word($"AG{k}IST")] = (ushort)(k == 1 ? 6000 : 1000);
        async Task<AggExcessInfo> ExcessCycle(int n)
        {
            fake.Dm[577] = 0; fake.Dm[581] = 0; fake.Dm[Word("AGR1PER")] = (ushort)n; fake.Dm[Word("MXPER")] = (ushort)n; fake.Dm[Word("AGR1LCR")] = 0; fake.Dm[Word("AG1DARA")] = 0; fake.Dm[Word("AG1HATA")] = 0;
            await vm.TickAsync();
            for (int k = 1; k <= 4; k++) fake.Dm[Word($"AG{k}TOP")] = (ushort)(1000 * n);
            fake.Dm[Word("AG1DARA")] = 4000; fake.Dm[Word("AGR1LCR")] = 4000; await vm.TickAsync(); await vm.TickAsync();
            fake.Dm[Word("AGR1LCR")] = 6000; await vm.TickAsync(); await vm.TickAsync(); await vm.TickAsync();
            return raised[^1];
        }
        ushort Hata() => fake.Dm[Word("AG1HATA")];
        var all = (From: DateTimeOffset.UtcNow.AddHours(-1), To: DateTimeOffset.UtcNow.AddHours(1));
        var first = await ExcessCycle(1);
        var running = await vm.CompensateAggAsync(1, 200m, first.Id);
        check(!running.Ok && Hata() == 0, "Comp durable: with the automatic hold off, nothing is written while the mixer is not held " + running.Detail);
        fake.Dm[577] = 1; int bit = cat.Get("QAG11AC").Address.Bit, word = cat.Get("QAG11AC").Address.Word; fake.Cio[word] = (ushort)(fake.Cio.GetValueOrDefault(word) | (1 << bit));
        var loading = await vm.CompensateAggAsync(1, 200m, first.Id);
        check(!loading.Ok && Hata() == 0, "Comp durable: a loading output still on blocks it " + loading.Detail);
        fake.Cio[word] = (ushort)(fake.Cio[word] & ~(1 << bit));
        fake.WriteDelayMs = 300;
        var pending = vm.CompensateAggAsync(1, 200m, first.Id);
        var during = await vm.ContinueAfterExcessAsync();
        var space = await vm.ResumeAsync();   // the space bar, the resume button and the resume window all come here
        check(space.Contains("قيد التنفيذ") && fake.Frames.All(f => !(f.Substring(3, 2) == "WD" && f.Substring(5, 4) == "0581")), "Resume: no other way releases the hold while the write is going on " + space);
        var done = await pending; fake.WriteDelayMs = 0;
        check(during.Contains("قيد التنفيذ"), "Comp durable: continue is refused while the compensation is being written " + during);
        var op = store.Compensations(all.From, all.To).SingleOrDefault();
        check(done.Ok && Hata() == 800 && op is { Status: "Verified", RequestedKg: 200, AppliedKg: 200, DetectedKg: 500, Material: 1, BatchNo: 1 },
            $"Comp durable: 200 kg of a 500 kg excess comes off sand only (6000-800 = 1300 kg next), recorded and verified (HATA {Hata()}, {op?.Status})");

        // as after a restart: a row caught while being written is unknown, and its batch is not compensated again
        store.InsertCompensation(op! with { OperationId = "crashed", BatchNo = 2, Cycle = 2, AppliedKg = null, Status = "Writing" });
        store.InsertCompensation(op with { OperationId = "unsent", BatchNo = 7, Cycle = 7, AppliedKg = null, Status = "Pending" });
        store.SettleCompensations();
        var settled = store.Compensations(all.From, all.To);
        check(settled.Single(x => x.OperationId == "crashed").Status == "Unknown" && settled.Single(x => x.OperationId == "unsent").Status == "Cancelled", "Comp durable: after a restart, being-written becomes unknown and never-sent is cancelled");
        var second = await ExcessCycle(2); fake.Dm[577] = 1;
        var again = await vm.CompensateAggAsync(1, 200m, second.Id);
        check(!again.Ok && Hata() == 0, "Comp durable: a batch with an unknown compensation is not sent another " + again.Detail);
        vm.Disconnect();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); foreach (var f in new[] { db, db + "-wal", db + "-shm" }) { try { File.Delete(f); } catch { } }
    }

    /// <summary>A new tare with a new finished weight is read at once, and a real zero is still shown as zero.</summary>
    public static async Task RunFreshTareAsync(Action<bool, string> check, TagCatalog cat)
    {
        var db = Path.Combine(Path.GetTempPath(), "tare-" + Guid.NewGuid().ToString("N") + ".sqlite");
        var store = new SqlitePlantStore(db); store.Initialize(); var s = new SettingsService(store); s.Set("plc.gain_agg", "1", "sim");
        store.AuthorizeController("sim", new string('a', 64), "ref");
        var fake = new FakeHostLinkPlc(); fake.Cio[64] = 0b11; int Word(string n) => cat.Get(n).Address.Word;
        var vm = new MonitorViewModel(cat, store, s, (x, a) => SerialTransportFactory.Wrap(fake, a)) { LicenceCheck = () => true };
        await vm.ConnectAndVerifyAsync(); await vm.TickAsync();
        fake.Dm[Word("AGR1LCR")] = 1200; fake.Dm[Word("AG1DARA")] = 200; await vm.FastTickAsync();
        fake.Frames.Clear(); fake.Dm[Word("AG1OLC")] = 1000; fake.Dm[Word("AG1DARA")] = 1200; await vm.FastTickAsync();
        int tare = Word("AG1DARA");
        bool reread = fake.Frames.Any(f => f.Substring(3, 2) == "RD" && int.Parse(f.Substring(5, 4)) <= tare && tare < int.Parse(f.Substring(5, 4)) + int.Parse(f.Substring(9, 4)));
        check(reread, "Scales: a finished weight makes the tare be read again at once");
        fake.Dm[Word("AGR1LCR")] = 0; await vm.FastTickAsync();
        check(vm.Snapshot!.AggregateKg == 0 && vm.StaleScales == "", "Scales: a zero that was read is shown as zero");
        vm.Disconnect();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); foreach (var f in new[] { db, db + "-wal", db + "-shm" }) { try { File.Delete(f); } catch { } }
    }

    /// <summary>Batch 2 of 3 is refused by the database: the order is produced but not booked until that record is in, once, and the retry
    /// leaves the checkpoint of a newer run alone.</summary>
    public static async Task RunUnsavedMiddleAsync(Action<bool, string> check, TagCatalog cat)
    {
        var dir = Directory.CreateTempSubdirectory("unsaved-").FullName; var db = Path.Combine(dir, "p.sqlite");
        var store = new SqlitePlantStore(db); store.Initialize(); var s = new SettingsService(store); s.Set("production.multi_cycle", "true", "sim");
        store.AuthorizeController("sim", new string('a', 64), "ref");
        for (int i = 1; i <= 4; i++) store.SetSiloSelected(i, i == 4);
        void Sql(string text) { using var c = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=" + db); c.Open(); using var q = c.CreateCommand(); q.CommandText = text; q.ExecuteNonQuery(); }
        string Status() { using var c = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=" + db); c.Open(); using var q = c.CreateCommand(); q.CommandText = "select status||' '||(select count(*) from batch_consumption) from live_batches"; return Convert.ToString(q.ExecuteScalar()) ?? ""; }
        var fake = new FakeHostLinkPlc(); fake.Cio[64] = 0b11; int Word(string n) => cat.Get(n).Address.Word;
        var vm = new MonitorViewModel(cat, store, s, (x, a) => SerialTransportFactory.Wrap(fake, a)) { LicenceCheck = () => true, Recovery = new Propeton.Infrastructure.Recovery.RecoveryFiles(dir) };
        await vm.ConnectAndVerifyAsync(); await vm.TickAsync();
        await vm.StartProductionAsync(new RecipeForm(0, 50, "300", "300", new decimal[] { 710, 300, 525, 500 }, new decimal[] { 0, 0, 0, 260 }, 215, 1.5m, 0), new ProductionOrder(6m, "", "", "", "", ""));
        fake.Dm[Word("ANAPER")] = 3;
        for (int n = 1; n <= 3; n++) { fake.Dm[Word("MXPER")] = (ushort)n; fake.Dm[Word("AG1TOP")] = (ushort)(1000 * n); await vm.TickAsync(); }
        Sql("CREATE TRIGGER refuse2 BEFORE INSERT ON batch_consumption WHEN NEW.batch_no=2 BEGIN SELECT RAISE(ABORT,'sim disk error'); END;");
        fake.Cio[59] = 0b10001; await vm.TickAsync(); await vm.TickAsync();
        check(Status() == "COMPLETED_UNSAVED 2" && vm.HasUnsavedConsumption, "Unsaved batch 2 of 3: produced but not reported as booked (" + Status() + ")");
        var newer = Path.Combine(dir, "recovery_inflight.json"); File.WriteAllText(newer, "newer run");
        Sql("DROP TRIGGER refuse2;");
        vm.RestoreRecoveryRetryOnly();
        check(Status() == "COMPLETED 3" && !vm.HasUnsavedConsumption, "Unsaved batch: saved on retry, then the order is complete (" + Status() + ")");
        vm.RestoreRecoveryRetryOnly();
        check(Status() == "COMPLETED 3" && File.Exists(newer), "Unsaved batch: nothing is counted twice and a newer checkpoint stays");
        vm.Disconnect();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); try { Directory.Delete(dir, true); } catch { }
    }

    /// <summary>The ways back to work: none releases during a write, after an unknown result the first request only warns, and only a reading taken
    /// after the request says the hold is gone. Also identity: a day-old row of this run blocks, another run's does not.</summary>
    public static async Task RunResumeAsync(Action<bool, string> check, TagCatalog cat)
    {
        var db = Path.Combine(Path.GetTempPath(), "resume-" + Guid.NewGuid().ToString("N") + ".sqlite");
        var store = new SqlitePlantStore(db); store.Initialize(); var s = new SettingsService(store);
        store.AuthorizeController("sim", new string('a', 64), "ref");
        var fake = new FakeHostLinkPlc(); fake.Cio[64] = 0b11;
        var vm = new MonitorViewModel(cat, store, s, (x, a) => SerialTransportFactory.Wrap(fake, a)) { LicenceCheck = () => true };
        await vm.ConnectAndVerifyAsync(); await vm.TickAsync();
        fake.Cio[59] = 0b0110; fake.Dm[577] = 1; await vm.TickAsync();
        int Releases() => fake.Frames.Count(f => f.Substring(3, 2) == "WD" && f.Substring(5, 4) == "0581");
        fake.Cio[59] = 0b1110;   // the PLC keeps its wait bit
        var stuck = await vm.ResumeAsync();
        check(stuck.Contains("ما زال") && vm.IsHeld && Releases() == 1, "Resume: a release the PLC does not show is not reported as done, nor re-sent " + stuck);
        fake.Cio[59] = 0b0110; fake.Dm[577] = 0; var free = await vm.ResumeAsync();
        check(!vm.IsHeld && free.Contains("عاد"), "Resume: confirmed by a reading after the request " + free);

        fake.Cio[59] = 0b1110; fake.Dm[577] = 1; await vm.TickAsync();   // somebody else's hold
        int sent = Releases(); var other = await vm.ContinueAfterExcessAsync();
        check(Releases() == sent && other.Contains("بأمر آخر"), "Resume: the excess window does not release a hold it did not ask for " + other);
        fake.Cio[59] = 0b0110; fake.Dm[577] = 0; await vm.TickAsync();

        var at = DateTimeOffset.UtcNow.AddHours(-24);
        CompensationOp Op(string id, string run, int? order) => new(id, run, order, 1, 1, 500, 200, null, 0, 800, "x", at, at, "Unknown", 1);
        check(store.TryReserveCompensation(Op("a", "run-A", null)) && !store.TryReserveCompensation(Op("b", "run-A", null) with { Material = 2, CreatedUtc = DateTimeOffset.UtcNow }),
            "Identity: a day later the same run and cycle is refused, also from the panel and for another material");
        check(store.TryReserveCompensation(Op("c", "run-B", null)), "Identity: another run with the same batch number is allowed");
        store.SetCompensationStatus("c", "Cancelled");
        check(store.TryReserveCompensation(Op("d", "run-B", null)), "Identity: one that was certainly not sent may be tried again");
        var both = await Task.WhenAll(Enumerable.Range(0, 4).Select(i => Task.Run(() => store.TryReserveCompensation(Op("p" + i, "run-C", 7)))));
        check(both.Count(x => x) == 1, "Identity: of several at once exactly one reserves");
        vm.Disconnect();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); foreach (var f in new[] { db, db + "-wal", db + "-shm" }) { try { File.Delete(f); } catch { } }
    }

    /// <summary>Fine-weigh tuning learns from confirmed weights only, and not from a batch a compensation shortened.</summary>
    public static async Task RunTuneAsync(Action<bool, string> check, TagCatalog cat)
    {
        async Task<(int Before, int After, string Status)> Run(bool multi, bool compensated)
        {
            var db = Path.Combine(Path.GetTempPath(), "tune-" + Guid.NewGuid().ToString("N") + ".sqlite");
            var store = new SqlitePlantStore(db); store.Initialize(); var s = new SettingsService(store);
            s.Set("weighing.auto_fine_tune", "true", "sim"); if (multi) s.Set("production.multi_cycle", "true", "sim");
            store.AuthorizeController("sim", new string('a', 64), "ref");
            for (int i = 1; i <= 4; i++) store.SetSiloSelected(i, i == 4);
            var fake = new FakeHostLinkPlc(); fake.Cio[64] = 0b11; int Word(string n) => cat.Get(n).Address.Word;
            var vm = new MonitorViewModel(cat, store, s, (x, a) => SerialTransportFactory.Wrap(fake, a)) { LicenceCheck = () => true };
            await vm.ConnectAndVerifyAsync(); await vm.TickAsync();
            int before = s.GetInt("recipe.fine_kg.ag1");
            await vm.StartProductionAsync(new RecipeForm(0, 50, "300", "300", new decimal[] { 710, 0, 0, 0 }, new decimal[] { 0, 0, 0, 260 }, 215, 0m, 0), new ProductionOrder(multi ? 6m : 2m, "", "", "", "", ""));
            fake.Dm[Word("ANAPER")] = (ushort)(multi ? 3 : 1);
            if (compensated)
            {
                using var c = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=" + db); c.Open(); using var q = c.CreateCommand(); q.CommandText = "select id from live_batches"; int id = Convert.ToInt32(q.ExecuteScalar());
                store.InsertCompensation(new CompensationOp("t", "r", id, 0, 1, 500, 200, 200, 0, 800, "x", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, "Verified", 1));
            }
            await vm.TickAsync();
            // one batch well over its sand target; several batches reported by a single jump of the run totals (their split is a guess)
            fake.Dm[Word("AG1OLC")] = 5400; fake.Dm[Word("AG1TOP")] = 16200; fake.Dm[Word("CM4TOP")] = 4000; fake.Dm[Word("SU1TOP")] = 4000;
            await vm.TickAsync(); fake.Cio[59] = 0b10001; await vm.TickAsync(); await vm.TickAsync();
            var status = string.Join(",", store.LoadConsumption(DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddHours(1)).Select(r => r.Status).Distinct());
            int after = s.GetInt("recipe.fine_kg.ag1");
            vm.Disconnect();
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); foreach (var f in new[] { db, db + "-wal", db + "-shm" }) { try { File.Delete(f); } catch { } }
            return (before, after, status);
        }
        var sure = await Run(false, false);
        check(sure.Status == "COMPLETE" && sure.After != sure.Before, $"Tuning: a confirmed batch is learnt from ({sure.Before} -> {sure.After}, {sure.Status})");
        var guess = await Run(true, false);
        check(guess.Status != "COMPLETE" && guess.After == guess.Before, $"Tuning: estimated weights change nothing ({guess.Before} -> {guess.After}, {guess.Status})");
        var cut = await Run(false, true);
        check(cut.Status == "COMPLETE" && cut.After == cut.Before, $"Tuning: a batch shortened by a compensation teaches nothing ({cut.Before} -> {cut.After})");
    }

    /// <summary>One silent scale neither freezes the others nor shows as zero; an unconfirmed compensation needs a named review; the port is released.</summary>
    public static async Task RunFinalAsync(Action<bool, string> check, TagCatalog cat)
    {
        var db = Path.Combine(Path.GetTempPath(), "final-" + Guid.NewGuid().ToString("N") + ".sqlite");
        var store = new SqlitePlantStore(db); store.Initialize(); var s = new SettingsService(store);
        store.AuthorizeController("sim", new string('a', 64), "ref");
        var fake = new FakeHostLinkPlc(); fake.Cio[64] = 0b11; int Word(string n) => cat.Get(n).Address.Word;
        var wire = new Dropping(fake);
        var vm = new MonitorViewModel(cat, store, s, (x, a) => SerialTransportFactory.Wrap(wire, a)) { LicenceCheck = () => true };
        await vm.ConnectAndVerifyAsync(); await vm.TickAsync();
        fake.Cio[59] = 0b0110; fake.Dm[Word("AGR1LCR")] = 400; fake.Dm[Word("CMLCR")] = 100; await vm.TickAsync(); await vm.FastTickAsync();
        int cement = vm.Snapshot.CementKg, sand = vm.Snapshot.AggregateKg;
        // the four live scales share one frame (D128..D148): a silent frame must leave all four as they were, never zero
        wire.Silent = Word("CMLCR"); fake.Dm[Word("AGR1LCR")] = 800; fake.Dm[Word("CMLCR")] = 900;
        await vm.FastTickAsync();
        check(cement > 0 && vm.Snapshot.AggregateKg == sand && vm.Snapshot.CementKg == cement, $"Scales: a silent weight frame shows no false zero ({sand}/{cement} -> {vm.Snapshot.AggregateKg}/{vm.Snapshot.CementKg})");
        wire.Silent = -1;
        check(MainWindowLine("cement 3 s", true).Contains("وزن قديم") && MainWindowLine("cement 3 s", true).Contains("لم تُحفظ") && MainWindowLine(null, false) == "", "Status bar: old weights and unsaved batches are both said");

        // unconfirmed compensation of this run: pressing again is not a review
        fake.Dm[577] = 1; fake.Cio[59] = 0b0110; await vm.TickAsync();
        store.SetRuntime("run_id", "run-now");
        store.InsertCompensation(new CompensationOp("u1", "run-now", null, 1, 1, 500, 200, null, 0, 800, "x", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, "Unknown", 1));
        int Releases() => fake.Frames.Count(f => f.Substring(3, 2) == "WD" && f.Substring(5, 4) == "0581");
        var first = await vm.ResumeAsync(); var second = await vm.ResumeAsync();
        check(Releases() == 0 && first.Contains("مجهولة") && second.Contains("مجهولة"), "Review: two presses release nothing");
        vm.ConfirmCompensationReview = _ => true; fake.Dm[577] = 0;
        await vm.ResumeAsync();
        check(Releases() == 1 && store.UnreviewedCompensation("run-now") is null, "Review: after the named review the operator's press releases, once");

        var closing = System.Diagnostics.Stopwatch.StartNew(); wire.SlowClose = 3000; vm.Disconnect(); var took = closing.ElapsedMilliseconds;
        check(took < 1000, $"Link: closing a slow port does not hold the window ({took} ms)");
        wire.SlowClose = 0;
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); foreach (var f in new[] { db, db + "-wal", db + "-shm" }) { try { File.Delete(f); } catch { } }
    }
    /// <summary>0.10.55: one silent finished-weight word must not freeze the other scales during the long status read; a batch that
    /// cannot be stored is reported as such, once.</summary>
    public static async Task Run55Async(Action<bool, string> check, TagCatalog cat)
    {
        var db = Path.Combine(Path.GetTempPath(), "v55-" + Guid.NewGuid().ToString("N") + ".sqlite");
        var store = new SqlitePlantStore(db); store.Initialize(); var s = new SettingsService(store);
        store.AuthorizeController("sim", new string('a', 64), "ref");
        var fake = new FakeHostLinkPlc(); fake.Cio[64] = 0b11; int Word(string n) => cat.Get(n).Address.Word;
        var wire = new Dropping(fake);
        var vm = new MonitorViewModel(cat, store, s, (x, a) => SerialTransportFactory.Wrap(wire, a)) { LicenceCheck = () => true };
        await vm.ConnectAndVerifyAsync(); await vm.TickAsync();
        fake.Cio[59] = 0b0110; fake.Dm[Word("AGR1LCR")] = 300; await vm.TickAsync();
        var seen = new List<int>(); vm.WeightsRefreshed += () => { seen.Add(vm.Snapshot.AggregateKg); fake.Dm[Word("AGR1LCR")] += 10; };
        // the four scales come in one frame; what used to freeze them is any other part of the short read going silent
        wire.Latency = 30; wire.SilentCio = cat.Get("QKT1ST").Address.Word; await vm.TickAsync();
        check(seen.Count >= 2 && seen.Distinct().Count() >= 2, $"0.10.55/06: with the output words silent the weights still move inside the status read ({seen.Count} updates)");
        int before = vm.Snapshot.AggregateKg; fake.Dm[Word("AGR1LCR")] += 50; bool fast = await vm.FastTickAsync();
        check(fast && vm.Snapshot.AggregateKg != before, $"0.10.55/07: and on the fast read ({before} -> {vm.Snapshot.AggregateKg})");
        // water taken from its own word, in its own frame: losing it marks water only
        wire.SilentCio = -1; s.Set("plc.tag.water_weight", "ANAPER"); fake.Dm[Word("ANAPER")] = 40; await vm.TickAsync(); await vm.FastTickAsync();
        int water = vm.Snapshot.WaterKg, agg = vm.Snapshot.AggregateKg;
        wire.Silent = Word("ANAPER"); seen.Clear(); fake.Dm[Word("AGR1LCR")] += 100; await vm.TickAsync(); await vm.FastTickAsync();
        check(vm.Snapshot.AggregateKg > agg && vm.Snapshot.WaterKg == water && vm.StaleScales.Contains("الماء") && seen.Count >= 2,
            $"0.10.55/08: water silent, the others live and water dated (agg {agg}->{vm.Snapshot.AggregateKg}, water {water}->{vm.Snapshot.WaterKg}, {vm.StaleScales})");
        wire.Silent = -1; wire.Latency = 0; s.Set("plc.tag.water_weight", "");

        // a port that takes 4 s to close is not opened again meanwhile, and the window is not held
        int made = 0; var slow = new Dropping(fake) { SlowClose = 4000 };
        var cv = new MonitorViewModel(cat, store, s, (x, a) => { made++; return SerialTransportFactory.Wrap(slow, a); }) { LicenceCheck = () => true };
        await cv.ConnectAndVerifyAsync(); slow.SlowClose = 4000;
        var clock = System.Diagnostics.Stopwatch.StartNew(); var a1 = cv.ConnectAndVerifyAsync(); var a2 = cv.ConnectAndVerifyAsync(); long held = clock.ElapsedMilliseconds;
        var res = await a1;
        check(ReferenceEquals(a1, a2) && held < 1000 && !res.Ok && made == 1 && cv.IsPortClosing && res.Detail.Contains("لم يتحرر"), $"0.10.55/11,12: still closing after 2.5 s: one port only, said so, repeated presses are one attempt (ports {made}, held {held} ms)");
        cv.Connect(); check(made == 1 && !cv.IsLinkOpen, "0.10.55/11: nor by the plain connect");
        await Task.Delay(2000); slow.SlowClose = 0;
        var again = await cv.ConnectAndVerifyAsync();
        check(again.Ok && made == 2 && cv.IsLinkAnswering, "0.10.55/12: once released, the next press connects");
        // the answer of a link that was closed meanwhile changes nothing
        slow.Latency = 40; var late = cv.TickAsync(); await Task.Delay(60); cv.Disconnect(); await late;
        check(!cv.Snapshot.Connected && !cv.IsLinkAnswering && cv.Table is null, "0.10.55/13: a late answer of the old link does not bring it back");
        slow.Latency = 0; var c2 = cv.ConnectAndVerifyAsync(); cv.Disconnect(); var cancelled = await c2;
        check(!cv.IsLinkOpen || cancelled.Ok == cv.IsLinkAnswering, "0.10.55/12: disconnecting while connecting leaves no half-open link");
        vm.Disconnect();

        // five batches, the third refused by the database
        var rv = new MonitorViewModel(cat, store, s) { Recovery = new RecoveryFiles(Path.Combine(Path.GetTempPath(), "v55r-" + Guid.NewGuid().ToString("N"))) };
        void Sql(string sql) { using var c = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=" + db); c.Open(); using var q = c.CreateCommand(); q.CommandText = sql; q.ExecuteNonQuery(); }
        Sql("create trigger refuse3 before insert on batch_consumption when new.batch_no=3 begin select raise(abort,'disk'); end");
        var at = DateTimeOffset.UtcNow; var events = new List<ConsumptionRecord>(); rv.BatchRecorded += r => events.Add(r);
        var recs = Enumerable.Range(1, 5).Select(n => new ConsumptionRecord(0, null, n, at.AddMinutes(n), at.AddMinutes(n + 1), "COMPLETE_PANEL", "R", 1m, "", "", "", "", "", 1,
            new List<ConsumptionItem> { new("AGG", "ركام 1", null, 100m) }) { RunKey = "five-" + n }).ToList();
        typeof(MonitorViewModel).GetMethod("PersistRun", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(rv, new object[] { recs });
        check(rv.LastRun.IsPartial && rv.LastRun.Total == 5 && rv.LastRun.Saved.SequenceEqual(new[] { 1, 2, 4, 5 }) && rv.LastRun.Pending.SequenceEqual(new[] { 3 }) && events.Count == 1,
            $"0.10.55/02: four saved, batch 3 named as waiting ({rv.LastRun.Describe()})");
        check(Propeton.Desktop.ViewModels.RunSummary.Numbers(rv.LastRun.Saved) == "1، 2، 4، 5" && rv.CommandMessage.Contains("بانتظار"), "0.10.55/02: no invented range, and no plain success message");
        Sql("drop trigger refuse3"); rv.RestoreRecoveryRetryOnly(); rv.RestoreRecoveryRetryOnly();
        check(events.Count == 1 && !rv.HasUnsavedConsumption && rv.CommandMessage.Contains("✓") && store.LoadConsumption(at, at.AddHours(1)).Count == 5,
            $"0.10.55/03: the retry stores it once without announcing again ({events.Count}, {store.LoadConsumption(at, at.AddHours(1)).Count})");

        // the program dies while nothing can be stored: the next start stores each batch once
        var dir = Path.Combine(Path.GetTempPath(), "v55k-" + Guid.NewGuid().ToString("N"));
        Sql("delete from batch_consumption_items; delete from batch_consumption");
        Sql("create trigger refuseall before insert on batch_consumption begin select raise(abort,'disk'); end");
        var dying = new MonitorViewModel(cat, store, s) { Recovery = new RecoveryFiles(dir) };
        typeof(MonitorViewModel).GetMethod("PersistRun", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(dying, new object[] { recs });
        Sql("drop trigger refuseall");
        new MonitorViewModel(cat, store, s) { Recovery = new RecoveryFiles(dir) }.RestoreRecovery();
        new MonitorViewModel(cat, store, s) { Recovery = new RecoveryFiles(dir) }.RestoreRecovery();
        check(store.LoadConsumption(at, at.AddHours(1)).Count == 5, $"0.10.55/16,17,18: after a death during saving, two restarts store five batches once ({store.LoadConsumption(at, at.AddHours(1)).Count})");

        Sql("create trigger noid before insert on runtime_state begin select raise(abort,'disk'); end; delete from runtime_state");
        var id = typeof(MonitorViewModel).GetMethod("RunId", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        check(id.Invoke(new MonitorViewModel(cat, store, s), null) is null, "0.10.55/14: a run identity that cannot be kept is no identity (the compensation is refused)");
        Sql("drop trigger noid");

        // long run: many reads, reconnects, redraws and windows must not pile anything up
        var soak = new MonitorViewModel(cat, store, s, (x, a) => SerialTransportFactory.Wrap(new Dropping(fake), a)) { LicenceCheck = () => true };
        await soak.ConnectAndVerifyAsync();
        async Task Work(int rounds)
        {
            for (int r = 0; r < rounds; r++)
            {
                for (int i = 0; i < 20; i++) { fake.Dm[Word("AGR1LCR")] = (ushort)(100 + i); await soak.TickAsync(); for (int f = 0; f < 5; f++) await soak.FastTickAsync(); }
                await soak.ConnectAndVerifyAsync();
            }
        }
        (long Heap, int Handles, int Threads) Measure()
        {
            GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
            using var p = System.Diagnostics.Process.GetCurrentProcess(); return (GC.GetTotalMemory(true) / 1024, p.HandleCount, p.Threads.Count);
        }
        await Work(5); var m0 = Measure(); await Work(25); var m1 = Measure();
        Console.WriteLine($"RESOURCES heapKB {m0.Heap}->{m1.Heap} handles {m0.Handles}->{m1.Handles} threads {m0.Threads}->{m1.Threads} (500 full reads, 2500 fast, 25 reconnects)");
        check(m1.Heap - m0.Heap < 4096 && m1.Handles - m0.Handles < 100 && m1.Threads - m0.Threads < 10, $"0.10.55/21: resources stay level (heap +{m1.Heap - m0.Heap} KB, handles {m1.Handles - m0.Handles:+0;-0;0}, threads {m1.Threads - m0.Threads:+0;-0;0})");
        // a reading drawn twice is timed once
        await soak.ConnectAndVerifyAsync(); await soak.TickAsync(); await soak.FastTickAsync();
        Propeton.Infrastructure.Diagnostics.PerfStats.Reset(); await soak.FastTickAsync();
        long Gaps() => Propeton.Infrastructure.Diagnostics.PerfStats.Snapshot().FirstOrDefault(x => x.Key == "gap.agg")?.Samples ?? 0;
        var apply = typeof(MonitorViewModel).GetMethod("HoldScales", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        var once = new Dictionary<string, TagValue> { [StageMap.LiveScale[0]] = new(StageMap.LiveScale[0], 5, SignalQuality.Fresh, DateTimeOffset.UtcNow.AddSeconds(1)) };
        long gaps0 = Gaps(); apply.Invoke(soak, new object[] { (1, 1, 1, 1), once }); apply.Invoke(soak, new object[] { (1, 1, 1, 1), once });
        check(gaps0 == 1 && Gaps() == 2, $"0.10.55/§10: one read is one gap sample, drawn once or twice ({gaps0} then {Gaps()})");
        soak.Disconnect();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); foreach (var f in new[] { db, db + "-wal", db + "-shm" }) { try { File.Delete(f); } catch { } }
    }

    private static string MainWindowLine(string? stale, bool unsaved) => Propeton.Desktop.MainWindow.WarningLine(stale, unsaved);
    private sealed class Dropping(FakeHostLinkPlc plc) : ISerialTransport
    {
        public int Silent = -1, SilentCio = -1, SlowClose, Latency;
        public async Task<string> ExchangeAsync(string frame, TimeSpan timeout, CancellationToken ct = default)
        {   // a read that covers the silent word gets no answer
            if (Silent >= 0 && frame.Substring(3, 2) == "RD") { int start = int.Parse(frame.Substring(5, 4)), n = int.Parse(frame.Substring(9, 4)); if (Silent >= start && Silent < start + n) throw new TimeoutException("silent"); }
            if (SilentCio >= 0 && frame.Substring(3, 2) == "RR") { int start = int.Parse(frame.Substring(5, 4)), n = int.Parse(frame.Substring(9, 4)); if (SilentCio >= start && SilentCio < start + n) throw new TimeoutException("silent"); }
            if (Latency > 0) await Task.Delay(Latency, ct);
            return await plc.ExchangeAsync(frame, timeout, ct);
        }
        public async ValueTask DisposeAsync() { if (SlowClose > 0) await Task.Delay(SlowClose); }
    }

    /// <summary>A lost link must not print zeros as if the scales were empty: the last read weights stay, marked as not live.</summary>
    public static async Task RunLostLinkAsync(Action<bool, string> check, TagCatalog cat)
    {
        var db = Path.Combine(Path.GetTempPath(), "lost-" + Guid.NewGuid().ToString("N") + ".sqlite");
        var store = new SqlitePlantStore(db); store.Initialize(); var s = new SettingsService(store);
        store.AuthorizeController("sim", new string('a', 64), "ref");
        var fake = new FakeHostLinkPlc(); fake.Cio[64] = 0b11;
        var vm = new MonitorViewModel(cat, store, s, (x, a) => SerialTransportFactory.Wrap(fake, a)) { LicenceCheck = () => true };
        await vm.ConnectAndVerifyAsync();
        fake.Dm[cat.Get("AGR1LCR").Address.Word] = 1234;
        await vm.TickAsync(); await vm.TickAsync();
        int before = vm.Snapshot!.AggregateKg;
        fake.Silent = true; await vm.TickAsync(); await vm.TickAsync();
        check(before > 0 && !vm.Snapshot!.Connected && vm.Snapshot.AggregateKg == before, $"Lost link: the last weight stays and is marked not live, no false zero ({before} -> {vm.Snapshot!.AggregateKg})");
        vm.Disconnect();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); foreach (var f in new[] { db, db + "-wal", db + "-shm" }) { try { File.Delete(f); } catch { } }
    }

    /// <summary>A recorded excess is part of the run that survives a restart or a power cut.</summary>
    public static void CheckExcessSurvivesRestart(Action<bool, string> check)
    {
        var first = new ConsumptionRecorder();
        first.Import(new ConsumptionRecorder.Saved(DateTimeOffset.UtcNow, null, new(), new(), new(), new(), new(), 0, new()));
        first.NoteExcess(2, 300m);
        var file = System.Text.Json.JsonSerializer.Serialize(first.Export());
        var second = new ConsumptionRecorder();
        second.Import(System.Text.Json.JsonSerializer.Deserialize<ConsumptionRecorder.Saved>(file)!);
        var kept = System.Text.Json.JsonSerializer.Serialize(second.Export());
        check(kept.Contains("\"Over\":{\"2\":300}"), "Excess: survives a restart with the run " + kept);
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
