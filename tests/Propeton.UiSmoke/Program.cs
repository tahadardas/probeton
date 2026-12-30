// Windows-only UI smoke: drives the real MonitorViewModel (live link) against a wire-level fake PLC port (test-only),
// and builds the real equipment diagnostics view in an STA thread. No real serial port. Exit code 0 = all checks passed.
using System.IO;
using Propeton.Desktop.ViewModels;
using Propeton.Domain;
using Propeton.Infrastructure.Database;
using Propeton.Infrastructure.Plc;
using Propeton.Infrastructure.Diagnostics;
using Propeton.TestSupport;
using Propeton.Desktop.Views;
using Propeton.Desktop.Audio;

var errors = new List<string>();
void Check(bool ok, string what) { Console.WriteLine((ok ? "PASS " : "FAIL ") + what); if (!ok) errors.Add(what); }

var db = Path.Combine(Path.GetTempPath(), "ui-smoke-" + Guid.NewGuid().ToString("N") + ".sqlite");
try
{
    var cat = TagCatalog.LoadEmbedded();
    var store = new SqlitePlantStore(db); store.Initialize();
    var settings = new SettingsService(store);
    foreach (var g in new[] { "plc.gain_agg", "plc.gain_cem", "plc.gain_wat", "plc.gain_add" }) settings.Set(g, "0"); // test uses the divisor path
    foreach (var g in new[] { "safety.tol_agg1_kg", "safety.tol_agg2_kg", "safety.tol_agg3_kg", "safety.tol_agg4_kg", "safety.tol_cem_kg", "safety.tol_wat_kg" }) settings.Set(g, "0"); // global threshold in UI tests

    var fake = new FakeHostLinkPlc();
    var vm = new MonitorViewModel(cat, store, settings, (s, a) => SerialTransportFactory.Wrap(fake, a)) { LicenceCheck = () => true };
    var offlineControls = ProductionControlPolicy.Resolve(vm.Snapshot, held: false);
    Check(!offlineControls.CanStart && !offlineControls.CanPause && !offlineControls.CanResume && !offlineControls.CanReset, "UI: every production control is disabled/grey while disconnected");
    Exception? navigationFailure = null;
    var navigationThread = new Thread(() =>
    {
        try
        {
            var cache = new PaddedViewCache(); var host = new System.Windows.Controls.ContentControl();
            var reports = new System.Windows.Controls.TextBlock { Text = "تقارير" }; var master = new System.Windows.Controls.TextBlock { Text = "زبائن" };
            var reportsWrapper = cache.Wrap(reports);
            host.Content = reportsWrapper; host.Content = cache.Wrap(master); host.Content = cache.Wrap(reports); host.Content = cache.Wrap(master);
            if (!ReferenceEquals(reportsWrapper, cache.Wrap(reports))) throw new InvalidOperationException("wrapper was not reused");
        }
        catch (Exception ex) { navigationFailure = ex; }
    });
    navigationThread.SetApartmentState(ApartmentState.STA); navigationThread.Start(); navigationThread.Join();
    Check(navigationFailure is null, "UI: revisiting report/master pages reuses the logical parent and cannot crash WPF (" + navigationFailure?.Message + ")");
    // ---- the real settings page is built in an STA thread: sections, search, old category links ----
    string connWindowError = "not run";
    Exception? settingsFailure = null; int svTotal = 0, svFirst = 0, svSearch = 0, svBackup = 0; bool pvOk = false; string pvInfo = ""; bool bellOk = false, muteOk = false; bool basisOk = false, plainOk = false, pinkOk = false; string basisInfo = "", plainInfo = "";
    bool cutOk = false, spaceOk = false; string cutInfo = "";
    bool liveThemeOk = false; string liveThemeInfo = "";
    bool buttonTextOk = false; string buttonTextInfo = "not run";
    var settingsThread = new Thread(() =>
    {
        try
        {
            var app = System.Windows.Application.Current ?? new System.Windows.Application(); foreach (var tk in Propeton.Desktop.Theming.ThemeManager.Themes[0].Tokens) app.Resources[tk.Key] = new System.Windows.Media.SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(tk.Value));   // the app's own theme file needs the packed application; the tokens are enough here
            // a page built in one theme must follow a later change: the operator switches while the pages already exist
            Propeton.Desktop.Theming.ThemeManager.Apply("dark", "theme", false);
            var view = new Propeton.Desktop.Views.SettingsView(settings, store);
            Propeton.Desktop.Theming.ThemeManager.Apply("light", "theme", false);
            {
                const System.Reflection.BindingFlags priv = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
                var cards = ((System.Windows.Controls.StackPanel)view.GetType().GetField("_list", priv)!.GetValue(view)!).Children.OfType<System.Windows.Controls.Border>().ToList();
                var cats = (System.Windows.Controls.ListBox)view.GetType().GetField("_cats", priv)!.GetValue(view)!;
                var light = Propeton.Desktop.Theming.ThemeManager.Themes[0];
                System.Windows.Media.Color Of(System.Windows.Media.Brush b) => ((System.Windows.Media.SolidColorBrush)b).Color;
                System.Windows.Media.Color Want(string n) => Propeton.Desktop.Theming.ThemeManager.Token(light, n);
                int stale = cards.Count(c => Of(c.Background) != Want("PanelBg") && Of(c.Background) != Want("HeaderBg"));
                liveThemeOk = cards.Count > 0 && stale == 0 && Of(cats.Background) == Want("PanelBg") && Of(cats.Foreground) == Want("FgMain");
                liveThemeInfo = $"{stale} of {cards.Count} cards kept the old colour";

                // the words on a button must be drawn in the button's own text colour, and stay readable in every theme
                var controls = new System.Windows.ResourceDictionary { Source = new Uri("/Propeton.Next;component/Theming/Controls.xaml", UriKind.Relative) };
                app.Resources.MergedDictionaries.Add(controls);
                static IEnumerable<T> Down<T>(System.Windows.DependencyObject d) where T : System.Windows.DependencyObject
                {
                    for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(d); i++)
                    {
                        var c = System.Windows.Media.VisualTreeHelper.GetChild(d, i);
                        if (c is T t) yield return t;
                        foreach (var x in Down<T>(c)) yield return x;
                    }
                }
                var bad = new List<string>(); int seen = 0;
                foreach (var th in Propeton.Desktop.Theming.ThemeManager.Themes)
                {
                    Propeton.Desktop.Theming.ThemeManager.Apply(th.Key, "theme", false);
                    var page = new Propeton.Desktop.Views.SettingsView(settings, store);
                    page.Measure(new System.Windows.Size(1500, 800)); page.Arrange(new System.Windows.Rect(0, 0, 1500, 800)); page.UpdateLayout();
                    foreach (var b in Down<System.Windows.Controls.Button>(page).Where(x => x.Content is string))
                    {
                        if (Down<System.Windows.Controls.TextBlock>(b).FirstOrDefault() is not { } words || b.Background is not System.Windows.Media.SolidColorBrush face) continue;
                        seen++;
                        double r = Propeton.Desktop.Theming.ThemeManager.Contrast(Of(words.Foreground), Of(face));
                        if (Of(words.Foreground) != Of(b.Foreground) || r < 3) bad.Add($"{th.Key} «{b.Content}» {r:0.0}");
                    }
                }
                app.Resources.MergedDictionaries.Remove(controls);
                Propeton.Desktop.Theming.ThemeManager.Apply("light", "theme", false);
                buttonTextOk = seen > 20 && bad.Count == 0;
                buttonTextInfo = $"{bad.Count} of {seen} wrong" + (bad.Count > 0 ? ": " + string.Join("; ", bad.Take(3)) : "");
            }
            var fl = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
            var list = (System.Windows.Controls.StackPanel)typeof(Propeton.Desktop.Views.SettingsView).GetField("_list", fl)!.GetValue(view)!;
            var search = (System.Windows.Controls.TextBox)typeof(Propeton.Desktop.Views.SettingsView).GetField("_search", fl)!.GetValue(view)!;
            int Vis() => list.Children.Cast<System.Windows.UIElement>().Count(c => c.Visibility == System.Windows.Visibility.Visible);
            svTotal = list.Children.Count; svFirst = Vis();
            search.Text = "D212"; svSearch = Vis();
            search.Text = ""; view.ShowCategory("النسخ الاحتياطي"); svBackup = Vis();
            // ---- design fixes: quantity basis text follows the setting; no error-like pink fields; plain Arabic, readable "no link" message ----
            {
                static IEnumerable<System.Windows.DependencyObject> Tree(System.Windows.DependencyObject o) { yield return o; foreach (var c in System.Windows.LogicalTreeHelper.GetChildren(o).OfType<System.Windows.DependencyObject>()) foreach (var x in Tree(c)) yield return x; }
                string Texts(System.Windows.DependencyObject o) => string.Join(" | ", Tree(o).OfType<System.Windows.Controls.TextBlock>().Select(t => t.Text).Where(t => t.Contains("الكمية بال")));
                var rf = new Propeton.Desktop.Views.RecipeFormView(store, settings);
                var perM3 = Texts(rf);
                settings.Set("recipe.weights_basis", "PerBatch"); rf.Reload(); var perBatch = Texts(rf);
                settings.Set("recipe.weights_basis", "PerM3"); rf.Reload();
                basisOk = perM3.Split(" | ").Length == 2 && perM3.Split(" | ").All(t => t.Contains("لكل 1 م³") && !t.Contains("لخلطة كاملة"))
                    && perBatch.Split(" | ").Length == 2 && perBatch.Split(" | ").All(t => t.Contains("لخلطة كاملة") && !t.Contains("لكل 1 م³"));
                basisInfo = perM3 + " // " + perBatch;
                pinkOk = !Tree(rf).OfType<System.Windows.Controls.TextBox>().Any(t => t.Background is System.Windows.Media.SolidColorBrush { Color: { R: 0xD9, G: 0x8C, B: 0x99 } });
                var idle = new Propeton.Desktop.Views.ProductionView();
                typeof(Propeton.Desktop.Views.ProductionView).GetMethod("ApplyControlState", fl)!.Invoke(idle, null);
                var hint = (System.Windows.Controls.TextBlock)idle.FindName("ControlHint");
                _ = vm.StartProductionAsync(new RecipeForm(0, 1, "A", "A", new decimal[] { 100, 0, 0, 0 }, new decimal[] { 50, 0, 0, 0 }, 30, 0, 0), new ProductionOrder(1m, "", "", "", "", ""));
                plainOk = hint.Text.Length > 0 && !hint.Text.Contains("Fresh") && !vm.CommandMessage.Contains("Fresh") && hint.FontSize >= 16;
                plainInfo = $"hint '{hint.Text.Split('\n')[0]}' size {hint.FontSize}; message '{vm.CommandMessage}'";
            }
            // ---- bell: a bell icon with the unread count on it, also when something is critical ----
            {
                static IEnumerable<System.Windows.DependencyObject> All(System.Windows.DependencyObject o) { yield return o; foreach (var c in System.Windows.LogicalTreeHelper.GetChildren(o).OfType<System.Windows.DependencyObject>()) foreach (var x in All(c)) yield return x; }
                string[] T(int n, int crit) => All(Propeton.Desktop.Views.BellIcon.Build(n, crit)).OfType<System.Windows.Controls.TextBlock>().Where(t => t.Visibility == System.Windows.Visibility.Visible).Select(t => t.Text).ToArray();
                bellOk = T(7, 1).Contains("\uEA8F") && T(7, 1).Contains("7") && T(3, 0).Contains("\uEA8F") && T(3, 0).Contains("3") && !T(0, 0).Contains("0") && T(150, 0).Contains("99+");
            }
            // ---- mute button: the app's TextBlock style forces Segoe UI, so the speaker glyph must carry its own icon font ----
            muteOk = new[] { false, true }.All(m => Propeton.Desktop.Views.MuteIcon.Build(m) is System.Windows.Controls.TextBlock t
                && t.ReadLocalValue(System.Windows.Controls.TextBlock.FontFamilyProperty) is System.Windows.Media.FontFamily { Source: "Segoe MDL2 Assets" } && t.Text == (m ? "\uE74F" : "\uE767"));
            // ---- material name buttons (two presses) and the space-bar hold ----
            {
                var pc = new Propeton.Desktop.Views.ProductionView(); var sent = new List<string>(); pc.CutRequested += sent.Add; var t0 = DateTime.UtcNow;
                pc.PressName("AGG4", t0); pc.PressName("AGG4", t0.AddSeconds(1));
                bool inert = sent.Count == 0;
                pc.SetCuttable(new[] { "AGG4" });
                pc.PressName("AGG4", t0); bool first = sent.Count == 0;
                pc.PressName("AGG4", t0.AddMilliseconds(100)); bool doubleTap = sent.Count == 0;
                pc.PressName("AGG4", t0.AddSeconds(5)); bool late = sent.Count == 0;
                pc.PressName("AGG4", t0.AddSeconds(6)); bool second = sent.SequenceEqual(new[] { "AGG4" });
                pc.PressName("AGG4", t0.AddSeconds(7)); pc.SetCuttable(Array.Empty<string>()); pc.SetCuttable(new[] { "AGG4" }); pc.PressName("AGG4", t0.AddSeconds(8));
                cutOk = inert && first && doubleTap && late && second && sent.Count == 1; cutInfo = $"inert {inert}, first {first}, double tap {doubleTap}, late {late}, second {second}, sent {sent.Count}";
                var gate = new Propeton.Desktop.Views.SpaceKeyGate();
                spaceOk = gate.Accept(false, t0) && !gate.Accept(true, t0.AddSeconds(2)) && !gate.Accept(false, t0.AddMilliseconds(400)) && gate.Accept(false, t0.AddSeconds(2));
            }
            // ---- production screen: the in-panel start form (legacy «بدء الانتاج» page) restores the saved order and gates «تفعيل البدء» ----
            try
            {
                var pv = new Propeton.Desktop.Views.ProductionView();
                var rcp = new RecipeForm(0, 7, "300", "300", new decimal[] { 725, 280, 525, 370 }, new decimal[] { 0, 250, 0, 0 }, 215, 0, 0);
                Propeton.Desktop.Views.StartFormState? changed = null; (Propeton.Desktop.Views.StartFormState, RecipeForm)? submitted = null;
                pv.RecipeSource = () => new[] { RecipeForm.Empty(1) with { Code = "A", Name = "A" }, rcp };
                pv.StartPreview = (st, r) => decimal.TryParse(st.Qty, out var q) && q > 0 && r is not null ? ("ok", null) : ("", "bad");
                pv.StartFormChanged += st => changed = st; pv.StartFormSubmitted += (st, r) => submitted = (st, r);
                var pfile = Path.Combine(Path.GetTempPath(), "pn_form_" + Guid.NewGuid().ToString("N") + ".json");
                Propeton.Desktop.Views.StartFormStore.Save(pfile, new("4", 7, "شركة", "موقع", "", "سائق", "", "", "0", "12"));
                pv.LoadStartForm(Propeton.Desktop.Views.StartFormStore.Load(pfile)); File.Delete(pfile);
                T Fld<T>(string n) => (T)typeof(Propeton.Desktop.Views.ProductionView).GetField(n, fl)!.GetValue(pv)!;
                var qty = Fld<System.Windows.Controls.TextBox>("_fQty"); var selRecipe = Fld<RecipeForm>("_selRecipe"); var go = (System.Windows.Controls.Button)pv.FindName("BtnGo");
                bool restored = qty.Text == "4" && selRecipe.Number == 7 && Fld<System.Windows.Controls.TextBox>("_fCustomer").Text == "شركة" && changed is null;
                bool greyOffline = !go.IsEnabled;   // not connected: the form is valid but the start button stays grey
                qty.Text = "6"; bool saved = changed is { Qty: "6", RecipeNumber: 7 };
                go.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); bool sub = submitted is { } sb && sb.Item2.Number == 7 && sb.Item1.Qty == "6";
                pvInfo = $"restored {restored}, grey offline {greyOffline}, saved {saved}, submit {sub}"; pvOk = restored && greyOffline && saved && sub;
                {   // 0.10.55/10: each material unread, one at a time: its bin and counter show a dash, the required weight stays
                    var form = new RecipeForm(0, 7, "300", "300", new decimal[] { 725, 280, 525, 370 }, new decimal[] { 260, 0, 0, 0 }, 215, 1.5m, 0);
                    var cfg55 = new ProductionConfig(1m, 1900, 260, 215, 1500, new decimal[] { 38, 15, 27, 20 }, 0, new HashSet<int> { 1 }, 4, "", "c");
                    var live55 = new PlantSnapshot(DateTimeOffset.UtcNow, true, "Control", ProductionPhase.Weighing, 0, 0, 0, 0, 0, 50, "");
                    var wrong = new List<string>();
                    for (int k = 0; k < 4; k++)
                    {
                        var table = Propeton.Desktop.ViewModels.ProductionTable.Build(form, 1, 1, 1, 1, true, new Dictionary<string, decimal>(), new Dictionary<string, decimal>(), true, 0) with { Unavailable = new HashSet<string> { "AGG" + (k + 1) } };
                        var v55 = new Propeton.Desktop.Views.ProductionView(); v55.Render(live55, cfg55, "x", table);
                        for (int n = 0; n < 4; n++) if (v55.BinTexts[n].StartsWith('—') != (n == k) || !v55.BinTexts[n].Contains("من")) wrong.Add($"{k}/{n}:{v55.BinTexts[n]}");
                    }
                    var held = new Propeton.Desktop.Views.ProductionView(); held.Render(live55 with { Unavailable = 4, Held = 1 }, cfg55, "x");
                    var bigAgg = (System.Windows.Controls.TextBlock)held.FindName("BigAgg"); var bigWat = (System.Windows.Controls.TextBlock)held.FindName("BigWat"); var bigCem = (System.Windows.Controls.TextBlock)held.FindName("BigCem");
                    Check(wrong.Count == 0 && bigWat.Text == "—" && bigCem.Text == "0" && bigAgg.Opacity < 1 && bigCem.Opacity == 1,
                        $"0.10.55/10: an unread material is a dash, a read zero is zero, an old reading is dimmed ({string.Join(' ', wrong)})");
                }
                if (Environment.GetEnvironmentVariable("PN_RENDER") is { Length: > 0 } outPng)
                {
                    var pick = new Propeton.Desktop.Views.RecipePickerWindow(pv.RecipeSource(), 7) { Width = 780, Height = 660 }; pick.Show(); pick.UpdateLayout();
                    var pb = new System.Windows.Media.Imaging.RenderTargetBitmap(780, 660, 96, 96, System.Windows.Media.PixelFormats.Pbgra32); pb.Render((System.Windows.Media.Visual)pick.Content);
                    var pe = new System.Windows.Media.Imaging.PngBitmapEncoder(); pe.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(pb)); using (var pf = File.Create(outPng + "_pick.png")) pe.Save(pf); pick.Close();
                    var sw = new Propeton.Desktop.Views.SiloSwitchWindow(_ => Task.FromResult((true, ""))); sw.Show("تحويل سحب الإسمنت", 1); sw.UpdateLayout();
                    var content = (System.Windows.FrameworkElement)sw.Content; content.Measure(new System.Windows.Size(740, 600)); content.Arrange(new System.Windows.Rect(0, 0, 740, content.DesiredSize.Height)); content.UpdateLayout();
                    var sb2 = new System.Windows.Media.Imaging.RenderTargetBitmap(760, 460, 96, 96, System.Windows.Media.PixelFormats.Pbgra32); sb2.Render(content);
                    var se = new System.Windows.Media.Imaging.PngBitmapEncoder(); se.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(sb2)); using (var sf = File.Create(outPng + "_silo.png")) se.Save(sf); sw.Close();
                    foreach (var tab in new[] { true, false })
                    {
                        typeof(Propeton.Desktop.Views.ProductionView).GetMethod("ShowTab", fl)!.Invoke(pv, new object[] { tab });
                        if (!tab) { pv.SetCuttable(new[] { "AGG3", "AGG4" }); pv.PressName("AGG4"); }
                        pv.Measure(new System.Windows.Size(1230, 540)); pv.Arrange(new System.Windows.Rect(0, 0, 1230, 540)); pv.UpdateLayout();
                        var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap(1230, 540, 96, 96, System.Windows.Media.PixelFormats.Pbgra32); bmp.Render(pv);
                        var enc = new System.Windows.Media.Imaging.PngBitmapEncoder(); enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
                        using var fs = File.Create(outPng + (tab ? "_start.png" : "_info.png")); enc.Save(fs);
                    }
                }
            }
            catch (Exception ex) { pvInfo = ex.GetType().Name + ": " + ex.Message; }
            connWindowError = AggExcessSim.CloseWhileConnecting(cat);
        }
        catch (Exception ex) { settingsFailure = ex; }
    });
    settingsThread.SetApartmentState(ApartmentState.STA); settingsThread.Start(); settingsThread.Join();
    Check(liveThemeOk, "UI: a page already built follows a theme change (" + liveThemeInfo + ")");
    Check(buttonTextOk, "UI: button words use the button's text colour and stay readable in every theme (" + buttonTextInfo + ")");
    Check(cutOk, "UI: a material name sends only on a second, deliberate press while that material is feeding (" + cutInfo + ")");
    Check(spaceOk, "UI: the space bar ignores key repeat and a second press within a second");
    Check(settingsFailure is null && svTotal > 100 && svFirst > 5 && svSearch == 1 && svBackup >= 6, $"UI: settings page builds with sections/groups; search finds D212; old category link opens the backup group (cards {svTotal}, first {svFirst}, search {svSearch}, backup {svBackup}) {settingsFailure?.Message}");
    Check(basisOk, "UI design: both quantity labels in the recipe form follow the recipe weight basis (" + basisInfo + ")");
    Check(pinkOk, "UI design: no error-like pink input fields in the recipe form");
    Check(plainOk, "UI design: the no-link message is plain Arabic and readable (" + plainInfo + ")");
    Check(bellOk, "UI: the top bell is always a bell and carries the unread count");
    Check(muteOk, "UI: the mute button glyph uses the icon font");
    Check(connWindowError == "", "UI: closing the connection window while it connects raises no error " + connWindowError);
    Check(pvOk, "UI: start form in the left panel restores the saved order, saves edits, stays grey while disconnected and submits the saved recipe (" + pvInfo + ")");
    string failureLog = Path.Combine(Path.GetTempPath(), "propeton-failure-" + Guid.NewGuid().ToString("N") + ".jsonl");
    ApplicationFailureLog.Write("UI_SMOKE", new InvalidOperationException("اختبار عربي"), failureLog);
    Check(File.ReadAllText(failureLog).Contains("UI_SMOKE") && File.ReadAllText(failureLog).Contains("اختبار عربي"), "UI: unexpected failures are persisted to an Arabic-safe UTF-8 log");
    File.Delete(failureLog);
    var completionGate = new CompletionSignalGate();
    var completionRecord = new ConsumptionRecord(77, 1, 2, DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow, "COMPLETE", "خلطة", 1, "", "", "", "", "", 1, Array.Empty<ConsumptionItem>());
    Check(completionGate.TryAccept(completionRecord) && !completionGate.TryAccept(completionRecord)
        && !completionGate.TryAccept(completionRecord with { DbId = 78, Status = "INCOMPLETE" }), "UI: completion chime gate accepts each durable completed batch exactly once");
    var criticalPresentation = NotificationPresentationPolicy.For(Severity.Critical);
    var warningPresentation = NotificationPresentationPolicy.For(Severity.Warning);
    Check(criticalPresentation.Persistent && !warningPresentation.Persistent && criticalPresentation.Accent != warningPresentation.Accent,
        "UI: critical popup stays until acknowledgement and is visually distinct from auto-closing warnings");
    vm.Connect();
    await vm.TickAsync();
    Check(vm.QualityText == "حي" && vm.StateText.Contains("خامل"), "UI: live link shows live and Idle (" + vm.QualityText + " / " + vm.StateText + ")");
    ConsumptionRecord? got = null; vm.BatchRecorded += r0 => got = r0;
    var cv = await vm.ConnectAndVerifyAsync();
    Check(cv.Ok && vm.Phase == Propeton.Desktop.ViewModels.LinkPhase.Connected, "UI: connect+verify reaches Connected (green check state)");
    var t = await vm.TestConnectionAsync();
    Check(t.Ok, "UI: connection test succeeds against the port");

    var r = await vm.SendAsync("START_REQUEST");
    Check(r is null && fake.WriteCount == 0, "UI: no write before the engineer authorizes (" + vm.CommandMessage + ")");
    vm.Authorize("eng", "", "ui-smoke");
    // Recipe numbers are kg per 1 m3 (default basis PerM3): a 1.5 m3 batch is 1.5x of them (100/50/20 per m3 => 150/75/30 kg).
    var recipe = new RecipeForm(0, 1, "اختبار", "T1", new decimal[] { 100, 0, 0, 0 }, new decimal[] { 50, 0, 0, 0 }, 20, 0, 0);
    Check(vm.Basis == RecipeBasis.PerM3, "UI: recipe basis defaults to per 1 m3");
    var noSilo = await vm.StartProductionAsync(recipe, new ProductionOrder(1.5m, "x", "x", "", ""));
    Check(noSilo is null && fake.Frames.Count(f => f.Substring(3, 2) == "WD" && f.Substring(5, 4) == "0016") == 0 && vm.CommandMessage.Contains("سايلو"), "UI: no cement silo selected => nothing is written to the PLC (" + vm.CommandMessage + ")");
    store.SetSiloSelected(3, true);   // the engineer's silo choice is conveyed through the per-silo cement word (D24 = SCM3IST), others 0
    var start = await vm.StartProductionAsync(recipe, new ProductionOrder(1.5m, "زبون", "موقع", "T-1", "سائق", "سقف", "", 0, "17"));
    Check(start?.Outcome == CommandOutcome.Acknowledged && fake.Dm[576] == 1 && fake.Dm[16] == 150 && fake.Dm[24] == 75 && fake.Dm[22] == 0 && fake.Dm[23] == 0 && fake.Dm[25] == 0 && fake.Dm[26] == 30 && fake.Frames.Count(f => f.Substring(3, 2) == "WD" && f.Substring(5, 4) == "0576") == 1 && vm.CommandMessage.Contains("تم الأمر"), "UI: recipe words downloaded+verified, then D576=1 written once and acknowledged (" + vm.CommandMessage + ")");
    Check(store.Count("live_batches") == 1 && store.GetLiveBatches()[0] is { Customer: "زبون", Truck: "T-1", Service1: "سقف", OrderNo: "17", Batches: 1, Started: 1, Done: 0 }
        && vm.Order is { Remaining: 0, Started: 1, Completed: 0 }, "UI: start counter advances, completed counter stays zero until PLC completion");
    int recipeWritesBeforeBlockedOrder = fake.Frames.Count(f => f.Substring(3, 2) == "WD" && f.Substring(5, 4) == "0016");
    var blockedOrder = await vm.StartProductionAsync(recipe, new ProductionOrder(1, "آخر", "موقع", "", ""));
    Check(blockedOrder is null && store.Count("live_batches") == 1
        && fake.Frames.Count(f => f.Substring(3, 2) == "WD" && f.Substring(5, 4) == "0016") == recipeWritesBeforeBlockedOrder,
        "UI: a non-idle PLC cannot create another order or overwrite recipe words");
    var again = await vm.SendAsync("START_REQUEST");
    Check(again?.Outcome == CommandOutcome.Rejected && fake.Frames.Count(f => f.Substring(3, 2) == "WD" && f.Substring(5, 4) == "0576") == 1, "UI: second START refused while a batch is running");
    Check(vm.Snapshot.Mode == "LIVE", "UI: snapshot is LIVE data");

    fake.Cio[73] = 1 << 8; fake.Dm[146] = 120; fake.Dm[134] = 120; await vm.TickAsync();
    Check(vm.Snapshot.Stages![Propeton.Infrastructure.Plc.StageMap.Cement] == StageState.Active && vm.Snapshot.LitOutputs!.Contains("QCM1ST") && vm.Snapshot.Stages[Propeton.Infrastructure.Plc.StageMap.Water] == StageState.Waiting, "UI: cement output on => cement stage Active, water still Waiting");
    Check(vm.Snapshot.CementKg == 120, "UI: measured cement weight read live from CMLCR D146");
    fake.Dm[146] = 200; Check(await vm.FastTickAsync() && vm.Snapshot.CementKg == 200, "UI: fast weights poll follows the scale word without a full status read");
    fake.Dm[146] = 120; await vm.FastTickAsync();
    fake.Cio[73] = 0; await vm.TickAsync();
    Check(vm.Snapshot.Stages![Propeton.Infrastructure.Plc.StageMap.Cement] == StageState.Done, "UI: cement output off after running => stage Done (latched)");
    // ---- overweight: bin 1 requires 150 kg; gate "hangs" and weight runs away ----
    var raised = new List<OverLevel>(); vm.OverweightRaised += st0 => raised.Add(st0.Level);
    fake.Dm[128] = 160; await vm.TickAsync(); await vm.TickAsync();
    Check(raised.Count == 0 && !vm.IsHeld && fake.Frames.Count(f => f.Substring(3, 2) == "WD" && f.Substring(5, 4) == "0577") == 0, "UI: +10 kg over target (normal overshoot) does not pause");
    fake.Dm[128] = 175; await vm.TickAsync(); await vm.TickAsync(); await Task.Delay(2500);
    Check(raised.Count == 1 && raised[0] == OverLevel.Pause && !vm.IsHeld && !fake.Dm.ContainsKey(577) && fake.Frames.Count(f => f.Substring(3, 2) == "WD" && f.Substring(5, 4) == "0577") == 0 && vm.LastPause is null, "UI: +25 kg over => alarm only, the program does NOT stop the mixer by itself");
    await vm.PauseAsync("اختبار: قرار المشغّل", interactive: true);   // only the operator's own button pauses
    await vm.TickAsync();
    Check(vm.IsHeld, "UI: hold state is read back from the PLC (D577), not remembered");
    fake.Dm[128] = 215; await vm.TickAsync(); await vm.TickAsync();
    var alarm = vm.Over;
    Check(raised.Count == 2 && raised[1] == OverLevel.Alarm && alarm is { Level: OverLevel.Alarm } && alarm.Items[0].Key == "AGG1" && alarm.Items[0].Over == 65 && alarm.Items[0].Diagnosis.Contains("عالقة"), "UI: +65 kg => alarm names bin 1; output closed + weight rising => stuck-gate diagnosis");
    Check(fake.Frames.Count(f => f.Substring(3, 2) == "WD" && f.Substring(5, 4) == "0577") == 1, "UI: alarm after pause does NOT re-send the hold (no resend)");
    var resumeMsg = await vm.ResumeAsync();
    Check(fake.Dm[581] == 1 && fake.Frames.Count(f => f.Substring(3, 2) == "WD" && f.Substring(5, 4) == "0581") == 1
        && fake.Frames.Count(f => f.Substring(3, 2) == "WD" && f.Substring(5, 4) == "0576") == 1
        && fake.Frames.Count(f => f.Substring(3, 2) == "WD" && f.Substring(5, 4) == "0016") == 1,
        "UI: resume sends only HOLD_RELEASE; it does not resend START or reload the recipe, so the ladder continues in place (" + resumeMsg + ")");
    fake.Dm[577] = 0; await vm.TickAsync();   // the ladder clears MURTBEK on MBEKCOZ (MAIN#622)
    Check(!vm.IsHeld, "UI: after the ladder clears the hold the program shows it released");
    fake.Dm[128] = 150; fake.Dm[138] = 30; await vm.TickAsync();
    fake.Cio[59] = (ushort)(fake.Cio.GetValueOrDefault(59) | 0b10000); await vm.TickAsync();   // MURTBIT (59.04): batch finished
    var saved = store.LoadConsumption(DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddHours(1));
    Check(got is not null && saved.Count == 1 && saved[0].Status == "COMPLETE" && saved[0].Actual("AGG") == 215 && saved[0].Actual("CEM") == 120 && saved[0].Actual("WAT") == 30 && saved[0].Target("CEM") == 75 && saved[0].Customer == "زبون" && saved[0].BatchNo == 1, "UI: finished batch is recorded once with required vs measured weights and customer data");
    Check(store.GetLiveBatches()[0] is { Started: 1, Done: 1, Status: "COMPLETED" } && vm.Order is { Started: 1, Completed: 1 },
        "UI: completed counter advances only after the PLC completion record is durable");
    // ---- interrupted batch: re-activate with the remaining quantities, edited and approved by the technician ----
    fake.Cio.Clear(); fake.Dm[576] = 0; fake.Dm[577] = 0; fake.Dm[581] = 0; fake.Dm[128] = 0; fake.Dm[134] = 0; fake.Dm[138] = 0; await vm.TickAsync(); await vm.TickAsync();
    vm.CancelOrder();
    var recipe2 = new RecipeForm(0, 2, "ثانية", "T2", new decimal[] { 100, 0, 0, 0 }, new decimal[] { 50, 0, 0, 0 }, 20, 0, 0);
    var st2 = await vm.StartProductionAsync(recipe2, new ProductionOrder(1.5m, "زبون2", "موقع", "T-2", "سائق", "", "", 0, "18"));
    Check(st2?.Outcome == CommandOutcome.Acknowledged && vm.Order is { Started: 1 }, "UI: second order started (" + vm.CommandMessage + ")");
    fake.Dm[128] = 100; fake.Dm[134] = 75; await vm.TickAsync(); await vm.TickAsync();
    fake.Cio.Clear(); fake.Dm[576] = 0; fake.Dm[128] = 0; fake.Dm[134] = 0; await vm.TickAsync(); await vm.TickAsync();   // plant stopped: PLC back to idle, weights cleared
    var inter = vm.PendingRecovery;
    Check(inter is not null && inter.Status == "INCOMPLETE" && inter.Actual("AGG") == 100 && inter.Actual("CEM") == 75 && vm.Order?.Interrupted is not null && !vm.NextBatchDue,
        "UI: stopped batch is recorded INCOMPLETE with what was dispensed; next batch is NOT offered over it");
    var rplan = BatchRecovery.Plan(inter!, out _);
    Check(rplan is not null && rplan.Lines.First(l => l.Key == "AGG1").Remaining == 50 && rplan.Lines.First(l => l.Key == "CEM1").Remaining == 0 && rplan.Lines.First(l => l.Key == "WAT").Remaining == 30, "UI: remaining = target - dispensed");
    int d16 = fake.Frames.Count(f => f.Substring(3, 2) == "WD" && f.Substring(5, 4) == "0016"), d576 = fake.Frames.Count(f => f.Substring(3, 2) == "WD" && f.Substring(5, 4) == "0576");
    var rr = await vm.StartRecoveryAsync(rplan!, new Dictionary<string, decimal> { ["AGG1"] = 60, ["WAT"] = 30 }, "  ");
    Check(rr is null && fake.Frames.Count(f => f.Substring(3, 2) == "WD" && f.Substring(5, 4) == "0016") == d16, "UI: completion refused without the technician's name (nothing written)");
    var rec2 = await vm.StartRecoveryAsync(rplan!, new Dictionary<string, decimal> { ["AGG1"] = 60, ["WAT"] = 30 }, "فني");
    Check(rec2?.Outcome == CommandOutcome.Acknowledged && fake.Dm[16] == 60 && fake.Dm[22] == 0 && fake.Dm[26] == 30 && fake.Frames.Count(f => f.Substring(3, 2) == "WD" && f.Substring(5, 4) == "0576") == d576 + 1
        && vm.PendingRecovery is null && vm.Order?.Interrupted is null, "UI: edited quantities (60 instead of 50) written, verified and START sent once; pending cleared (" + vm.CommandMessage + ")");
    fake.Dm[128] = 60; fake.Dm[138] = 30; await vm.TickAsync();
    fake.Cio[59] = (ushort)(fake.Cio.GetValueOrDefault(59) | 0b10000); await vm.TickAsync();
    var all2 = store.LoadConsumption(DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddHours(1)).Where(x => x.OrderNo == "18").ToList();
    Check(all2.Count == 2 && all2.Any(x => x.Status == "COMPLETE" && x.Target("AGG") == 60 && x.BatchNo == 1) && vm.Order is { Completed: 1 }, "UI: completion batch recorded under the same batch number; order completes [" + string.Join(";", all2.Select(x => x.Status + "/" + x.OrderNo + "/" + x.BatchNo + "/T" + x.Target("AGG") + "/A" + x.Actual("AGG"))) + " completed=" + vm.Order?.Completed + "]");
    // ---- multi-cycle order: 4.5 m3 in a 1.5 m3 mixer = 3 batches, ONE start (D31 = 3), no reset between them, reset only at the end ----
    fake.Cio.Clear(); foreach (var w in new[] { 576, 577, 578, 581, 128, 134, 138 }) fake.Dm[w] = 0;
    await vm.TickAsync(); await vm.TickAsync(); vm.CancelOrder();
    settings.Set("production.auto_reset_delay_s", "2"); fake.ResetClears = true;
    var runs = new List<ConsumptionRecord>(); vm.BatchRecorded += rr0 => runs.Add(rr0);
    void Top(int word, int v) { fake.Dm[word] = (ushort)(v & 0xFFFF); fake.Dm[word + 1] = (ushort)(v >> 16); }
    int WdCount(string w) => fake.Frames.Count(f => f.Substring(3, 2) == "WD" && f.Substring(5, 4) == w);
    int starts0 = WdCount("0576"), resets0 = WdCount("0578");
    var recipe3 = new RecipeForm(0, 3, "ثالثة", "T3", new decimal[] { 100, 0, 0, 0 }, new decimal[] { 50, 0, 0, 0 }, 20, 0, 0);
    var st3 = await vm.StartProductionAsync(recipe3, new ProductionOrder(4.5m, "زبون3", "موقع", "T-3", "سائق", "", "", 0, "19"));
    Check(st3?.Outcome == CommandOutcome.Acknowledged && fake.Dm[31] == 3 && fake.Dm[16] == 150 && WdCount("0576") == starts0 + 1 && vm.Order is { Started: 3, Remaining: 0, RunCycles: 3, Completed: 0 },
        "Cycles: 3 batches = ONE start with D31 = 3 and the single-batch weights (" + vm.CommandMessage + ")");
    Check(store.GetLiveBatches().Any(x => x.OrderNo == "19" && x is { Batches: 3, Started: 3 }), "Cycles: order row shows 3 batches started");
    fake.Dm[165] = 1; await vm.TickAsync();
    Check(vm.Table is { BatchNo: 1, BatchCount: 3 }, "Cycles: screen counter starts at 1 of 3 (follows the PLC cycle counter)");
    Top(32, 150); Top(48, 75); Top(52, 30); await vm.TickAsync(); fake.Dm[165] = 2; await vm.TickAsync();
    Check(vm.Table is { BatchNo: 2 } && WdCount("0578") == resets0 && WdCount("0576") == starts0 + 1, "Cycles: counter moves to 2 with NO reset and NO new start between batches");
    Top(32, 302); Top(48, 151); Top(52, 60); await vm.TickAsync(); fake.Dm[165] = 3; await vm.TickAsync();
    Check(vm.Table is { BatchNo: 3 } && vm.Table.Rows.First(x => x.Key == "AGG1").Total == 302, "Cycles: counter 3; cumulative column follows the ladder run total (" + vm.Table?.Rows.First(x => x.Key == "AGG1").Total + ")");
    Check(vm.Table?.Times is { Running: true, CurrentStart: not null } tm1 && tm1.Done.Count == 2, "Times: while running, 2 finished batches are timed and the 3rd is counting (" + vm.Table?.Times?.Done.Count + ")");
    Top(32, 450); Top(48, 225); Top(52, 91); await vm.TickAsync();
    Check(runs.Count == 0 && store.LoadConsumption(DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddHours(1)).Count(x => x.OrderNo == "19") == 0, "Cycles: nothing is recorded until the PLC ends the run");
    fake.Cio[59] = (ushort)(fake.Cio.GetValueOrDefault(59) | 0b10001); await vm.TickAsync();   // MURTSON + MURTBIT: the last cycle discharged
    var recs3 = store.LoadConsumption(DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddHours(1)).Where(x => x.OrderNo == "19").OrderBy(x => x.BatchNo).ToList();
    Check(recs3.Count == 3 && recs3.Select(x => x.BatchNo).SequenceEqual(new[] { 1, 2, 3 }) && recs3.All(x => x.Status == "COMPLETE" && x.VolumeM3 == 1.5m)
        && recs3.Select(x => x.Actual("AGG")).SequenceEqual(new[] { 150m, 152m, 148m }) && recs3.Select(x => x.Actual("CEM")).SequenceEqual(new[] { 75m, 76m, 74m }) && recs3.Select(x => x.Actual("WAT")).SequenceEqual(new[] { 30m, 30m, 31m }),
        "Cycles: run is stored as 3 batch records with each batch's own weights [" + string.Join(";", recs3.Select(x => x.BatchNo + ":" + x.Actual("AGG"))) + "]");
    Check(runs.Count == 1 && vm.LastRunCycles == 3 && vm.LastRunFirst == 1 && runs[0].Actual("AGG") == 450 && vm.Order is { Completed: 3 } && store.GetLiveBatches().Any(x => x.OrderNo == "19" && x is { Done: 3, Status: "COMPLETED" }),
        "Cycles: the operator is told ONCE (one summary for the whole run); order completed 3/3");
    for (int i = 0; i < 8 && WdCount("0578") == resets0; i++) { await Task.Delay(1000); await vm.TickAsync(); }
    await vm.TickAsync();
    Check(WdCount("0578") == resets0 + 1 && fake.Dm[578] == 1, "Cycles: after the LAST batch the program resets the PLC by itself (stops the belts, clears the finished flags)");
    fake.Dm[576] = 0; await vm.TickAsync();   // the ladder clears the request word itself
    Check(vm.StateText.Contains("خامل") && !vm.NextBatchDue && vm.Snapshot.Phase == ProductionPhase.Idle, "Cycles: PLC is idle again, no further batch is offered (" + vm.StateText + ")");
    Check(vm.Table?.Times is { Running: false } tm2 && tm2.Done.Count == 3 && tm2.Done.All(d => d >= 0), "Times: after the run the 3 batch durations stay on screen");
    // ---- editable PLC times / weighing limits with saved originals ----
    fake.Dm[288] = 5; fake.Dm[291] = 12; fake.Dm[329] = 40; fake.Dm[208] = 200; fake.Dm[212] = 30;
    var rdt = await vm.ReadPlcTimesAsync();
    Check(rdt.Values is { } vv && vv[288] == 5 && vv[329] == 40 && vv[212] == 3 && PlcBaseline.Load(settings) is { } bl && bl[288] == 5 && bl[212] == 30 && PlcBaseline.OriginalText(settings, "plc.limit.agbasag") == "5" && PlcBaseline.OriginalText(settings, "plc.time.d212") == "3",
        "Originals: first read stores the PLC values as the originals (limit D288 = 5, time D212 = 3 s) (" + rdt.Message + ")");
    settings.Set("plc.limit.agbasag", "9"); int w288 = WdCount("0288"), w291 = WdCount("0291");
    var snd = await vm.SendPlcTimesAsync(l => true);
    Check(snd.Ok && fake.Dm[288] == 9 && WdCount("0288") == w288 + 1 && WdCount("0291") == w291, "Limits: an edited limit is written (D288 -> 9, read back); limits left at -1 are never written (" + snd.Message + ")");
    fake.Dm[288] = 5; settings.Set("plc.limit.agbasag", PlcBaseline.OriginalText(settings, "plc.limit.agbasag")!); settings.Set("plc.limit.agbasag", "-1");
    Check(PlcBaseline.OriginalText(settings, "plc.limit.agbasag") == "5" && PlcBaseline.Load(settings)[288] == 5, "Originals: the saved original survives edits and later sends");
    settings.Set("production.multi_cycle", "false");
    fake.Cio.Clear(); fake.Dm[576] = 0; fake.Dm[578] = 0; fake.Dm[31] = 0; await vm.TickAsync(); await vm.TickAsync(); vm.CancelOrder();
    var legacy = await vm.StartProductionAsync(recipe3, new ProductionOrder(3m, "زبون4", "موقع", "", "", "", "", 0, "20"));
    Check(legacy?.Outcome == CommandOutcome.Acknowledged && fake.Dm[31] == 1 && vm.Order is { Started: 1, RunCycles: 1 }, "Cycles: with the option off the old behaviour remains (one batch per start, D31 = 1)");
    settings.Set("production.multi_cycle", "true");
    // ---- link lost in the middle of a run: the run is NOT closed as incomplete; it is read again from the PLC when the link returns ----
    fake.Cio.Clear(); foreach (var w in new[] { 576, 577, 578, 581, 128, 134, 138, 165 }) fake.Dm[w] = 0; Top(32, 0); Top(48, 0); Top(52, 0);
    await vm.TickAsync(); await vm.TickAsync(); vm.CancelOrder();
    var stL = await vm.StartProductionAsync(recipe3, new ProductionOrder(3m, "زبون5", "موقع", "", "", "", "", 0, "21"));
    fake.Dm[165] = 1; await vm.TickAsync(); Top(32, 150); Top(48, 75); Top(52, 30); await vm.TickAsync();
    vm.Disconnect(keepRun: true);
    bool noneL = store.LoadConsumption(DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddHours(1)).Count(x => x.OrderNo == "21") == 0;
    Top(32, 305); Top(48, 150); Top(52, 61); fake.Dm[165] = 3; fake.Cio[59] = (ushort)(fake.Cio.GetValueOrDefault(59) | 0b10001);   // the PLC finished both cycles on its own while the PC was blind
    await vm.ConnectAndVerifyAsync(); await vm.TickAsync(); await vm.TickAsync();
    var recsL = store.LoadConsumption(DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddHours(1)).Where(x => x.OrderNo == "21").OrderBy(x => x.BatchNo).ToList();
    Check(stL?.Outcome == CommandOutcome.Acknowledged && noneL && recsL.Count == 2 && recsL.All(x => x.Status == "COMPLETE") && recsL.Sum(x => x.Actual("AGG")) == 305 && recsL.Sum(x => x.Actual("CEM")) == 150 && recsL.Sum(x => x.Actual("WAT")) == 61 && vm.Order is { Completed: 2, Interrupted: null },
        "Link loss: run kept across the outage and completed from the PLC run totals after reconnect [" + string.Join(";", recsL.Select(x => x.BatchNo + ":" + x.Status + ":" + x.Actual("AGG"))) + "] " + vm.CommandMessage);
    { int r0 = WdCount("0578"); for (int i = 0; i < 8 && WdCount("0578") == r0; i++) { await Task.Delay(1000); await vm.TickAsync(); } fake.Cio.Clear(); fake.Dm[576] = 0; fake.Dm[578] = 0; await vm.TickAsync(); await vm.TickAsync(); vm.CancelOrder(); }
    // ---- «إضافة الماء»: litres for the whole order, shared equally by its batches ----
    { fake.Cio.Clear(); fake.Dm[576] = 0; fake.Dm[578] = 0; await vm.TickAsync(); await vm.TickAsync(); vm.CancelOrder();
      var stW = await vm.StartProductionAsync(recipe3, new ProductionOrder(3m, "زبون6", "موقع", "", "", "", "", 20m, "22"));
      Check(stW?.Outcome == CommandOutcome.Acknowledged && fake.Dm[31] == 2 && fake.Dm[26] == 40 && vm.Order?.CurrentBatch?.WaterKg == 40, "Extra water: 20 L on a 2-batch order = +10 per batch (water word D26 = 30 + 10 = " + fake.Dm[26] + ") " + vm.CommandMessage);
      fake.Cio.Clear(); fake.Dm[576] = 0; await vm.TickAsync(); await vm.TickAsync(); vm.CancelOrder(); }
    // ---- weighing thresholds (read only) ----
    fake.Dm[288] = 5; fake.Dm[291] = 12; fake.Dm[329] = 40; var wf = fake.Frames.Count(f => f.Substring(3, 2) == "WD"); var wl = await vm.ReadWeightLimitsAsync();
    Check(wl.Contains("AGBASAG") && wl.Contains("CMSONAG") && wl.Contains("CMVKNAG") && wl.Contains(": 12 ") && wl.Contains(": 40 ") && wl.Contains("لم يُكتب شيء"), "Limits: BASAG / SONAG / VKNAG are read from the PLC and listed (" + wl.Split('\n')[0] + ")");
    Check(fake.Frames.Count(f => f.Substring(3, 2) == "WD") == wf, "Limits: reading never writes to the PLC");
    // ---- cement: the start cap on the carried compensation (ladder MAIN#335/340/642) — reproduce +17 / -17 kg, then remove it through the program ----
    {
        // raw cement units (0.046875 kg): target 520 kg = 11093; 17 kg = 363. More cement is still falling after the screw stops (563) than the cap lets the PLC carry (200).
        const int target = 11093, flight = 563; foreach (var w in new[] { 566, 567, 568, 569 }) fake.Dm[w] = 200;
        int inc = flight, lastErr = 0;   // learned during the previous order
        int[] Order(int batches)
        {
            if (inc > fake.Dm[569]) inc = fake.Dm[569];                                     // every START
            var diff = new int[batches];
            for (int i = 0; i < batches; i++) { int corrected = target - lastErr, got = corrected - inc + flight; diff[i] = got - target; lastErr = got - corrected; inc += lastErr; }
            return diff;
        }
        var site = Order(3);
        Check(site is [363, -363, 0], "Sim: the ladder's start cap gives +17 kg in batch 1 and -17 kg in batch 2, as on site (" + string.Join("/", site) + ")");
        var keys = SettingsCatalog.All.Where(d => d.Key.StartsWith("plc.time.d") || d.Key.StartsWith("plc.limit.")).Select(d => d.Key).ToList();
        var keep = keys.Append(SettingsCatalog.PlcBaselineKey).ToDictionary(k => k, k => settings.Get(k));
        settings.Set(SettingsCatalog.PlcBaselineKey, "288=5", "test");                      // a baseline saved before this word was known
        var (_, vals) = await vm.ReadPlcTimesAsync();
        Check(vals is not null && vals.TryGetValue(569, out var cap) && cap == 200, "Comp cap: D566..D569 are read from the PLC with the other limits");
        foreach (var (w, v) in vals!) if (v is { } x) settings.Set(Propeton.Domain.PlcWeightLimits.ByWord(w)?.Key ?? "plc.time.d" + w, x.ToString(System.Globalization.CultureInfo.InvariantCulture), "test");
        settings.Set("plc.limit.c4incsnr", "600", "test");
        var shown = new List<string>(); var sent = await vm.SendPlcTimesAsync(l => { shown.AddRange(l); return true; });
        Check(sent.Ok && fake.Dm[569] == 600 && fake.Dm[568] == 200 && shown.Count == 1, "Comp cap: only the changed cap is written, after confirmation (" + sent.Message + " | " + shown.Count + ")");
        Check(Propeton.Infrastructure.Plc.PlcBaseline.Load(settings).GetValueOrDefault(569) == 200, "Comp cap: the machine's own value is kept for going back");
        inc = flight; lastErr = 0; var after = Order(3);
        Check(after is [0, 0, 0], "Sim: with the cap above the falling cement batch 1 is exact (" + string.Join("/", after) + ")");
        foreach (var (k, v) in keep) settings.Set(k, v, "test");
    }
    // ---- between-batch compensation words (read only): last error / carried correction / corrected target ----
    fake.Dm[1057] = 20; fake.Dm[1058] = 0xFFFF; fake.Dm[374] = 10; fake.Dm[118] = 55; fake.Dm[314] = 2; fake.Dm[315] = 1;   // CM1HATA +20, CM2HATA -1, CM1INC 10, CM1TARD 55
    await vm.TickAsync(); await vm.TickAsync();
    var comp = vm.Table?.Comp;
    Check(comp is { Rows.Count: 4 } && comp.Rows[1].Name == "سمنت" && comp.Rows[1].LastErr > 0 && comp.Rows[1].Carry > 0 && comp.Rows[1].Target > 0 && comp.Params.Contains("÷2 ×1"),
        "Comp: last error, carried correction and corrected target are read from the PLC and shown per material (" + comp?.Rows[1] + ")");
    // ---- change silo: words written during a run, selection kept for the next batches ----
    { if (!store.IsControllerAuthorized()) store.AuthorizeController("test", new string('a', 64), "ref");
      fake.Cio[59] = 0b0110; await vm.TickAsync(); await vm.TickAsync();
      var sw = await vm.SwitchCementSiloAsync(3);
      Check(sw.Ok && fake.Dm[600] == 1 && fake.Dm[598] == 0 && store.GetSiloSlots().Where(x => x.Selected).Select(x => x.Silo).SequenceEqual(new[] { 3 }), "UI: silo switch during a run writes MCM3AL and selects silo 3 (" + sw.Message + ")");
      var frames0 = fake.Frames.Count; var redraws = 0; Action count = () => redraws++; vm.WeightsRefreshed += count;
      await vm.TickAsync(); vm.WeightsRefreshed -= count;
      Check(fake.Frames.Count > frames0, "UI: full tick still reads after the split (" + (fake.Frames.Count - frames0) + " frames, " + redraws + " mid-read weight redraws)");
      fake.Cio[59] = 0; }
    // ---- short scale read: two frames while nothing changes, a whole weight read when an output changes ----
    { await vm.TickAsync(); await vm.FastTickAsync(); int f0 = fake.Frames.Count; await vm.FastTickAsync(); int small = fake.Frames.Count - f0;
      fake.Cio[72] = 1; f0 = fake.Frames.Count; await vm.FastTickAsync(); int big = fake.Frames.Count - f0; fake.Cio[72] = 0; await vm.FastTickAsync();
      Check(small == 2 && big > small, "UI: scale read is 2 frames, and re-reads tares/finals when a gate output changes (" + small + " / " + big + ")"); }
    // ---- the table follows the PLC's own weight words at the fast rate, not once a second ----
    { await vm.TickAsync(); await vm.FastTickAsync(); fake.Dm[131] = 0; await vm.FastTickAsync(); fake.Dm[131] = 345; int f1 = fake.Frames.Count; await vm.FastTickAsync();
      var row = vm.Table!.Rows.First(x => x.Key == "AGG4").Measured; fake.Dm.Remove(131); await vm.FastTickAsync();
      Check(row > 0 && fake.Frames.Count - f1 >= 2, "UI: a new finished weight reaches the table on the next fast read (" + row + ")"); }
    // ---- manual mode notice and a batch waiting for one scale ----
    { fake.Cio[64] = 0; fake.Cio.Remove(97); await vm.TickAsync();
      Check(vm.OperatorAlarms.Any(a => a.Code == "PLC_MANUAL_MODE"), "UI: panel on manual raises the manual-mode notice");
      fake.Cio[64] = 0b10; await vm.TickAsync();
      Check(!vm.OperatorAlarms.Any(a => a.Code == "PLC_MANUAL_MODE"), "UI: back on automatic clears it");
      vm.DischargeStuckAfter = TimeSpan.Zero; fake.Cio[44] = (1 << 5) | (1 << 3) | (1 << 4); fake.Dm[146] = 40; fake.Dm[291] = 10; await vm.TickAsync(); await vm.TickAsync(); await vm.TickAsync(); await vm.TickAsync();
      var stuck = vm.OperatorAlarms.FirstOrDefault(a => a.Code == "BATCH_NOT_FINISHING");
      Check(stuck is not null && stuck.Title.Contains("الإسمنت") && stuck.Message.Contains("40") && stuck.Message.Contains("10"), "UI: unfinished batch names the cement scale and its empty limit (" + stuck?.Message + ")");
      // the finished water scale weighs the next cycle while the cement one still waits: the notice must still come
      for (int i = 0; i < 4; i++) { fake.Dm[147] = (ushort)(1000 + 500 * i); await vm.TickAsync(); }
      Check(vm.OperatorAlarms.Any(a => a.Code == "BATCH_NOT_FINISHING"), "UI: filling another scale does not silence the unfinished-batch notice");
      fake.Cio.Remove(44); fake.Dm.Remove(146); fake.Dm.Remove(147); fake.Dm.Remove(291); await vm.TickAsync(); }
    // ---- false alarms: paused batch, and a running batch with a quiet moment (mixing) ----
    { fake.Cio.Clear(); fake.Cio[64] = 0b10; fake.Dm[576] = 0; fake.Dm[577] = 1; fake.Cio[44] = (1 << 5) | (1 << 3) | (1 << 4);
      for (int i = 0; i < 4; i++) await vm.TickAsync();
      Check(!vm.OperatorAlarms.Any(a => a.Code == "BATCH_NOT_FINISHING"), "False alarm: a batch the operator paused is not «unfinished»");
      fake.Cio.Clear(); fake.Cio[64] = 0b10; fake.Dm[577] = 0; vm.CancelOrder(); await vm.TickAsync(); await vm.TickAsync();
      fake.Cio[59] = 0b110; await vm.TickAsync(); await Task.Delay(10_500); await vm.TickAsync();
      Check(vm.PlcFaults.Any(a => a.Code == "PLC_AGG_STALL"), "A batch where nothing ever opens is still reported");
      fake.Cio[72] = 1; await vm.TickAsync(); fake.Cio.Remove(72); await vm.TickAsync(); await Task.Delay(10_500); await vm.TickAsync();
      Check(!vm.PlcFaults.Any(a => a.Code == "PLC_AGG_STALL"), "False alarm: a quiet moment after weighing is not «no gate opened»");
      fake.Cio.Clear(); fake.Cio[64] = 0b10; await vm.TickAsync(); await vm.TickAsync(); }
    // ---- produced volume counts a batch as soon as the PLC says it is in the mixer, and keeps it after a reset ----
    { fake.Cio.Clear(); fake.Cio[64] = 0b10; fake.Dm[576] = 0; fake.Dm[578] = 0; await vm.TickAsync(); await vm.TickAsync(); vm.CancelOrder();
      var st = await vm.StartProductionAsync(recipe3, new ProductionOrder(2m, "زبون7", "موقع", "", "", "", "", 0m, "23"));
      await vm.TickAsync(); await vm.TickAsync(); var prod0 = vm.Table?.ProducedM3;
      // live: while a gate is filling the scale, the produced quantity rises with the weight (2 m3 order, 100 kg sand + 50 kg cement per m3)
      fake.Cio[72] = 1; fake.Dm[144] = 30; await vm.TickAsync(); await vm.TickAsync(); var live1 = vm.Table?.ProducedM3;
      fake.Dm[144] = 75; await vm.TickAsync(); await vm.TickAsync(); var live2 = vm.Table?.ProducedM3;
      fake.Dm[144] = 20; await vm.TickAsync(); await vm.TickAsync(); var live3 = vm.Table?.ProducedM3;   // a jumpy reading never takes the number back
      fake.Cio.Remove(72); fake.Dm[144] = 0;
      Check(live1 > 0 && live2 > live1 && live2 < 2m && live3 == live2, "UI: produced m3 rises live while weighing and never steps back (" + live1 + " / " + live2 + " / " + live3 + ")");
      fake.Cio[59] = (ushort)(fake.Cio.GetValueOrDefault(59) | 1); await vm.TickAsync(); await vm.TickAsync(); var inMixer = vm.Table?.ProducedM3;
      fake.Cio[59] = 0; fake.Dm[576] = 0; await vm.TickAsync(); await vm.TickAsync();
      Check(st is not null && prod0 == 0 && inMixer >= live2 && vm.Table?.ProducedM3 == inMixer, "UI: produced m3 rises at MURTSON and survives a reset (" + prod0 + " / " + inMixer + " / " + vm.Table?.ProducedM3 + ") " + vm.CommandMessage);
      vm.CancelOrder(); }
    // ---- a start that was not confirmed is held for the operator, never resent by itself ----
    { fake.Cio.Clear(); fake.Cio[64] = 0b10; fake.Dm[576] = 0; fake.Dm[578] = 0; await vm.TickAsync(); await vm.TickAsync(); vm.CancelOrder();
      fake.AckStart = false; settings.Set("safety.lock_unresolved_start", "true");
      await vm.StartProductionAsync(recipe3, new ProductionOrder(2m, "زبون8", "موقع", "", "", "", "", 0m, "24"));
      fake.Dm[576] = 0; fake.Cio[59] = 0; await vm.TickAsync(); await vm.TickAsync();
      int writes = fake.WriteCount; await vm.TickAsync(); await vm.TickAsync();
      Check(vm.OrderHeld is not null && !vm.NextBatchDue && fake.WriteCount == writes, "UI: unconfirmed start is held, nothing resent (" + vm.OrderHeld + ")");
      fake.AckStart = true; vm.CancelOrder(); vm.Disconnect();
      Check(!vm.Snapshot!.Connected && vm.Table is null, "UI: after disconnect the screen does not keep live-looking numbers");
      await vm.ClosedAsync(); vm.Connect(); Check(vm.IsLinkOpen, "UI: once the old port is released the link opens again"); await vm.TickAsync(); await vm.TickAsync(); }
    // ---- while the operator's own start is still downloading, the screen timer must not start the same batch again ----
    { fake.Cio.Clear(); fake.Cio[64] = 0b10; fake.Dm[576] = 0; fake.Dm[578] = 0; settings.Set("production.multi_cycle", "false");
      await vm.TickAsync(); await vm.TickAsync(); vm.CancelOrder();
      fake.AckStart = false; settings.Set("safety.lock_unresolved_start", "true");
      await vm.StartProductionAsync(recipe3, new ProductionOrder(6m, "زبون9", "موقع", "", "", "", "", 0m, "25"));
      fake.AckStart = true; fake.Dm[576] = 0; fake.Cio[59] = 0; await vm.TickAsync(); await vm.TickAsync();
      vm.Order!.SawNonIdle = true;   // the state after a finished batch whose next one was deferred
      int Starts() => fake.Frames.Count(f => f.Substring(3, 6) == "WD0576" && f.Substring(9, 4) == "0001");
      int s0 = Starts(); fake.WriteDelayMs = 100;
      var first = vm.StartNextBatchAsync();   // the operator answers «yes»
      var overlap = vm.StartNextBatchAsync();   // a second request while the first is still downloading
      bool due = false; while (!first.IsCompleted) { await vm.TickAsync(); due |= vm.NextBatchDue; await Task.Delay(10); if (due) break; }
      var second = await overlap;
      var r1 = await first; fake.WriteDelayMs = 0;
      Check(!due && second is null && Starts() - s0 == 1 && r1?.Outcome == CommandOutcome.Acknowledged && !vm.CommandMessage.Contains("رُفض"),
          "UI: a start in progress is not repeated (due=" + due + ", starts=" + (Starts() - s0) + ", " + vm.CommandMessage + ")");
      vm.CancelOrder(); settings.Set("production.multi_cycle", "true"); settings.Set("safety.lock_unresolved_start", "true"); fake.Cio.Clear(); fake.Cio[64] = 0b10; await vm.TickAsync(); }
    // ---- a material set to 0 is downloaded as 0, and its gate opening is reported ----
    { fake.Cio.Clear(); fake.Cio[64] = 0b10; fake.Dm[576] = 0; fake.Dm[578] = 0; settings.Set("production.multi_cycle", "false");
      for (int w = 16; w <= 28; w++) fake.Dm[w] = 999;   // leftovers of an earlier recipe
      await vm.TickAsync(); await vm.TickAsync(); vm.CancelOrder();
      await vm.StartProductionAsync(recipe3, new ProductionOrder(1.5m, "زبون10", "موقع", "", "", "", "", 0m, "26"));
      var zeros = new[] { 17, 18, 19, 20, 21, 28 };   // D22..D25: the cement goes to the one selected silo
      Check(zeros.All(w => fake.Dm[w] == 0) && fake.Dm[16] > 0 && Enumerable.Range(22, 4).Count(w => fake.Dm[w] > 0) == 1, "Zero: every material set to 0 is written to the PLC as 0 (" + string.Join(",", zeros.Where(w => fake.Dm[w] != 0).Select(w => "D" + w)) + ")");
      bool Warned(string key) => vm.PlcFaults.Any(a => a.Code == "ZERO_GATE_" + key && a.Severity == Severity.Critical);
      fake.Cio[72] = 1; await vm.TickAsync(); await vm.TickAsync();
      Check(!vm.PlcFaults.Any(a => a.Code.StartsWith("ZERO_GATE_")), "Zero: the gate of a material in the recipe raises nothing");
      fake.Cio[72] = 1 << 6; await vm.TickAsync();
      Check(Warned("AGG4"), "Zero: a gate opening for a material set to 0 is a critical alarm");
      fake.Cio.Remove(72); await vm.TickAsync();
      Check(Warned("AGG4"), "Zero: the alarm stays until the batch ends");
      fake.Cio.Clear(); fake.Cio[64] = 0b10; fake.Dm[576] = 0; await vm.TickAsync(); await vm.TickAsync();
      Check(!Warned("AGG4"), "Zero: cleared once the batch is over");
      vm.CancelOrder(); settings.Set("production.multi_cycle", "true"); await vm.TickAsync(); }
    // ---- gate watch on the live screen: numbers inside the batch stay quiet, past the batch they are reported ----
    { fake.Cio.Clear(); fake.Cio[64] = 0b10; fake.Dm[576] = 0; fake.Dm[578] = 0; fake.Dm[144] = 112; settings.Set("production.multi_cycle", "false"); settings.Set("safety.gate_watch", "true");
      await vm.TickAsync(); await vm.TickAsync(); vm.CancelOrder();
      await vm.StartProductionAsync(recipe3, new ProductionOrder(1.5m, "زبون11", "موقع", "", "", "", "", 0m, "27"));
      async Task Read(ushort scale, bool open) { fake.Dm[144] = scale; fake.Cio[72] = (ushort)(open ? 1 : 0); await vm.TickAsync(); }
      bool Stuck() => vm.PlcFaults.Any(a => a.Code.StartsWith("PLC_GATE_STUCK"));
      await Read(112, false); await Read(130, true); await Read(160, false); await Task.Delay(2500); await Read(200, false); await Read(230, false);   // 118 kg of the 150 needed (1 unit = 1 kg here)
      Check(!Stuck(), "UI: weight still inside the batch raises no stuck-gate notice");
      await Read(400, false); await Read(500, false);
      Check(Stuck(), "UI: weight flowing past the batch is reported");
      vm.CancelOrder(); settings.Set("production.multi_cycle", "true"); settings.Set("safety.gate_watch", "false"); fake.Dm.Remove(144); fake.Cio.Clear(); fake.Cio[64] = 0b10; fake.Dm[576] = 0; await vm.TickAsync(); await vm.TickAsync(); }
    // ---- a panel run is checked against the weights the PLC itself holds ----
    { fake.Cio.Clear(); fake.Cio[64] = 0b10; fake.Dm[576] = 0; fake.Dm[578] = 0; vm.CancelOrder(); await vm.TickAsync(); await vm.TickAsync();
      for (int w = 16; w <= 28; w++) fake.Dm[w] = 0;
      fake.Dm[16] = 2000; fake.Cio[59] = 0b10; await vm.TickAsync(); await vm.TickAsync(); await vm.TickAsync();
      var req = vm.Table!.Rows[0].Required;
      Check(req > 0, "UI: panel run takes its required weights from the PLC (" + req + ")");
      fake.Dm[16] = 0; fake.Cio[59] = 0; await vm.TickAsync(); await vm.TickAsync(); }
    // ---- closing and reopening keeps the order, asks before going on, and records the run once ----
    { fake.Cio.Clear(); fake.Cio[64] = 0b10; fake.Dm[576] = 0; fake.Dm[578] = 0; vm.CancelOrder(); await vm.TickAsync(); await vm.TickAsync();
      await vm.StartProductionAsync(recipe3, new ProductionOrder(8m, "زبون9", "موقع", "", "", "", "", 0m, "25"));
      await vm.TickAsync(); var left = vm.Order!.Split.Count - vm.Order.Started; var row = vm.Order.RowId;
      var files = new Propeton.Infrastructure.Recovery.RecoveryFiles(Path.Combine(Path.GetTempPath(), "resume-" + Guid.NewGuid().ToString("N")));
      vm.Recovery = files; vm.SaveRunState();
      var vm2 = new MonitorViewModel(cat, store, settings, (s, a) => SerialTransportFactory.Wrap(fake, a)) { LicenceCheck = () => true, Recovery = files };
      vm2.RestoreRecovery();
      Check(vm2.Order is { } r2 && r2.RowId == row && r2.Split.Count - r2.Started == left && !vm2.NextBatchDue && vm2.BatchActive, "UI: order and running batch survive a restart (" + left + " left, held: " + vm2.OrderHeld + ")");
      vm.CancelOrder();
      var gone = new MonitorViewModel(cat, store, settings, (s, a) => SerialTransportFactory.Wrap(fake, a)) { LicenceCheck = () => true, Recovery = files };
      gone.RestoreRecovery();
      Check(gone.Order is null, "UI: a cancelled order does not come back");
      fake.Cio.Clear(); fake.Cio[64] = 0b10; fake.Dm[576] = 0; await vm.TickAsync(); await vm.TickAsync();
      settings.Set("production.multi_cycle", "false");
      fake.AckStart = false; await vm.StartProductionAsync(recipe3, new ProductionOrder(8m, "زبون10", "موقع", "", "", "", "", 0m, "26")); fake.AckStart = true;
      var vm3 = new MonitorViewModel(cat, store, settings, (s, a) => SerialTransportFactory.Wrap(fake, a)) { LicenceCheck = () => true, Recovery = files };
      vm3.RestoreRecovery();
      Check(vm3.OrderHeld == MonitorViewModel.ResumedReason && !vm3.NextBatchDue, "UI: a resumed order with batches left waits for the operator");
      vm.CancelOrder(); vm.Recovery = null; settings.Set("production.multi_cycle", "true"); fake.Dm[576] = 0; fake.Cio[59] = 0; await vm.TickAsync(); }
    // ---- the record of a run started here carries its order, from the very first poll ----
    { fake.Cio.Clear(); fake.Cio[64] = 0b10; fake.Dm[576] = 0; fake.Dm[578] = 0; vm.CancelOrder(); await vm.TickAsync(); await vm.TickAsync();
      await vm.StartProductionAsync(recipe3, new ProductionOrder(8m, "زبون11", "موقع", "", "", "", "", 0m, "27")); await vm.TickAsync();
      var rec = (ConsumptionRecorder)typeof(MonitorViewModel).GetField("_recorder", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(vm)!;
      var ctx = rec.Export()?.Context;
      Check(ctx?.Customer == "زبون11", "UI: a program run is recorded with its order, not as a panel run (" + (rec.Active ? ctx?.Customer ?? "NO ORDER" : "not tracked") + ")");
      int startAt = fake.Frames.FindLastIndex(f => f.Substring(3, 2) == "WD" && f.Substring(5, 4) == "0576");
      var tops = cat.TryGet("AG1TOP", out var top) ? fake.Frames.FindLastIndex(startAt, f => f.Substring(3, 2) == "RD" && int.Parse(f.Substring(5, 4)) <= top.Address.Word && int.Parse(f.Substring(5, 4)) + int.Parse(f.Substring(9, 4)) > top.Address.Word) : -1;
      Check(vm.Order!.RunCycles > 1 && startAt > 0 && tops >= 0, "UI: the run totals are read before START is sent");
      vm.CancelOrder(); fake.Dm[576] = 0; fake.Cio[59] = 0; await vm.TickAsync(); await vm.TickAsync(); }
    // ---- a start cut off before it began is cleared by itself, once, and nothing is restarted ----
    { fake.Cio.Clear(); fake.Cio[64] = 0b10; fake.Dm[576] = 0; fake.Dm[578] = 0; fake.Dm[586] = 0; vm.CancelOrder(); await vm.TickAsync(); await vm.TickAsync();
      settings.Set("safety.stuck_start_seconds", "5"); settings.Set("production.multi_cycle", "false");
      fake.AckStart = false;
      await vm.StartProductionAsync(recipe3, new ProductionOrder(8m, "زبون12", "موقع", "", "", "", "", 0m, "28")); fake.AckStart = true;
      int Count(string word) => fake.Frames.Count(f => f.Substring(3, 2) == "WD" && f.Substring(5, 4) == word && f.Substring(9, 4) == "0001");
      int starts = Count("0576"), resets = Count("0586");
      await vm.TickAsync(); Check(Count("0586") == resets, "UI: no reset while the start request is still young");
      Check(vm.Order!.Started == 0, "UI: a standing start request is not counted as started batches (" + vm.Order!.Started + ")");
      await Task.Delay(5500); await vm.TickAsync(); await Task.Delay(300);
      Check(Count("0586") == resets + 1, "UI: a stuck start request is cleared by one full reset (" + (Count("0586") - resets) + " | " + vm.Snapshot?.Phase + " | " + vm.CommandMessage + ")");
      fake.Dm[576] = 0; fake.Dm[586] = 0; await vm.TickAsync(); await vm.TickAsync(); await vm.TickAsync();
      Check(Count("0576") == starts && Count("0586") == resets + 1 && vm.OrderHeld == MonitorViewModel.RecoveredReason && vm.Order!.Started == 0 && !vm.NextBatchDue,
          "UI: after recovery nothing is started, the operator decides (" + vm.OrderHeld + " | started " + vm.Order?.Started + ")");
      vm.CancelOrder(); settings.Set("production.multi_cycle", "true"); settings.Set("safety.stuck_start_seconds", "20"); }
    // ---- live table: hand-computed footer (required 1000+500+300+150+2, weighed 1010 sand only) ----
    { var tb = ProductionTable.Build(new RecipeForm(0, 1, "n", "C", new decimal[] { 1000, 500, 0, 0 }, new decimal[] { 300, 0, 0, 0 }, 150, 2, 0), 2m, 10m, 2, 5, true,
          new Dictionary<string, decimal> { ["AGG1"] = 1010 }, new Dictionary<string, decimal> { ["AGG1"] = 990 }, true, 0);
      Check(tb.BatchRequired == 1952 && tb.BatchMeasured == 1010 && tb.TotalMeasured == 2000 && tb.BatchDiff == 10, "UI: footer columns are the sums of the rows; unweighed materials are not a shortage (" + tb.BatchRequired + "/" + tb.BatchMeasured + "/" + tb.TotalMeasured + "/" + tb.BatchDiff + ")"); }
    // ---- live table «مقاس»: hand-computed scale readings ----
    { var w = new Dictionary<string, decimal>(); var lit = new HashSet<string>(); var gated = new Dictionary<string, int>();
      decimal K(string t) => w.TryGetValue(t, out var v) ? v : 0;
      w["SU1OLC"] = 100; w["DARASU1"] = 100; w["SU1LCR"] = 160; lit.Add("QSU21AC");
      var one = ProductionTable.Measure(K, lit.Contains, gated, true);
      Check(one["WAT"] == 160, "UI: second water tank is added to the finished first one (" + one["WAT"] + ")");
      w["DARAKT1"] = 0; w["KT1OLC"] = 2; w["DARAKT1"] = 2; w["KT1LCR"] = 3.5m; lit.Add("QKT2ST");
      Check(ProductionTable.Measure(K, lit.Contains, gated, true)["ADD"] == 3.5m, "UI: second additive is added too");
      w["AG1DARA"] = 0; w["AGR1LCR"] = 995; lit.Add("QAG11AC"); ProductionTable.Measure(K, lit.Contains, gated, true); lit.Clear(); w["AGR1LCR"] = 1002;
      var settle = ProductionTable.Measure(K, lit.Contains, gated, true);
      Check(settle["AGG1"] == 1002 && settle["AGG2"] == 0, "UI: the number stays while the PLC has not stored the finished weight (" + settle["AGG1"] + ")");
      w["AG1OLC"] = 1003; w["AG1DARA"] = 1003;
      Check(ProductionTable.Measure(K, lit.Contains, gated, true)["AGG1"] == 1003, "UI: then the finished weight takes over");
      // seen on site: the PLC's running word said 60 while the cement scale already showed 150
      var w2 = new Dictionary<string, decimal> { ["CMLCR"] = 150, ["CM4OLC"] = 60 }; var lit2 = new HashSet<string> { "QCM4ST" };
      decimal K2(string t) => w2.TryGetValue(t, out var v) ? v : 0;
      Check(ProductionTable.Measure(K2, lit2.Contains, new Dictionary<string, int>(), true)["CEM4"] == 150, "UI: while its gate is running the number follows the scale itself");
      var shown = ProductionTable.Build(new RecipeForm(0, 1, "n", "C", new decimal[] { 755.5m, 0, 0, 0 }, new decimal[] { 0, 0, 0, 0 }, 0, 4.25m, 0), 1, 1, 1, 1, true,
          new Dictionary<string, decimal> { ["AGG1"] = 756.4m, ["ADD"] = 4.32m }, new Dictionary<string, decimal>(), true, 0).Shown(0);
      Check(shown.Rows[0].Required == 756 && shown.Rows[0].Measured == 756 && shown.Rows[0].Diff == 0 && shown.Rows[9].Required == 4.3m && shown.Rows[9].Diff == 0 && shown.BatchDiff == 0,
          "UI: the difference agrees with the printed digits (" + shown.Rows[0].Required + "/" + shown.Rows[0].Measured + "/" + shown.Rows[0].Diff + ", additive " + shown.Rows[9].Required + "/" + shown.Rows[9].Measured + ")"); }
    // ---- one short read failure keeps the known phase; a lasting one raises «unknown» ----
    { await vm.TickAsync(); var known = vm.Snapshot!.Phase; fake.Silent = true; await vm.TickAsync();
      Check(vm.Snapshot!.Phase == known && known != ProductionPhase.UnknownUntilReconciled, "UI: a single failed read does not raise the unknown-state phase (" + vm.Snapshot.Phase + ")");
      vm.UnknownAlarmDelay = TimeSpan.Zero; await vm.TickAsync();
      Check(vm.Snapshot!.Phase == ProductionPhase.UnknownUntilReconciled, "UI: a lasting outage still raises it");
      fake.Silent = false; await vm.TickAsync(); }
    fake.Silent = true; await vm.TickAsync();
    Check(vm.Phase == Propeton.Desktop.ViewModels.LinkPhase.Failed, "UI: silent port => phase Failed (red)");
    Check(!vm.IsLinkAnswering && vm.StateText.Contains("مصالحة"), "UI: silent port => not Fresh, state unknown (" + vm.StateText + ")");
    int before = fake.WriteCount;
    var blocked = await vm.SendAsync("RESET_NEXT_REQUEST");
    Check(blocked?.Outcome == CommandOutcome.Rejected && fake.WriteCount == before, "UI: no command is sent while the state is unknown");
    Check(store.Count("command_attempts") >= 3, "UI: attempts audited as LIVE");
}
catch (Exception e) { Check(false, "UI: exception " + e); }
finally { SqliteCleanup(); }

// ---- themes: every theme keeps text readable on its own surfaces (WCAG-style contrast) ----
{
    System.Windows.Media.Color C(string h) => (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(h);
    foreach (var th in Propeton.Desktop.Theming.ThemeManager.Themes)
    {
        double R(string fg, string bg) => Propeton.Desktop.Theming.ThemeManager.Contrast(C(th.Tokens[fg]), C(th.Tokens[bg]));
        double main = Math.Min(R("FgMain", "PanelBg"), R("FgMain", "PageBg")), muted = R("FgMuted", "PanelBg"), btn = R("AccentFg", "Accent");
        double needMain = th.HighContrast ? 15 : 7;
        Check(main >= needMain && muted >= 4.5 && btn >= 4.5, "Theme " + th.Key + ": contrast main " + main.ToString("0.0") + " (>=" + needMain + "), muted " + muted.ToString("0.0") + " (>=4.5), button " + btn.ToString("0.0") + " (>=4.5)");
    }
    Check(Propeton.Desktop.Theming.ThemeManager.Themes.Count == 4, "Themes: light, dark, industrial, high contrast are present");
    var m1 = Propeton.Desktop.Theming.ThemeManager.Map(System.Windows.Media.Colors.Orange, Propeton.Desktop.Theming.Role.Fg, Propeton.Desktop.Theming.ThemeManager.Themes[1]);
    var m2 = Propeton.Desktop.Theming.ThemeManager.Map(System.Windows.Media.Colors.Orange, Propeton.Desktop.Theming.Role.Fg, Propeton.Desktop.Theming.ThemeManager.Themes[1]);
    Check(m1 == m2, "Theme colour mapping is deterministic");
    // ---- a whole 50 m3 pour: with the site's cement cap, then with the cap above the falling cement ----
    await CutSim.RunAsync(Check, TagCatalog.LoadEmbedded());
    await AirShockSim.RunAsync(Check, TagCatalog.LoadEmbedded());
    await StartAbortSim.RunAsync(Check, TagCatalog.LoadEmbedded());
    await ResetSpeedSim.RunAsync(Check, TagCatalog.LoadEmbedded());
    await ResetConfirmSim.RunAsync(Check, TagCatalog.LoadEmbedded());
    PollTickerSim.Run(Check);
    await AggExcessSim.RunAsync(Check, TagCatalog.LoadEmbedded());
    await AggExcessSim.RunTotalAsync(Check, TagCatalog.LoadEmbedded());
    await AggExcessSim.RunSafetyAsync(Check, TagCatalog.LoadEmbedded());
    await AggExcessSim.RunLostLinkAsync(Check, TagCatalog.LoadEmbedded());
    await AggExcessSim.RunDurableAsync(Check, TagCatalog.LoadEmbedded());
    await AggExcessSim.RunResumeAsync(Check, TagCatalog.LoadEmbedded());
    await AggExcessSim.RunTuneAsync(Check, TagCatalog.LoadEmbedded());
    await AggExcessSim.RunFinalAsync(Check, TagCatalog.LoadEmbedded());
    await AggExcessSim.Run55Async(Check, TagCatalog.LoadEmbedded());
    await AggExcessSim.RunFreshTareAsync(Check, TagCatalog.LoadEmbedded());
    await AggExcessSim.RunUnsavedMiddleAsync(Check, TagCatalog.LoadEmbedded());
    AggExcessSim.CheckExcessSurvivesRestart(Check);
    await PourSim.RunAsync(Check, TagCatalog.LoadEmbedded(), 200, keep: false);   // the site's problem
    await PourSim.RunAsync(Check, TagCatalog.LoadEmbedded(), 200);                // the program's fix
    await PourSim.RunAsync(Check, TagCatalog.LoadEmbedded(), 200, flight: 2000);  // the safety ceiling
    await PourSim.RunAsync(Check, TagCatalog.LoadEmbedded(), 700, linkDrop: true);
}
void SqliteCleanup() { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); foreach (var x in new[] { db, db + "-wal", db + "-shm" }) { try { File.Delete(x); } catch { } } }
Console.WriteLine(errors.Count == 0 ? "UI SMOKE PASSED" : "UI SMOKE FAILED: " + string.Join(" | ", errors));
return errors.Count == 0 ? 0 : 1;
