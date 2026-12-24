// A whole 50 m³ pour against the wire-level fake PLC. The ladder part is a model of the weighing sequence as read from PI150-04T (not the real PLC):
// cumulative aggregate scale, tare taken before each item, run totals, mixer cycle counter, and the cement start cap with its carried error (MAIN#335/340/642).
using System.IO;
using Propeton.Desktop.ViewModels;
using Propeton.Domain;
using Propeton.Infrastructure.Database;
using Propeton.Infrastructure.Plc;
using Propeton.Infrastructure.Reports;
using Propeton.TestSupport;

static class PourSim
{
    public static async Task RunAsync(Action<bool, string> check, TagCatalog cat, int cementCap, bool linkDrop = false, bool keep = true, int flight = 563)
    {
        var db = Path.Combine(Path.GetTempPath(), "pour-" + Guid.NewGuid().ToString("N") + ".sqlite");
        var store = new SqlitePlantStore(db); store.Initialize();
        var s = new SettingsService(store);
        const decimal GA = 0.28125m, GC = 0.046875m, GW = 0.028125m, GK = 0.01m;
        foreach (var (k, v) in new[] { ("plc.gain_agg", "0.28125"), ("plc.gain_cem", "0.046875"), ("plc.gain_wat", "0.028125"), ("plc.gain_add", "0.01"), ("production.auto_reset_delay_s", "2") })
            check(s.Set(k, v, "sim") is null, "Pour50: setting " + k);
        if (!keep) check(s.Set("production.keep_cement_compensation", "false", "sim") is null, "Pour50: the automatic keeping can be switched off");
        store.AuthorizeController("sim", new string('a', 64), "ref");
        for (int i = 1; i <= 4; i++) store.SetSiloSelected(i, i == 4);
        var fake = new FakeHostLinkPlc { ResetClears = true };
        var vm = new MonitorViewModel(cat, store, s, (x, a) => SerialTransportFactory.Wrap(fake, a)) { LicenceCheck = () => true };
        var alarms = new SortedSet<string>(); var over = new List<string>(); vm.OverweightRaised += st => over.Add(st.Level.ToString());
        int tableBad = 0, tableSeen = 0, counterBad = 0; string firstBad = "";
        int Lcr(int word) => fake.Dm.GetValueOrDefault(word);
        void Set(int word, int v) => fake.Dm[word] = (ushort)Math.Max(0, v);
        void Out(int word, int bit, bool on) => fake.Cio[word] = (ushort)(on ? fake.Cio.GetValueOrDefault(word) | (1 << bit) : fake.Cio.GetValueOrDefault(word) & ~(1 << bit));
        void Total(int word, int add) { int v = fake.Dm.GetValueOrDefault(word) | (fake.Dm.GetValueOrDefault(word + 1) << 16); v += add; fake.Dm[word] = (ushort)(v & 0xFFFF); fake.Dm[word + 1] = (ushort)(v >> 16); }
        async Task Tick() { await vm.TickAsync(); foreach (var a in vm.OperatorAlarms) alarms.Add(a.Code); }

        fake.Cio[64] = 0b11;   // ISYSOK + computer (auto) mode
        var rnd = new Random(11);
        // residue left in each empty scale (raw units)
        const int emptyAgg = 20, emptyCem = 200, emptyWat = 30, emptyAdd = 2;
        Set(144, emptyAgg); Set(146, emptyCem); Set(147, emptyWat); Set(148, emptyAdd);
        // cement: more is still falling when the screw stops (flight) than the start cap lets the PLC carry
        int lastErr = 0; fake.Dm[377] = (ushort)flight;   // CM4INC: what the previous order learned
        foreach (var w in new[] { 566, 567, 568, 569 }) fake.Dm[w] = (ushort)cementCap;

        var truth = new List<(decimal Agg1, decimal Agg2, decimal Agg3, decimal Agg4, decimal Cem, decimal Wat, decimal Add)>();
        var recipe = new RecipeForm(0, 50, "300", "300", new decimal[] { 710, 300, 525, 365 }, new decimal[] { 0, 0, 0, 260 }, 215, 1.5m, 0);
        await vm.ConnectAndVerifyAsync(); await Tick();
        var start = await vm.StartProductionAsync(recipe, new ProductionOrder(50m, "زبون 50", "الموقع", "ش1", "سائق", "", "", 0, "500", 2m));
        check(start?.Outcome == CommandOutcome.Acknowledged && vm.Order is { Split.Count: 25 }, "Pour50: 50 m3 is split into 25 batches of 2 m3 and started (" + vm.CommandMessage + ")");

        // One item: tare, gate on, the scale rises, gate off, the finished weight is stored and added to the run total.
        async Task Weigh(string rowKey, int lcrWord, int dara, int olc, int top, int cio, int bit, int net, decimal gain, int batch)
        {
            int tare = Lcr(lcrWord); Set(dara, tare); Set(olc, 0); Out(cio, bit, true);
            foreach (var part in new[] { net * 45 / 100, net * 80 / 100, net })
            {
                Set(lcrWord, tare + part); Set(olc, part); await Tick();
                var row = fake.Silent ? null : vm.Table?.Rows.FirstOrDefault(r => r.Key == rowKey);
                if (row is not null) { tableSeen++; if (Math.Abs(row.Measured - part * gain) > 1m) { tableBad++; if (firstBad == "") firstBad = $"batch {batch} {rowKey}: table {row.Measured:0.#} scale {part * gain:0.#}"; } }
            }
            Out(cio, bit, false); await Tick(); Total(top, net);
        }

        int done = 0, runs = 0, guardRuns = 0;
        while (done < 25 && guardRuns++ < 4)
        {
            int n = fake.Dm[31]; runs++;
            var t = Enumerable.Range(16, 13).ToDictionary(w => w, w => (int)fake.Dm.GetValueOrDefault(w));
            check(Math.Abs(t[16] * GA - 1420) < 0.2m && Math.Abs(t[17] * GA - 600) < 0.2m && Math.Abs(t[18] * GA - 1050) < 0.2m && Math.Abs(t[19] * GA - 730) < 0.2m && t[22] == 0 && t[23] == 0 && t[24] == 0 && Math.Abs(t[25] * GC - 520) < 0.05m && Math.Abs(t[26] * GW - 430) < 0.05m && Math.Abs(t[28] * GK - 3) < 0.01m,
                $"Pour50: run {runs} writes one batch of targets for {n} cycles (D31)");
            for (int w = 32; w < 60; w++) fake.Dm[w] = 0;
            if (fake.Dm[377] > fake.Dm[569]) fake.Dm[377] = fake.Dm[569];       // MAIN#642, at every START
            for (int cycle = 1; cycle <= n; cycle++)
            {
                fake.Dm[165] = (ushort)cycle; await Tick();
                if (linkDrop && runs == 1 && cycle == 6) fake.Silent = true;                 // the cable drops for three whole batches
                if (linkDrop && runs == 1 && cycle == 9) { fake.Silent = false; await Tick(); await Tick(); }
                if (!fake.Silent && vm.Table is { } tb && tb.BatchNo != done + 1) counterBad++;
                var net = new int[4];
                for (int b = 0; b < 4; b++)
                {
                    net[b] = t[16 + b] + rnd.Next(-25, 26);
                    await Weigh("AGG" + (b + 1), 144, 672, 128 + b, 32 + 2 * b, 72, 2 * b, net[b], GA, done + 1);
                }
                int corrected = t[25] - lastErr, cem = corrected - fake.Dm[377] + flight; lastErr = cem - corrected; fake.Dm[377] = (ushort)(fake.Dm[377] + lastErr);
                await Weigh("CEM4", 146, 1056, 137, 50, 73, 11, cem, GC, done + 1);
                int wat = t[26] + rnd.Next(-70, 71); await Weigh("WAT", 147, 864, 138, 52, 73, 14, wat, GW, done + 1);
                int add = t[28] + rnd.Next(-3, 4); await Weigh("ADD", 148, 960, 140, 56, 74, 1, add, GK, done + 1);
                truth.Add((net[0] * GA, net[1] * GA, net[2] * GA, net[3] * GA, cem * GC, wat * GW, add * GK));
                // everything is discharged into the mixer
                Set(144, emptyAgg); Set(146, emptyCem); Set(147, emptyWat); Set(148, emptyAdd); Out(74, 4, true); await Tick(); Out(74, 4, false); await Tick();
                done++;
            }
            fake.Dm[165] = (ushort)(n + 1);
            fake.Cio[59] = (ushort)(fake.Cio.GetValueOrDefault(59) | 0b10001); await Tick();       // MURTSON + MURTBIT
            for (int i = 0; i < 70 && fake.Dm.GetValueOrDefault(578) != 1; i++) { await Task.Delay(500); await Tick(); }
            check(fake.Dm.GetValueOrDefault(578) == 1, $"Pour50: the PLC is reset by the program after run {runs}");
            fake.Cio[59] = 0; fake.Dm[576] = 0; fake.Dm[578] = 0; fake.Dm[165] = 0; for (int w = 32; w < 60; w++) fake.Dm[w] = 0; for (int w = 128; w < 142; w++) fake.Dm[w] = 0;
            await Tick(); await Tick();
            if (done < 25)
            {
                for (int i = 0; i < 12 && !vm.NextBatchDue; i++) { await Task.Delay(500); await Tick(); }
                check(vm.NextBatchDue, "Pour50: the rest of the order is offered after run " + runs + " (" + vm.OrderHeld + ")");
                var next = await vm.StartNextBatchAsync(); check(next?.Outcome == CommandOutcome.Acknowledged && fake.Dm[31] == 25 - done, "Pour50: the next run starts with the remaining " + (25 - done) + " batches (" + vm.CommandMessage + ")");
            }
        }

        check(done == 25 && runs == 2 && vm.Order is { Completed: 25 }, $"Pour50: 25 batches in {runs} runs, order completed ({vm.Order?.Completed})");
        check(tableBad == 0 && tableSeen > 400, $"Pour50: the table follows the scale while weighing ({tableSeen} readings, {tableBad} off) {firstBad}");
        check(counterBad == 0, "Pour50: the batch counter follows the PLC cycle counter (" + counterBad + " wrong)");
        var recs = store.LoadConsumption(DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddHours(1)).OrderBy(r => r.BatchNo).ToList();
        check(recs.Count == 25 && recs.Select(r => r.BatchNo).SequenceEqual(Enumerable.Range(1, 25)) && recs.All(r => r.Status == "COMPLETE" || linkDrop && r.Status == "COMPLETE_ESTIMATED"), $"Pour50: 25 complete records numbered 1..25 ({recs.Count}: {string.Join(",", recs.Select(r => r.Status).Distinct())})");
        int wrong = 0; string where = "";
        for (int i = 0; i < Math.Min(25, recs.Count); i++)
        {
            var x = truth[i]; decimal Item(string m) => recs[i].Items.Where(it => it.Material == m).Sum(it => it.ActualKg);
            foreach (var (m, want) in new[] { ("ركام 1", x.Agg1), ("ركام 2", x.Agg2), ("ركام 3", x.Agg3), ("ركام 4", x.Agg4), ("سمنت 4", x.Cem), ("ماء", x.Wat), ("مضاف", x.Add) })
                if (Math.Abs(Item(m) - want) > 0.5m) { wrong++; if (where == "") where = $"batch {i + 1} {m}: recorded {Item(m):0.##} poured {want:0.##}"; }
        }
        if (!linkDrop) check(wrong == 0, $"Pour50: every batch records what was weighed ({wrong} differences) {where}");
        else Console.WriteLine($"INFO Pour50 link drop: {recs.Count(r => r.Status == "COMPLETE_ESTIMATED")} estimated records, {wrong} item values differ from their own batch; first: {where}");
        var diffs = truth.Select(x => x.Cem - 520m).ToList();
        if (!keep) check(Math.Abs(diffs[0] - 17m) < 0.5m && Math.Abs(diffs[1] + 17m) < 0.5m && fake.Dm[569] == cementCap, $"Pour50: without keeping, batch 1 is +17 kg and batch 2 -17 kg ({diffs[0]:0.#}/{diffs[1]:0.#})");
        else if (flight - cementCap <= 640) check(diffs.All(d => Math.Abs(d) < 0.5m) && fake.Dm[569] == Math.Max(cementCap, flight), $"Pour50: cement is on target in every batch, also batch 1 of each run (worst {diffs.Max(Math.Abs):0.#} kg, D569 {fake.Dm[569]})");
        else check(fake.Dm[569] == cementCap + 640, $"Pour50: a runaway compensation raises the cap by 30 kg at most (D569 {fake.Dm[569]})");
        var pours = ReportService.MergeByPour(recs);
        decimal cemTruth = truth.Sum(x => x.Cem), allTruth = truth.Sum(x => x.Agg1 + x.Agg2 + x.Agg3 + x.Agg4 + x.Cem + x.Wat + x.Add);
        check(pours.Count == 1 && pours[0].VolumeM3 == 50m && pours[0].DoneBatches == 25, $"Pour50: the report shows one pour of 50 m3 and 25 batches ({pours.Count}, {pours.FirstOrDefault()?.VolumeM3}, {pours.FirstOrDefault()?.DoneBatches})");
        check(Math.Abs(recs.Sum(r => r.Items.Sum(i => i.ActualKg)) - allTruth) < 5m, $"Pour50: report total weight equals the poured total ({allTruth:0} kg)");
        check(Math.Abs(store.GetCementBalances()[3].ConsumedKg - cemTruth) < 3m, $"Pour50: silo 4 stock is reduced by the poured cement ({store.GetCementBalances()[3].ConsumedKg:0.#} / {cemTruth:0.#})");
        check(vm.Table is not { BatchCount: > 1 } || vm.Table.ProducedM3 is 0 or 50, "Pour50: screen produced volume after the order (" + vm.Table?.ProducedM3 + ")");
        Console.WriteLine($"INFO Pour50 cap={cementCap}: cement per batch - target (kg): " + string.Join(" ", truth.Select(x => (x.Cem - 520m).ToString("+0;-0;0"))));
        Console.WriteLine($"INFO Pour50 cap={cementCap}: alarms=[{string.Join(",", alarms)}] overweight=[{string.Join(",", over)}] state={vm.StateText}");
        check(!alarms.Contains("PLC_MANUAL_MODE") && !alarms.Any(a => a.StartsWith("ZERO_GATE") || a.Contains("STUCK") || a.Contains("NOT_FINISHING")), "Pour50: no gate, zero-material or not-finishing alarm in a healthy pour (" + string.Join(",", alarms) + ")");
        vm.Disconnect();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); foreach (var f in new[] { db, db + "-wal", db + "-shm" }) { try { File.Delete(f); } catch { } }
    }
}
