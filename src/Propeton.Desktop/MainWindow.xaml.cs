using System.Globalization;
using System.Media;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Propeton.Desktop.Audio;
using Propeton.Desktop.ViewModels;
using Propeton.Desktop.Views;
using Propeton.Domain;
using Propeton.Infrastructure.Database;
using Propeton.Infrastructure.Diagnostics;
using Propeton.Infrastructure.Plc;
using Propeton.Infrastructure.Security;

namespace Propeton.Desktop;

public partial class MainWindow : Window
{
    private readonly SqlitePlantStore _store;
    private RecipeForm? _activeRecipe; private ReportsView _reports = null!; private CementStockView _cementStock = null!; private CementPurchasesView _cementBuy = null!;
    private readonly PollTicker _timer = new(System.Windows.Threading.Dispatcher.CurrentDispatcher) { Interval = TimeSpan.FromMilliseconds(750) };
    private readonly PollTicker _fast = new(System.Windows.Threading.Dispatcher.CurrentDispatcher) { Interval = TimeSpan.FromMilliseconds(30) };
    private bool _busy; private int _tick;
    private MonitorViewModel? _monitor; private TagBrowserViewModel? _tags;
    private SettingsService _settings = null!; private SettingsView _settingsView = null!; private NotificationsView _notifView = null!; private RecipeFormView _recipeView = null!; private SiloSelectView _siloView = null!; private readonly Dictionary<string, MasterDataView> _masterViews = new();
    private readonly ProductionView _production = new();
    private PlantSnapshot? _last; private DateTime _alertUntil;
    private readonly string _dbPath; private AppearanceView _appearance = null!;
    private readonly string? _restoreNote; private BackupView _backupView = null!; private DateTime _lastBackup = DateTime.Now; private int _backupBusy;
    private readonly Dictionary<string, TabItem> _pages = new();
    private readonly PaddedViewCache _paddedViews = new();
    private readonly CompletionSignalGate _completionSignals = new();
    private NotificationPopupManager _popups = null!;
    private string? _criticalBannerCode;
    private UserService _users = null!; private AppUser? _me; private UsersView _usersView = null!; private DateTime _lastInput = DateTime.Now; private bool _locked; private readonly DispatcherTimer _idle = new() { Interval = TimeSpan.FromSeconds(10) };

    public MainWindow()
    {
        InitializeComponent();
        ThemeBtn.ToolTip = ThemeText.QuickToggleTip; ThemeManager.Changed += UpdateThemeButton; UpdateThemeButton();
        _dbPath = Environment.GetEnvironmentVariable("PROPETON_DB") is { Length: > 0 } ovr ? ovr : System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PropetonNext", "propeton.sqlite"); // PROPETON_DB: verification aid only
        // never larger than the usable screen (older XP-era monitors are often 1024x768 / 1366x768)
        var wa = SystemParameters.WorkArea; Width = Math.Min(Width, wa.Width); Height = Math.Min(Height, wa.Height); MinWidth = Math.Min(MinWidth, wa.Width); MinHeight = Math.Min(MinHeight, wa.Height);
        try { _restoreNote = BackupService.ApplyPendingRestore(_dbPath); }   // staged restore is applied BEFORE the database is opened
        catch (RestoreBlockedException ex)
        {   // nothing is opened: opening would create an empty database, and no run, retry or connection may start
            ApplicationFailureLog.Write("RESTORE_BLOCKED", ex);
            MessageBox.Show(ex.Message, "استعادة غير مكتملة", MessageBoxButton.OK, MessageBoxImage.Error);
            Environment.Exit(1);
        }
        _store = new SqlitePlantStore(_dbPath);
        Loaded += (_, _) => Init();
        PreviewKeyDown += SpaceHold_KeyDown;
        SizeChanged += (_, e) => TopBar.Padding = new Thickness(16, e.NewSize.Height < 700 ? 2 : 9, 16, e.NewSize.Height < 700 ? 2 : 9);   // the header gives way first
        PreviewKeyDown += (_, _) => _lastInput = DateTime.Now; PreviewMouseDown += (_, _) => _lastInput = DateTime.Now; PreviewMouseMove += (_, _) => _lastInput = DateTime.Now;
        Closing += (_, e) => { if (_backupView is { Restoring: true }) { e.Cancel = true; FlashBackup("انتظر انتهاء تجهيز الاستعادة قبل الإغلاق.", true); return; } if (!ConfirmClose()) { e.Cancel = true; return; } _watchdog?.Dispose(); _timer.Stop(); _fast.Stop(); _monitor?.Disconnect(keepRun: _settings.GetBool("safety.resume_after_restart")); BackupOnExit(); };
    }

    private void Init()
    {
        try
        {
            _store.Initialize();
            _settings = new SettingsService(_store);
            try
            {   // one-time: mix time, bunker discharge and the four discharge delays take the legacy Probeton per-recipe values (RDEFAULT.DBF)
                if (_settings.GetInt(PlcTimeTable.LegacyTimesMigrationKey) == 0)
                {
                    foreach (var kv in PlcTimeTable.LegacyRecipeSeconds) _settings.Set("plc.time.d" + kv.Key, kv.Value.ToString(CultureInfo.InvariantCulture));
                    _settings.Set(PlcTimeTable.LegacyTimesMigrationKey, "1");
                }
            }
            catch (Exception) { /* defaults already carry the legacy values; a failed one-time write must not stop the app */ }
            _users = new UserService(_store);
            RecoveryFlow.TryRun(_users, _dbPath);
            RecoveryFlow.ShowProblems(_store);
            if (!string.IsNullOrEmpty(DevHooks.SnapshotPng)) _me = new AppUser(0, "snapshot", "snapshot", true, true, true, new HashSet<string>(), null);
            else if (!SignIn(_users.Count == 0, null, null)) { Close(); return; }
            if (_settings.GetBool("backup.auto_on_start")) { try { RunBackup("start"); } catch (Exception ex) { ApplicationFailureLog.Write("BACKUP_START", ex); } }
            // A restore replaces the history and its seals: leave a trace in the database that came back.
            if (_restoreNote is not null) _store.RecordNotificationEvent(new DesiredAlarm($"RESTORE_{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}", Severity.Warning, "استعادة نسخة احتياطية", _restoreNote));
            if (_restoreNote is not null) MessageBox.Show(_restoreNote, "استعادة نسخة احتياطية", MessageBoxButton.OK, _restoreNote.StartsWith("تمت", StringComparison.Ordinal) ? MessageBoxImage.Information : MessageBoxImage.Warning);
            _store.PruneNotifications(_settings.GetInt("notify.retention_days"));
            var catalog = TagCatalog.LoadEmbedded();
            _store.ImportTagCatalog(catalog, "CXT:PI150-04T");
            _monitor = new MonitorViewModel(catalog, _store, _settings) { EnsureAuthorized = AuthorizeAsync, ConfirmRecovery = ConfirmRecovery, ConfirmCompensationReview = ConfirmCompensationReview, Recovery = new Propeton.Infrastructure.Recovery.RecoveryFiles(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(_dbPath))!) }; _monitor.RestoreRecovery(); PlcPage.DataContext = _monitor;
            _tags = new TagBrowserViewModel(catalog); TagsPage.DataContext = _tags;
            _monitor.LoginName = _me?.Username;
            _usersView = new UsersView(_users, () => _me?.Username ?? "", u => { _me = u; BuildMenu(); });
            _idle.Tick += (_, _) => IdleCheck(); _idle.Start();
            // no scroll viewer around the production page: the plant picture is a Viewbox and the left panel is a FitBox, so the page fits any window size
            TabProduction.Content = _production; Pages.SelectionChanged += (_, e) => { if (ReferenceEquals(e.OriginalSource, Pages) && TabProduction.IsSelected && (_monitor?.Snapshot ?? _last) is { } now) RenderProduction(now); }; TabCapture.Content = Pad(new CaptureAnalysisView()); TabDiagnostics.Content = Pad(new EquipmentDiagnosticsView(catalog, _store, _monitor)); TabHealth.Content = new PlantHealthView(catalog, _monitor);
            TabBasis.Content = Pad(new RecipeBasisView(_store, _settings)); _recipeView = new RecipeFormView(_store, _settings); _siloView = new SiloSelectView(_store); TabSilo.Content = Pad(_siloView);
            foreach (var d in MasterCatalog.All) _masterViews[d.Key] = new MasterDataView(_store, d);
            _settingsView = new SettingsView(_settings, _store); _settingsView.Applied += OnSettingsApplied; _settingsView.PlcTimesRead = () => _monitor is null ? Task.FromResult<(string, Dictionary<int, decimal?>?)>(("المراقبة غير جاهزة.", null)) : _monitor.ReadPlcTimesAsync(); _settingsView.PlcLimitsRead = () => _monitor is null ? Task.FromResult("المراقبة غير جاهزة.") : _monitor.ReadWeightLimitsAsync(); _settingsView.PlcBaselineSave = () => _monitor is null ? Task.FromResult("المراقبة غير جاهزة.") : _monitor.SaveBaselineAsync(); _settingsView.PlcTimesSend = c => _monitor is null ? Task.FromResult<(bool, string, IReadOnlyList<string>)>((false, "المراقبة غير جاهزة.", Array.Empty<string>())) : _monitor.SendPlcTimesAsync(c); TabSettings.Content = Pad(_settingsView);
            _backupView = new BackupView(_store, _dbPath, async why => await RunBackupAsync(why), () => _settings.Get("backup.extra_dir").Trim(),
                () => _monitor?.Order is { } o && o.Remaining + (o.Started - o.Completed) > 0 ? "توجد طلبية قيد الإنتاج." : "", Close, () => Navigate("settings:" + SettingsCatalog.Categories.First(c => c.Contains("النسخ"))))
                { MayRestore = () => !_settings.GetBool("safety.restore_requires_control") || RequireControl() };
            _appearance = new AppearanceView(); _notifView = new NotificationsView(_store) { Actor = () => SignedInUser }; _notifView.Changed += UpdateBell; TabNotifications.Content = Pad(_notifView);
            _popups = new NotificationPopupManager(this, () => Navigate("notifications")); Closed += (_, _) => _popups.Dispose(); InitFeatures();
            _production.RecipeSource = () => _store.GetRecipeForms(); _production.StartPreview = (st, rc) => { var ev = EvalStartForm(st, rc); return (ev.Summary, ev.Error); }; _production.StartFormChanged += st => StartFormStore.Save(StartFormPath, st); _production.StartFormSubmitted += (st, rc) => _ = StartFromFormAsync(st, rc); _production.LoadStartForm(StartFormStore.Load(StartFormPath)); _production.PauseRequested += () => _ = PauseOrResumeAsync(); _production.CutRequested += row => _ = CutMaterialAsync(row); _production.RecoverRequested += ShowRecovery; _production.FullResetRequested += () => _ = FullResetAsync(); _production.DischargeRequested += () => _ = _monitor?.ApproveDischargeAsync(); _production.ResetRequested += () => _ = RunCommandAsync("RESET_NEXT_REQUEST");
            _pages["production"] = TabProduction; _pages["recipes"] = TabRecipes; _pages["batches"] = TabBatches; _pages["plc"] = TabPlc; _pages["tags"] = TabTags;
            _pages["diagnostics"] = TabDiagnostics; _pages["health"] = TabHealth; _pages["basis"] = TabBasis; _pages["capture"] = TabCapture; _pages["silo"] = TabSilo; _pages["settings"] = TabSettings; _pages["notifications"] = TabNotifications; _pages["placeholder"] = TabPlaceholder;
            BuildMenu(); ApplyDisplaySettings(); RefreshGrids();
            if (_settings.GetBool("startup.show_connection_screen") && string.IsNullOrEmpty(DevHooks.SnapshotPng)) OpenConnectionSetup();
            NavigateFirstAllowed();
            _monitor.ConnectRequested += () => _ = ConnectWithProgressAsync();
            _monitor.OverweightRaised += st => Dispatcher.BeginInvoke(() => ShowOverweight(st));
            _monitor.AggExcessRaised += x => Dispatcher.BeginInvoke(() => ShowAggExcess(x));
            _monitor.OperatorAlarmsChanged += () => Dispatcher.BeginInvoke(SyncAlarms);
            _monitor.Recovered += text => Dispatcher.BeginInvoke(() => PublishOperational(new DesiredAlarm($"RECOVERY_{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}", Severity.Warning, "مصالحة تلقائية مع الـPLC", text)));
            _monitor.CementStalled += st => Dispatcher.BeginInvoke(() => ShowCementStall(st));
            _monitor.WeightsRefreshed += () => { NoteWeights(); var p = _monitor.Snapshot; if (p is null) return; _last = p; RenderProduction(p); _production.SetCuttable(_monitor.CuttableRows().Keys.ToList()); };
            _monitor.MaterialCutSettled += (ok, detail) => Dispatcher.BeginInvoke(() => PublishOperational(new DesiredAlarm($"CUT_DONE_{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}", ok ? Severity.Info : Severity.Critical, "إغلاق مادة من البرنامج", detail), playSound: !ok));
            _siloView.SwitchRequested += () => SiloWindow().Show("تحويل سحب الإسمنت", _siloInUse);
            _monitor.PhaseChanged += UpdateLinkBadge;
            _reports = new ReportsView(_store, _settings) { PendingRecords = () => _monitor?.Recovery?.Unsaved.Count ?? 0 }; _cementStock = new CementStockView(_store, _settings) { Sensors = () => _monitor?.SiloSensors }; _cementBuy = new CementPurchasesView(_store, _settings);
            _monitor.BatchRecorded += rec => { var run = _monitor.LastRun; Dispatcher.BeginInvoke(() => OnBatchRecorded(rec, run)); };
            if (string.IsNullOrEmpty(DevHooks.SnapshotPng)) Loaded += async (_, _) => { if (_monitor?.Phase != LinkPhase.Connected) await ConnectWithProgressAsync(); }; else _monitor.Connect();
            _timer.Interval = TimeSpan.FromMilliseconds(Math.Max(100, _settings.GetInt("plc.poll_ms"))); SyncAlarms(); _timer.Tick += async (_, _) => await TickSafe(); _timer.Start(); _fast.Tick += async (_, _) => await FastTickSafe(); _fast.Start(); StartFreezeLog();
            var snap = DevHooks.SnapshotPng;
            if (!string.IsNullOrEmpty(snap)) ScheduleSnapshot(snap);
        }
        catch (Exception ex)
        {
            ApplicationFailureLog.Write("INITIALIZATION", ex); EnterSafeFailure(ex);
            MessageBox.Show("تعذر تهيئة النظام:\n" + ex.Message + "\n\nسُجّلت التفاصيل في ملف الأعطال.", "خطأ تهيئة", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
    /// <summary>Dev/verification aid: PROPETON_SNAPSHOT_PNG=path renders the main window to a PNG and exits.</summary>
    private void ScheduleSnapshot(string path)
    {
        var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) }; int n = 0;
        t.Tick += (_, _) =>
        {
            n++;
            var pageEnv = DevHooks.SnapshotPage;
            if (!string.IsNullOrEmpty(pageEnv))
            {
                if (n == 1)
                {
                    if (Environment.GetEnvironmentVariable("PROPETON_DB") != null && _store.GetRecipeForms().Count == 0) _store.SaveRecipeForm(new RecipeForm(0, 1, "100", "100", new decimal[] { 755, 320, 470, 350 }, new decimal[] { 110, 0, 0, 0 }, 215, 0, 0));
                    Navigate(pageEnv);
                }
                if (n == 3) n = 41;
            }
            
            if (n == 42)
            {
                t.Stop(); var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap((int)ActualWidth, (int)ActualHeight, 96, 96, PixelFormats.Pbgra32); rtb.Render(this);
                var enc = new System.Windows.Media.Imaging.PngBitmapEncoder(); enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtb));
                using (var f = System.IO.File.Create(path)) enc.Save(f);
                Close();
            }
        };
        t.Start();
    }
    private void OpenConnectionSetup()
    {
        var w = new ConnectionSetupWindow(_settings, _monitor) { Owner = IsVisible ? this : null }; w.ShowDialog(); ApplyDisplaySettings(); SyncAlarms();
    }
    private Border Pad(UIElement e) => _paddedViews.Wrap(e);

    internal void EnterSafeFailure(Exception exception)
    {
        _timer.Stop();
        try { _monitor?.Disconnect(keepRun: true); } catch { }
        AlertText.Text = "⛔ توقف المسح والتحكم بسبب خطأ في الواجهة. استخدم لوحة الـPLC الفيزيائية حتى إعادة تشغيل البرنامج.";
        AlertBar.Background = Ui.Bg(new SolidColorBrush(Color.FromRgb(0x7A, 0x1F, 0x1F)));
        AlertBar.Visibility = Visibility.Visible;
        PlcStatusText.Text = "PLC: قناة البرنامج متوقفة احتياطياً";
        if (_popups is not null && _settings is not null)
            PublishOperational(new DesiredAlarm($"APPLICATION_FAILURE_{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}", Severity.Critical,
                "توقفت قناة المراقبة في البرنامج", "انتقل النظام إلى الوضع الآمن وأوقف أوامر التحكم. استخدم لوحة PLC الفيزيائية وأعد تشغيل البرنامج بعد مراجعة سجل الأعطال."));
    }

    // ---------- menu (structure copied from the legacy program photos) ----------
    private bool Visible(MenuEntry? it) => it is null || (it.Page != null ? PageCatalog.Allowed(_me, it.Page) : _me?.IsAdmin == true);
    private void BuildMenu()
    {
        MainMenu.Items.Clear();
        foreach (var g in LegacyMenu.Groups)
        {
            var items = new List<MenuEntry?>();
            foreach (var it in g.Items) { if (!Visible(it)) continue; if (it is null && (items.Count == 0 || items[^1] is null)) continue; items.Add(it); }
            while (items.Count > 0 && items[^1] is null) items.RemoveAt(items.Count - 1);
            if (items.Count == 0) continue;
            var top = new MenuItem { Icon = MenuIcon(g.Number), Header = $"{g.Number}. {g.Title}" };
            foreach (var it in items)
            {
                if (it == null) { top.Items.Add(new Separator()); continue; }
                var mi = new MenuItem { Header = it.Title, ToolTip = it.Page == null ? "موجودة في البرنامج القديم — لم تُبنَ بعد" : null, Opacity = it.Page == null ? 0.65 : 1 };
                var entry = it; var group = g; mi.Click += (_, _) => Open(group, entry);
                top.Items.Add(mi);
            }
            MainMenu.Items.Add(top);
        }
        var tools = new MenuItem { Icon = MenuIcon(8), Header = "8. أدوات" };
        foreach (var (t, p) in LegacyMenu.Extras) { if (!PageCatalog.Allowed(_me, p)) continue; var page = p; var mi = new MenuItem { Header = t }; mi.Click += (_, _) => Navigate(page); tools.Items.Add(mi); }
        if (tools.Items.Count > 0) MainMenu.Items.Add(tools);
        var um = new MenuItem { Icon = MenuIcon(9), Header = "👤 " + (_me?.Shown ?? "") + (_me?.IsAdmin == true ? " (مدير)" : "") };
        var cp = new MenuItem { Header = "تغيير كلمة المرور" }; cp.Click += (_, _) => ChangeOwnPassword();
        var sw = new MenuItem { Header = "قفل / تبديل المستخدم" }; sw.Click += (_, _) => Relogin(null, "تبديل المستخدم — أدخل بيانات الدخول.");
        um.Items.Add(cp); um.Items.Add(sw); MainMenu.Items.Add(um);
    }
    private bool SignIn(bool first, string? prefill, string? note)
    {
#if DEBUG
        if (Environment.GetEnvironmentVariable("PROPETON_DEV_LOGIN") is { Length: > 0 } dl && dl.IndexOf(':') > 0) { if (_users.Count == 0) _users.Create(dl[..dl.IndexOf(':')], "", dl[(dl.IndexOf(':') + 1)..], true, true, Array.Empty<string>(), "dev"); var (du, _) = _users.Authenticate(dl[..dl.IndexOf(':')], dl[(dl.IndexOf(':') + 1)..]); if (du != null) { _me = du; if (_monitor != null) _monitor.LoginName = _me.Username; return true; } }
#endif
        var w = new LoginWindow(_users, first, prefill, note); if (IsVisible) w.Owner = this;
        if (w.ShowDialog() != true || w.User is null) return false;
        _me = w.User; if (_monitor != null) _monitor.LoginName = _me.Username; _lastInput = DateTime.Now; return true;
    }
    private void Relogin(string? prefill, string note)
    {
        if (_locked) return; _locked = true;
        _recipeWin?.Close();   // a signed-out user must not keep an editable window open
        try
        {
            if (_me != null) _users.Logout(_me.Username);
            if (!SignIn(false, prefill, note)) { _locked = false; Close(); return; }
            BuildMenu(); NavigateFirstAllowed();
        }
        finally { _locked = false; }
    }
    private void IdleCheck()
    {
        int m = _settings.GetInt("security.session_timeout_min");
        if (m > 0 && !_locked && _me != null && DateTime.Now - _lastInput > TimeSpan.FromMinutes(m)) Relogin(_me.Username, "انتهت الجلسة لعدم النشاط. أدخل كلمة المرور للمتابعة — المراقبة والإنتاج يعملان دون توقف.");
    }
    private void ChangeOwnPassword()
    {
        if (_me is null) return; var w = new PasswordPromptWindow("تغيير كلمة المرور", true) { Owner = this }; if (w.ShowDialog() != true) return;
        var err = _users.ChangeOwnPassword(_me.Username, w.Old, w.Password);
        MessageBox.Show(err ?? "تم تغيير كلمة المرور", "كلمة المرور", MessageBoxButton.OK, err is null ? MessageBoxImage.Information : MessageBoxImage.Warning);
    }
    private void NavigateFirstAllowed()
    {
        foreach (var k in new[] { "production" }.Concat(PageCatalog.All().Select(x => x.Key))) if (PageCatalog.Allowed(_me, k)) { Navigate(k); return; }
        if (_me?.IsAdmin == true) Navigate(PageCatalog.UsersPage);
    }
    private bool ConfirmCompensationReview(CompensationOp op)
    {
        if (_settings.GetBool("safety.require_control_actions") && !RequireControl()) return false;
        return MessageBox.Show(this, $"تعويض {op.RequestedKg:0.#} كغ من المادة {op.Material} (الخلطة {op.BatchNo}) لم تُعرف نتيجته ولن يُعاد إرساله.\n\nهل فحصت وزن المادة وقررت المتابعة؟",
            "مراجعة تعويض غير مؤكد", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;
    }
    private bool RequireControl()
    {
        if (_me is { IsAdmin: true } or { CanControl: true }) return true;
        _users.LogDenied(_me?.Username ?? "?", "CONTROL");
        MessageBox.Show("ليست لديك صلاحية التحكم بالمعدات (بدء الإنتاج وأوامر الـPLC). راجع المدير.", "صلاحية", MessageBoxButton.OK, MessageBoxImage.Warning);
        return false;
    }
    private void Open(MenuGroup g, MenuEntry e)
    {
        if (e.Page == null) { ShowPlaceholder(g, e); return; }
        Navigate(e.Page);
    }
    private void Navigate(string page)
    {
        if (page == "exit") { Close(); return; }
        if (!PageCatalog.Allowed(_me, page)) { _users.LogDenied(_me?.Username ?? "?", page); MessageBox.Show("ليست لديك صلاحية فتح هذه الصفحة.", "صلاحية", MessageBoxButton.OK, MessageBoxImage.Warning); return; }
        if (page == "connection") { OpenConnectionSetup(); return; }
        if (page == "recipeform") { OpenRecipeWindow(); return; }
        if (page == "about") { MessageBox.Show("Propeton Next\n.NET 10 / WPF / SQLite\nاتصال حي بالـPLC عبر Host Link؛ أوامر السجل المسمّاة فقط.\nقاعدة البيانات: " + _store.FilePath, "عن البرنامج"); return; }
        string? cat = null; int c = page.IndexOf(':'); if (c > 0) { cat = page[(c + 1)..]; page = page[..c]; }
        if (page == "cement.stock") { _cementStock.Reload(); TabMaster.Content = Pad(_cementStock); Pages.SelectedItem = TabMaster; return; }
        if (page == "cement.purchases") { _cementBuy.Reload(); TabMaster.Content = Pad(_cementBuy); Pages.SelectedItem = TabMaster; return; }
        if (page.StartsWith("report.", StringComparison.Ordinal)) { _reports.Show(page[7..]); TabMaster.Content = Pad(_reports); Pages.SelectedItem = TabMaster; return; }
        if (page.StartsWith("master.", StringComparison.Ordinal)) { var mv = _masterViews[page[7..]]; mv.Reload(); TabMaster.Content = Pad(mv); Pages.SelectedItem = TabMaster; return; }
        if (page == PageCatalog.UsersPage) { _usersView.Reload(); TabMaster.Content = Pad(_usersView); Pages.SelectedItem = TabMaster; return; }
        if (page == "maintenance") { _maintView!.Reload(); if (cat != null && int.TryParse(cat, out var mt)) _maintView.ShowTab(mt); TabMaster.Content = Pad(_maintView); Pages.SelectedItem = TabMaster; return; }
        if (page == "api") { _apiView!.Reload(); TabMaster.Content = Pad(_apiView); Pages.SelectedItem = TabMaster; return; }
        if (page == "appearance") { TabMaster.Content = Pad(_appearance); Pages.SelectedItem = TabMaster; return; }
        if (page == "backup") { _backupView.Reload(); TabMaster.Content = Pad(_backupView); Pages.SelectedItem = TabMaster; return; }
        if (!_pages.TryGetValue(page, out var tab)) return;
        Pages.SelectedItem = tab;
        if (page == "settings" && cat != null) _settingsView.ShowCategory(cat);
        if (page is "recipes" or "batches") RefreshGrids();
        if (page == "notifications") _notifView.Reload();
        if (page == "silo") _siloView.Refresh();
    }
    private Window? _recipeWin;
    /// <summary>The recipe form opens in its own full-screen window. Not modal: the production controls stay reachable (close the window).</summary>
    private void OpenRecipeWindow()
    {
        _recipeView.Reload();
        if (_recipeWin is not null) { _recipeWin.WindowState = WindowState.Maximized; _recipeWin.Activate(); return; }
        var w = new Window { Title = "الخلطة", Owner = this, Content = _recipeView, WindowState = WindowState.Maximized, WindowStartupLocation = WindowStartupLocation.CenterOwner, FlowDirection = FlowDirection.RightToLeft, ShowInTaskbar = false };
        w.SetResourceReference(BackgroundProperty, "PageBg"); w.SetResourceReference(ForegroundProperty, "FgMain");
        NumberSubstitution.SetSubstitution(w, NumberSubstitutionMethod.European);
        // typing here counts as activity, otherwise the session would time out while a recipe is being entered
        w.PreviewKeyDown += (_, e) => { _lastInput = DateTime.Now; if (e.Key == System.Windows.Input.Key.Escape) w.Close(); };
        w.PreviewMouseDown += (_, _) => _lastInput = DateTime.Now; w.PreviewMouseMove += (_, _) => _lastInput = DateTime.Now;
        w.Closed += (_, _) => { w.Content = null; _recipeWin = null; };
        _recipeWin = w; w.Show();
    }
    private void ShowPlaceholder(MenuGroup g, MenuEntry e)
    {
        var p = new StackPanel { Margin = new Thickness(30) };
        p.Children.Add(new TextBlock { Text = e.Title, FontSize = 28, FontWeight = FontWeights.Bold });
        p.Children.Add(new TextBlock { Text = $"القائمة القديمة: {g.Number}. {g.Title} › {e.Title}", Foreground = Ui.Tok("FgMuted"), Margin = new Thickness(0, 6, 0, 16) });
        p.Children.Add(new TextBlock { Text = "هذه الشاشة موجودة في برنامج XP القديم وسيُبنى معادلها لاحقاً. لم نخمّن وظيفتها أو حقولها لأننا لا نملك لقطة لها بعد — أرسل صورتها لمطابقتها بالضبط.", TextWrapping = TextWrapping.Wrap, FontSize = 16 });
        if (e.LegacyNote != "") p.Children.Add(new TextBlock { Text = e.LegacyNote, Foreground = Ui.F(new SolidColorBrush(Color.FromRgb(154, 91, 0))), Margin = new Thickness(0, 12, 0, 0), TextWrapping = TextWrapping.Wrap });
        TabPlaceholder.Content = p; Pages.SelectedItem = TabPlaceholder;
    }

    // ---------- settings-driven display / alarms ----------
    private void OnSettingsApplied() { ApplyDisplaySettings(); _featureAt = DateTime.MinValue; _api?.Apply(); SyncAlarms(); }
    private bool _connecting;
    private async Task ConnectWithProgressAsync()
    {
        if (_monitor is null || _connecting) return; _connecting = true;
        try { await ConnectionProgressWindow.RunAsync(this, _monitor); } finally { _connecting = false; UpdateLinkBadge(); }
    }
    private void UpdateLinkBadge()
    {
        var ph = _monitor?.Phase ?? ViewModels.LinkPhase.Disconnected;
        (string t, string bg, string fg) = ph switch
        {
            ViewModels.LinkPhase.Connected => ("✔ متصل بالـPLC", "#CFEFD9", "#0F5132"),
            ViewModels.LinkPhase.Connecting => ("⌛ جارٍ الاتصال …", "#FFF1C2", "#7A5B00"),
            ViewModels.LinkPhase.Failed => ("✘ PLC لا يردّ", "#F8D4D4", "#7A1F1F"),
            _ => ("غير متصل", "#E3E8EE", "#445"),
        };
        SimBadge.Visibility = Visibility.Visible; LiveBadgeText.Text = t;
        SimBadge.Background = Ui.Bg((Brush)new BrushConverter().ConvertFromString(bg)!); LiveBadgeText.Foreground = Ui.F((Brush)new BrushConverter().ConvertFromString(fg)!);
    }

    private void ApplyDisplaySettings()
    {
        double sc = (double)_settings.GetDecimal("ui.font_scale"); Root.LayoutTransform = new ScaleTransform(sc, sc);
        ClockText.Visibility = _settings.GetBool("ui.show_clock") ? Visibility.Visible : Visibility.Collapsed;
        UpdateLinkBadge();
        string company = _settings.Get("general.company"); PlantTitle.Text = _settings.Get("general.plant_name") + (company == "" ? "" : " — " + company);
        PortText.Text = _monitor?.ConnectionText ?? "—";
        DbText.Text = _store.FilePath + "  v" + _store.SchemaVersion().ToString(CultureInfo.InvariantCulture);
    }
    private ProductionConfig BuildConfig()
    {
        var r = _activeRecipe;
        var tot = r?.AggregatesKg.Sum() ?? 0m;
        var split = r is null || tot == 0 ? new decimal[4] : r.AggregatesKg.Select(x => x * 100m / tot).ToArray();
        var selected = _store.GetSiloSlots().Where(s => s.Selected).Select(s => s.Silo).ToHashSet();
        // "لكل وحدة" column is kg per 1 m³: recipe values are per full batch when the basis is PerBatch.
        decimal k = _monitor?.Basis == RecipeBasis.PerBatch && _monitor.MaxBatchM3 > 0 ? 1m / _monitor.MaxBatchM3 : 1m;
        return new ProductionConfig(1m, tot * k, (r?.CementKg.Sum() ?? 0m) * k, (r?.WaterKg ?? 0m) * k, (r?.AdditiveKg ?? 0m) * k * 1000m, split, _settings.GetInt("weighing.decimals"),
            selected, _settings.GetInt("silo.count"), "", _settings.Get("general.plant_name"));
    }
    private void OnBatchRecorded(ConsumptionRecord record, RunSummary run)
    {
        new BatchSummaryWindow(record, _settings.Get("general.plant_name"), run.IsPartial ? run.Describe() : null) { Owner = this }.Show();
        if (_settings.GetBool("backup.after_batch")) _ = RunBackupAsync("batch");
        if (run.IsPartial)
        {   // not a success: no chime, no completion banner
            AlertText.Text = "⚠ " + run.Describe();
            AlertBar.Background = Ui.Bg(new SolidColorBrush(Color.FromRgb(0x9A, 0x5B, 0x00))); AlertBar.Visibility = Visibility.Visible; _alertUntil = DateTime.Now.AddSeconds(30);
            PublishOperational(new DesiredAlarm($"BATCH_PARTIAL_{record.LiveBatchId}_{record.BatchNo}", Severity.Warning, "سجلات خلطات لم تُحفظ", run.Describe()));
            return;
        }
        if (!_completionSignals.TryAccept(record)) return;
        string what = _monitor is { LastRunCycles: > 1 } rm ? $"اكتملت {run.Saved.Count} خلطات ({RunSummary.Numbers(run.Saved)})" : $"اكتملت الصبّة {record.BatchNo}";
        _production.ShowCompletion(record, what);
        AlertText.Text = $"✓ {what} وحُفظت نتائجها بنجاح.";
        AlertBar.Background = Ui.Bg(new SolidColorBrush(Color.FromRgb(0x18, 0x65, 0x3A))); AlertBar.Visibility = Visibility.Visible; _alertUntil = DateTime.Now.AddSeconds(15);
        if (_settings.GetBool("production.completion_chime")) CompletionChime.Play();
        PublishOperational(new DesiredAlarm($"BATCH_COMPLETE_{record.LiveBatchId}_{record.BatchNo}", Severity.Info,
            "اكتملت الصبّة بنجاح", $"{what}: حُفظت الأوزان الفعلية وسجل الاستهلاك."), playSound: false);
    }
    private string InfoText() => _last == null ? "—" : $"المرحلة: {_last.Phase}\nالتقدم: {_last.ProgressPercent:0}%\nركام: {_last.AggregateKg} كغ\nإسمنت: {_last.CementKg} كغ\nماء: {_last.WaterKg} كغ\nالمصدر: PLC حي.";
    private Task<bool> AuthorizeAsync()
    {
        var sha = _settings.Get("plc.live_program_sha"); if (sha.Length == 0) sha = "";
        var w = new EngineerAuthorizationWindow(sha) { Owner = this };
        if (w.ShowDialog() != true) return Task.FromResult(false);
        try { _monitor!.Authorize(w.Engineer, w.Sha, w.Reference); return Task.FromResult(true); }
        catch (Exception ex) { MessageBox.Show(ex.Message, "تعذر تسجيل الاعتماد", MessageBoxButton.OK, MessageBoxImage.Warning); return Task.FromResult(false); }
    }
    private ConsumptionRecord? _recoveryOffered; private bool _recoveryOpen;
    private void ShowRecovery()
    {
        if (_recoveryOpen || _monitor?.PendingRecovery is not { } rec) return;
        var plan = BatchRecovery.Plan(rec, out var err);
        if (plan is null) { MessageBox.Show(err ?? "لا يمكن حساب المتبقي.", "إكمال الخلطة", MessageBoxButton.OK, MessageBoxImage.Information); return; }
        _recoveryOpen = true;
        try { new RecoveryWindow(_monitor, plan) { Owner = this }.ShowDialog(); }
        finally { _recoveryOpen = false; }
    }
    private OverweightAlarmWindow? _alarmWin;
    private Views.SiloSwitchWindow? _siloWin; private int _siloInUse;
    private Views.SiloSwitchWindow SiloWindow()
    {
        if (_siloWin is { IsLoaded: true }) return _siloWin;
        _siloWin = new Views.SiloSwitchWindow(async silo => { if (_settings.GetBool("safety.require_control_actions") && !RequireControl()) return (false, "ليست لديك صلاحية التحكم؛ لم يُغيَّر شيء."); var r = await _monitor!.SwitchCementSiloAsync(silo); if (r.Ok) { _siloInUse = silo; _siloView.Refresh(); } return r; }) { Owner = this };
        return _siloWin;
    }

    private void ShowCementStall(CementStall st)
    {
        _siloInUse = st.Silo;
        string head = $"سايلو {st.Silo} فرغ أو حدثت مشكلة بتوزين الإسمنت";
        _store.RecordNotificationEvent(new DesiredAlarm($"CEMENT_STALL_{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}", Severity.Critical, head, $"حلزون السايلو يعمل منذ {st.Seconds} ثانية ووزن الميزان ثابت عند {st.ScaleKg:0} كغ."));
        System.Media.SystemSounds.Exclamation.Play();
        SiloWindow().Show(head, st.Silo);
        SyncAlarms();
    }

    private string SignedInUser => _monitor?.LoginName ?? Environment.UserName;
    // Overweight alarms stay active until somebody acknowledges them (also after the batch ends or the window is closed).
    private readonly Dictionary<string, DesiredAlarm> _openOver = new();
    private OverLevel _overShown; private DateTime _overClosedAt;
    private void RaiseOverweight(OverStatus st)
    {
        var severity = st.Level == OverLevel.Alarm ? Severity.Critical : Severity.Warning;
        var code = $"OVERWEIGHT_{st.Level}_{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}";
        _openOver[code] = new DesiredAlarm(code, severity,
            (st.Level == OverLevel.Alarm ? "زيادة وزن خطرة: " : "نزل أكثر من المطلوب: ") + string.Join("، ", st.Items.Select(i => i.Name)),
            string.Join("، ", st.Items.Select(i => $"{i.Name}: +{i.Over:0.##} كغ")));
        _overShown = st.Level; SyncAlarms();
    }
    private void ShowOverweight(OverStatus st)
    {
        bool siren = _settings.GetBool("safety.siren");
        if (_alarmWin is { IsLoaded: true }) { if (st.Level > _overShown) RaiseOverweight(st); _alarmWin.Update(st, siren && st.Level == OverLevel.Alarm); return; }
        RaiseOverweight(st);
        System.Media.SystemSounds.Exclamation.Play();
        var win = new OverweightAlarmWindow(_monitor!, st, siren && st.Level == OverLevel.Alarm) { Owner = this };
        win.Closed += (_, _) =>
        {
            _alarmWin = null; _overClosedAt = DateTime.UtcNow;
            if (!win.Acknowledged) return;   // closed with X: the alarm stays open and comes back
            foreach (var code in _openOver.Keys.ToList()) _store.AcknowledgeNotification(code, SignedInUser);
            _openOver.Clear(); SyncAlarms();
        };
        _alarmWin = win; win.Show();
    }
    private Window? _excessWin;
    /// <summary>Material fell into the aggregate scale after the weighing. Not modal: the plant and the screen go on while the operator answers.</summary>
    private void ShowAggExcess(ViewModels.AggExcessInfo x)
    {
        var text = (x.Uncounted ? $"ميزان الحصى زاد {x.Kg:0} كغ بعد انتهاء الوزن." : $"مجموع الحصويات في الميزان تخطّى المطلوب بـ {x.Kg:0} كغ.")
            + "\nافحص بوابة الركام العالقة (حجر عالق؟) الآن.";
        PublishOperational(new DesiredAlarm($"AGG_EXCESS_{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}", Severity.Critical, "زيادة في ميزان الحصى", text));
        System.Media.SystemSounds.Exclamation.Play();
        _excessWin?.Close();
        var panel = new StackPanel { Margin = new Thickness(20) };
        var win = new Window { Title = "زيادة في ميزان الحصى", Content = panel, Owner = this, Topmost = true, SizeToContent = SizeToContent.WidthAndHeight,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, FlowDirection = FlowDirection.RightToLeft, ResizeMode = ResizeMode.NoResize };
        var message = new TextBlock { Text = text + (x.CanCompensate ? (x.Holding ? "\n\nأُرسل طلب الانتظار؛ المجبل ينتظر قرارك." : "") + "\n\nأي مادة تسرّبت؟ ستنقص من الخلطة التالية." + (x.Holding ? "" : " أوقف المجبل (زر المسافة) قبل الاختيار.") 
                : (x.Holding ? "\n\nأُرسل طلب الانتظار؛ المجبل ينتظر قرارك." : "") + (x.Uncounted ? "\n\nلا توجد خلطة تالية لتعويضها. سُجّلت الزيادة في التقرير."
                    : "\n\nما يحسبه الـPLC من هذه الزيادة يعوّضه تلقائياً. وإن نزل شيء بعد انتهاء الوزن سيظهر سؤال التعويض.")),
            FontSize = 18, MaxWidth = 520, TextWrapping = TextWrapping.Wrap };
        panel.Children.Add(message);
        var shown = x.Kg.ToString("0", CultureInfo.InvariantCulture);
        var quantity = new TextBox { Text = shown, FontSize = 22, Width = 120, TextAlignment = TextAlignment.Center, FlowDirection = FlowDirection.LeftToRight, Margin = new Thickness(8, 0, 8, 0) };
        if (x.CanCompensate)
        {
            var line = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 14, 0, 0) };
            line.Children.Add(new TextBlock { Text = "الكمية المراد إنقاصها:", FontSize = 18, VerticalAlignment = VerticalAlignment.Center });
            line.Children.Add(quantity);
            line.Children.Add(new TextBlock { Text = "كغ (ثم اضغط اسم المادة)", FontSize = 18, VerticalAlignment = VerticalAlignment.Center });
            panel.Children.Add(line);
        }
        var buttons = new WrapPanel { Margin = new Thickness(0, 16, 0, 0) };
        bool deciding = false;   // one decision at a time
        var close = new Button { FontSize = 18, MinWidth = 100, Margin = new Thickness(4), Padding = new Thickness(12, 6, 12, 6) };   // not IsCancel: Escape must not continue the mixer
        if (x.CanCompensate)
            foreach (var (number, name) in x.Materials)
            {
                var b = new Button { Content = name, FontSize = 18, MinWidth = 100, Margin = new Thickness(4), Padding = new Thickness(12, 6, 12, 6) };
                b.Click += async (_, _) =>
                {
                    var typed = new string(quantity.Text.Trim().Select(c => c is >= '٠' and <= '٩' ? (char)('0' + (c - '٠')) : c is ',' or '٫' ? '.' : c).ToArray());
                    // exactly the number on the screen, even if the scale has read more since
                    if (!decimal.TryParse(typed, NumberStyles.Number, CultureInfo.InvariantCulture, out var kg)) { message.Text = "اكتب الكمية رقماً. لم يُرسل شيء."; return; }
                    if (deciding) return;
                    Deciding(true);
                    try
                    {
                        var (ok, detail) = await _monitor!.CompensateAggAsync(number, kg, x.Id);
                        message.Text = detail;
                        // only a confirmed write continues by itself; an unknown one leaves the mixer waiting for the operator
                        if (ok && x.Holding) message.Text = detail + "\n\n" + await _monitor.ContinueAfterExcessAsync();
                    }
                    finally { Deciding(false); }
                };
                buttons.Children.Add(b);
            }
        close.Content = x.Holding ? (x.CanCompensate ? "أكمل بدون تعويض" : "أكمل") : x.CanCompensate ? "لا تعوّض" : "حسناً";
        // Only this button or a material continues a held mixer; closing with X leaves it waiting (space bar or «متابعة» resume it).
        close.Click += async (_, _) =>
        {
            if (deciding) return;
            if (!x.Holding) { win.Close(); return; }
            Deciding(true);
            try
            {
                var result = await _monitor!.ContinueAfterExcessAsync();
                if (_monitor.IsHeld) message.Text = result; else win.Close();
            }
            finally { Deciding(false); }
        };
        void Deciding(bool on)
        {
            deciding = on;
            bool sent = _monitor?.ExcessCompensationSent == true;
            close.IsEnabled = !on; buttons.IsEnabled = !on && !sent; quantity.IsEnabled = !on && !sent;
            if (sent && x.Holding) close.Content = "راجعتُ — أكمل";
        }
        if (x.Holding) _ = WarnIfNotHeldAsync();
        async Task WarnIfNotHeldAsync()
        {
            await _monitor!.ExcessHold;
            if (!_monitor.IsHeld) message.Text = "⚠ لم يتأكد إيقاف المجبل — راقبه واستعمل زر الإيقاف.\n\n" + message.Text;
        }
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 16, 0, 0) };
        buttons.Margin = new Thickness(0); row.Children.Add(buttons); row.Children.Add(close);
        panel.Children.Add(row);
        win.Closed += (_, _) => { if (ReferenceEquals(_excessWin, win)) _excessWin = null; };
        _excessWin = win; win.Show();
    }
    private void ReopenUnacknowledgedOverweight()
    {
        if (_alarmWin is null && _monitor?.Over is { } over && _openOver.Count > 0 && DateTime.UtcNow - _overClosedAt > TimeSpan.FromSeconds(30)) ShowOverweight(over);
    }
    private readonly Views.SpaceKeyGate _spaceGate = new();
    /// <summary>
    /// Space bar while an order runs: hold the mixer, press again to continue from where it stopped. It is swallowed during a run (also when nothing can be
    /// done), so it can never click whatever button happens to have the focus. Typing in a box keeps working.
    /// </summary>
    private void SpaceHold_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != System.Windows.Input.Key.Space || _monitor is null || !(_production.RunActive || _monitor.IsHeld)) return;
        if (System.Windows.Input.Keyboard.FocusedElement is System.Windows.Controls.Primitives.TextBoxBase or System.Windows.Controls.PasswordBox or System.Windows.Controls.ComboBox) return;
        e.Handled = true;
        if (_spaceGate.Accept(e.IsRepeat, DateTime.UtcNow) && _production.CanToggleHold) _ = SpaceToggleAsync();
    }
    private async Task SpaceToggleAsync()
    {
        if (_monitor is null) return;
        // continue without the question window, unless an overweight is still open and the operator has to see it first
        if (!_monitor.IsHeld || _monitor.Over is not null) { await PauseOrResumeAsync(); return; }
        var message = await _monitor.ResumeAsync();
        if (_monitor.IsHeld) PublishCommandFailure("لم يُستأنف", message);
    }
    private async Task CutMaterialAsync(string row)
    {
        if (_monitor is null) return;
        if (_settings.GetBool("safety.require_control_actions") && !RequireControl()) return;
        var (ok, message) = await _monitor.CutMaterialAsync(row, SignedInUser);
        _production.SetCuttable(_monitor.CuttableRows().Keys.ToList());
        if (ok) PublishOperational(new DesiredAlarm($"CUT_{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}", Severity.Warning, "أُغلقت مادة يدوياً", message), playSound: false);
        else PublishCommandFailure("لم يُغلق", message);
    }
    private async Task PauseOrResumeAsync()
    {
        if (_monitor is null) return;
        if (_monitor.IsHeld) { new ResumeChoiceWindow(_monitor) { Owner = this }.ShowDialog(); return; }
        var r = await _monitor.PauseAsync("زر إيقاف التحميل مؤقتاً");
        if (!r.Sent || r.StillOn.Count > 0)
        {
            PublishCommandFailure("تعذر الإيقاف المؤقت", r.Message);
            MessageBox.Show(r.Message, "إيقاف التحميل مؤقتاً", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
    private async Task RunCommandAsync(string id)
    {
        if (_monitor is null || !RequireControl()) return;
        var r = await _monitor.SendAsync(id);
        if (r is null || r.Outcome is not (CommandOutcome.Acknowledged or CommandOutcome.SentUnverified))
        {
            PublishCommandFailure("لم يُنفّذ أمر التشغيل", _monitor.CommandMessage);
            MessageBox.Show(_monitor.CommandMessage, "الأمر " + id, MessageBoxButton.OK, r?.Outcome == CommandOutcome.SentUnverified ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }
        RefreshGrids();
    }
    private async Task FullResetAsync()
    {
        if (_monitor is null || !RequireControl()) return;
        var ans = MessageBox.Show("سيتم تصفير الـPLC (إعادة البدء) وإلغاء الدورة/الطلبية الحالية في البرنامج.\nتأكد أن الخلاط والسير والأبواب متوقفة وآمنة.\n\nمتابعة؟",
            "إعادة البدء", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        if (ans != MessageBoxResult.Yes) return;
        if (_monitor.CanConfirmDischarged)
        {
            var out_ = MessageBox.Show("وُزنت مواد هذا التشغيل كاملة، لكن الـPLC لم يرسل إشارة «انتهت».\n\nهل نزلت كلها من الخلاط؟\n\nنعم: تُسجَّل الخلطة مكتملة.\nلا: تُسجَّل غير مكتملة.\nإلغاء: لا تُصفّر الآن.",
                "إعادة البدء", MessageBoxButton.YesNoCancel, MessageBoxImage.Question, MessageBoxResult.No);
            if (out_ == MessageBoxResult.Cancel) return;
            _monitor.ConfirmDischarged(out_ == MessageBoxResult.Yes);
        }
        var reset = await _monitor.SendAsync("FULL_RESET");
        if (reset is not null && reset.Outcome is CommandOutcome.Acknowledged or CommandOutcome.SentUnverified) _monitor.CancelOrder();
        else if (MessageBox.Show(_monitor.CommandMessage + "\n\nلم يتأكد تصفير الـPLC. هل تلغي الطلبية في البرنامج رغم ذلك؟", "إعادة البدء", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes) _monitor.CancelOrder();
        RefreshGrids();
    }
    private string StartFormPath => System.IO.Path.Combine(System.IO.Path.GetDirectoryName(_dbPath) ?? ".", "start_form.json");
    /// <summary>Validates the in-panel start form exactly like the former start dialog (silo routing, capacity split, PLC word plan). Pure: sends nothing.</summary>
    private (ProductionOrder? Order, string Summary, string? Error) EvalStartForm(StartFormState s, RecipeForm? recipe)
    {
        var vm = _monitor; if (vm is null) return (null, "", "المراقبة غير جاهزة بعد");
        if (recipe is null) return (null, "", "لا توجد خلطة محفوظة — أنشئ خلطة أولاً");
        static bool Dec(string t, out decimal v) => decimal.TryParse((t ?? "").Trim().Replace(',', '.'), NumberStyles.Number, CultureInfo.InvariantCulture, out v);
        if (!Dec(s.Qty, out var q) || q <= 0) return (null, "", "أدخل المقدار بالمتر المكعب");
        try
        {
            var selected = _store.GetSiloSlots().Where(x => x.Selected).Select(x => x.Silo).ToHashSet();
            if (CementSiloRouting.Route(recipe, selected).Error is { } siloError) return (null, "", siloError);
            var cap = vm.DefaultCapacityM3;
            var (split, err) = OrderPlanner.Split(q, cap);
            if (split is null) return (null, "", err);
            Dec(s.ExtraWater, out var ew); ew = Math.Max(0, ew);
            decimal ewBatch = MonitorViewModel.ExtraWaterPerBatch(ew, split.Count);
            var (batch, words, perr) = vm.PlanFor(recipe, split.VolumeM3, 1, null, ewBatch);
            if (words is null) return (null, "", perr);
            var order = new ProductionOrder(q, s.Customer.Trim(), s.Site.Trim(), s.Truck.Trim(), s.Driver.Trim(), s.Service1.Trim(), s.Service2.Trim(), Math.Max(0, ew), s.OrderNo.Trim(), cap);
            return (order, $"{OrderPlanner.Fmt(q)} م³ = {split.Count} خلطة × {OrderPlanner.Fmt(split.VolumeM3)} م³ — وزن الخلطة {OrderPlanner.Fmt(Math.Round(batch.TotalKg))} كغ" + (ewBatch > 0 ? $"\nماء إضافي {OrderPlanner.Fmt(ew)} لتر للطلبية = {OrderPlanner.Fmt(ewBatch)} لكل خلطة (ماء الخلطة {OrderPlanner.Fmt(batch.WaterKg)})" : ""), null);
        }
        catch (Exception ex) { return (null, "", PlcErrorTranslator.Short(ex.Message)); }
    }
    private bool _startingFromForm;
    private readonly LinkLossGrace _linkGrace = new(); private bool _linkReported;
    private async Task StartFromFormAsync(StartFormState s, RecipeForm recipe)
    {
        var monitor = _monitor;
        if (monitor is null || _startingFromForm || !RequireControl()) return;
        _startingFromForm = true;
        try
        {
            if (monitor.OrderHeld is not null && monitor.Order is { Remaining: > 0 }) { await AskHeldBatchAsync(); return; }
            var ev = EvalStartForm(s, recipe);
            if (ev.Order is null) { MessageBox.Show(ev.Error ?? "", "بدء الإنتاج", MessageBoxButton.OK, MessageBoxImage.Warning); return; }
            _activeRecipe = recipe; monitor.IdleRecipe = recipe;
            var r = await monitor.StartProductionAsync(recipe, ev.Order);
            if (r is null || r.Outcome is not (CommandOutcome.Acknowledged or CommandOutcome.SentUnverified))
            {
                PublishCommandFailure("تعذر بدء الإنتاج", monitor.CommandMessage);
                MessageBox.Show(monitor.CommandMessage, "بدء الإنتاج", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            else _production.ShowInfoTab();
            RefreshGrids();
        }
        catch (Exception ex) { PublishCommandFailure("تعذر بدء الإنتاج", PlcErrorTranslator.Short(ex.Message)); MessageBox.Show(PlcErrorTranslator.Full(ex.Message), "تعذر بدء الإنتاج", MessageBoxButton.OK, MessageBoxImage.Warning); }
        finally { _startingFromForm = false; }
    }
    private async Task AutoNextAsync() { if (_nextPrompt || _monitor is null) return; _nextPrompt = true; try { await _monitor.StartNextBatchAsync(); } finally { _nextPrompt = false; RefreshGrids(); } }
    private string? _heldShown;
    private bool ConfirmClose()
    {
        if (_monitor is not { BatchActive: true } || !_settings.GetBool("safety.confirm_close_during_batch")) return true;
        var after = _settings.GetBool("safety.resume_after_restart") ? "ستُستعاد الطلبية عند فتح البرنامج." : "وقد تُسجَّل الخلطة مرتين وتضيع الطلبية.";
        return MessageBox.Ask("هناك خلطة قيد الإنتاج. إغلاق البرنامج لا يوقف المجبل. " + after, "إغلاق أثناء الإنتاج", MessageBoxImage.Warning, "أغلق البرنامج", "ابقَ مفتوحاً") == MessageBoxResult.Yes;
    }
    private bool ConfirmRecovery()
    {
        if (_settings.GetBool("safety.require_control_actions") && !RequireControl()) return false;
        if (!_settings.GetBool("safety.confirm_recovery_physical")) return true;
        return MessageBox.Show("قبل إكمال الكميات: هل تأكدت بنفسك أن المجبل لم يُكمل هذه الخلطة وأن الخلاط والموازين لا تحوي المتبقي؟\n\nالإكمال الخاطئ يحمّل المواد مرتين.", "تأكيد فعلي", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;
    }
    private async Task AskHeldBatchAsync()
    {
        if (_monitor?.Order is not { } o || _monitor.OrderHeld is not { } why) return;
        _heldShown = why;
        var ans = MessageBox.Ask(why + "\n\nانظر إلى المجبل أولاً، ثم اختر.\n(يمكنك العودة إلى هذا السؤال بزر «بدء الإنتاج»)", "الخلطة " + (o.Started + 1) + " تنتظر قرارك", MessageBoxImage.Warning, "أعد المحاولة", "ألغِ الطلبية", "انتظر");
        if (ans == MessageBoxResult.No) CancelOrderConfirmed();
        else if (ans == MessageBoxResult.Yes) { var r = await _monitor.StartNextBatchAsync(); if (r is null || r.Outcome is not (CommandOutcome.Acknowledged or CommandOutcome.SentUnverified)) MessageBox.Show(_monitor.CommandMessage, "الخلطة التالية", MessageBoxButton.OK, MessageBoxImage.Warning); }
        RefreshGrids();
    }
    private void CancelOrderConfirmed()
    {
        if (_settings.GetBool("safety.confirm_cancel_order") && MessageBox.Show("سيُلغى ما تبقى من الطلبية. متأكد؟", "إلغاء الطلبية", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        _monitor?.CancelOrder();
    }
    private bool _nextPrompt;
    private async Task PromptNextBatchAsync()
    {
        if (_monitor?.Order is not { } o || _nextPrompt) return; _nextPrompt = true;
        try
        {
            var ans = MessageBox.Ask($"اكتملت الخلطة {o.Completed} من {o.Split.Count}. هل أبدأ الخلطة {o.Started + 1}؟\n(سيُنزَّل وزن الوصفة ثم يُرسل طلب البدء)", "الخلطة التالية", MessageBoxImage.Question, "ابدأ الخلطة", "ألغِ الطلبية", "لاحقاً");
            if (ans == MessageBoxResult.Yes) { var r = await _monitor.StartNextBatchAsync(); if (r is null || r.Outcome is not (CommandOutcome.Acknowledged or CommandOutcome.SentUnverified)) MessageBox.Show(_monitor.CommandMessage, "الخلطة التالية", MessageBoxButton.OK, MessageBoxImage.Warning); }
            else if (ans == MessageBoxResult.No) { CancelOrderConfirmed(); if (_monitor.Order is not null) _monitor.HoldNextBatch("أُجّلت الخلطة التالية."); }
            else _monitor.HoldNextBatch("أُجّلت الخلطة التالية.");
        }
        finally { _nextPrompt = false; RefreshGrids(); }
    }
    private readonly DateTime _startedUtc = DateTime.UtcNow;
    private string? _alarmsSaved; private DateTime _alarmsSavedAt, _backupAgeAt; private int? _backupAge;
    private List<DesiredAlarm> _lastPlcAlarms = new();
    private static bool IsPlantAlarm(string code) => code.StartsWith("PLC_", StringComparison.Ordinal) && code != "PLC_CONNECTION_LOST" || code.StartsWith("HEALTH_", StringComparison.Ordinal) || code == "BATCH_NOT_FINISHING";
    private void SyncAlarms()
    {
        if (_last == null) _last = new PlantSnapshot(DateTimeOffset.UtcNow, false, "LIVE", ProductionPhase.Idle, 0, 0, 0, 0, 0, 0, "");
        var split = Enumerable.Range(1, 4).Sum(i => _settings.GetDecimal("production.agg_split_" + i.ToString(CultureInfo.InvariantCulture)));
        if (DateTime.UtcNow - _backupAgeAt > TimeSpan.FromMinutes(1)) { _backupAgeAt = DateTime.UtcNow; _backupAge = BackupService.LatestAgeDays(BackupService.DefaultDir(_dbPath)); }
        bool linkLost = _linkGrace.Lost(_last.Connected, DateTimeOffset.UtcNow); if (linkLost) _linkReported = true; else if (_last.Connected) _linkReported = false;
        var ctx = new AlarmContext(_settings.Get("mixer.status") == "MIXER_OUT_OF_SERVICE_UNVERIFIED", _settings.Get("plc.reference_profile"), split,
            _backupAge, _settings.GetInt("notify.backup_age_days"), !linkLost);
        var desired = AlarmRules.Evaluate(_last, ctx).Concat(SafetyAlarmRules.From(_monitor?.IsHeld == true, _monitor?.Health)).Concat(_monitor?.PlcFaults ?? Array.Empty<DesiredAlarm>()).Concat(_monitor?.OperatorAlarms ?? Array.Empty<DesiredAlarm>()).ToList();
        if (_settings.GetBool("mixer.bypass")) desired.RemoveAll(a => a.Code == "MIXER_UNVERIFIED");
        desired.AddRange(FeatureAlarms()); desired.AddRange(_openOver.Values);
        // A lost link does not cure a fault: keep the last known PLC alarms open (marked), instead of closing and re-raising them.
        if (_last.Connected) _lastPlcAlarms = desired.Where(a => a.Severity == Severity.Critical && IsPlantAlarm(a.Code)).ToList();
        else desired.AddRange(_lastPlcAlarms.Where(a => desired.All(d => d.Code != a.Code)).Select(a => a with { Message = "(آخر حالة معروفة قبل انقطاع الاتصال) " + a.Message })); AlertSound.Volume = _settings.GetInt("sound.volume") / 100.0;
        // Link lost while an order is in progress: the plant may keep running unsupervised -> critical (siren).
        if (linkLost && _monitor?.Order is not null)
        {
            int i = desired.FindIndex(a => a.Code == "PLC_CONNECTION_LOST");
            if (i >= 0) desired[i] = new("PLC_CONNECTION_LOST", Severity.Critical, "انقطع الاتصال بالـPLC أثناء الإنتاج", "الدورة قد تستمر في الجهاز بلا مراقبة. تحقق من كابل RS-232 والمنفذ، وراقب لوحة PLC مباشرة، وأوقف الإنتاج بزر الطوارئ إن لزم.");
        }
        // Writing the same alarms every few seconds only makes the screen wait on the disk: save when something changed, or once a minute.
        var signature = string.Join("\n", desired.Select(a => a.Code + "|" + (int)a.Severity + "|" + a.Title + "|" + a.Message));
        bool save = signature != _alarmsSaved || DateTime.UtcNow - _alarmsSavedAt > TimeSpan.FromMinutes(1);
        IReadOnlyList<DesiredAlarm> fresh = Array.Empty<DesiredAlarm>();
        _popups?.CloseResolved(new[] { "PLC_CONNECTION_LOST", "BATCH_UNKNOWN" }.Where(c => desired.All(d => d.Code != c)).ToList());
        if (save) { fresh = _store.SyncAlarms(desired); _alarmsSaved = signature; _alarmsSavedAt = DateTime.UtcNow; }
        if (_settings.GetBool("notify.enabled") && Enum.TryParse<Severity>(_settings.Get("notify.popup_min_severity"), out var min))
        {
            foreach (var alarm in fresh.Where(a => a.Severity >= min && !a.Code.StartsWith("OVERWEIGHT_", StringComparison.Ordinal) && NotificationPopupPolicy.ShowsPopup(a, DateTime.UtcNow - _startedUtc)).OrderByDescending(a => a.Severity)) ShowPersistentPopup(alarm);
        }
        var critical = desired.Where(a => a.Severity == Severity.Critical).OrderBy(a => a.Code).FirstOrDefault();
        if (critical is not null)
        {
            _criticalBannerCode = critical.Code; AlertText.Text = "⛔ " + critical.Title + " — " + critical.Message;
            AlertBar.Background = Ui.Bg(new SolidColorBrush(Color.FromRgb(0x7A, 0x1F, 0x1F))); AlertBar.Visibility = Visibility.Visible; _alertUntil = DateTime.MaxValue;
        }
        else if (_criticalBannerCode is not null)
        {
            _criticalBannerCode = null; AlertBar.Visibility = Visibility.Collapsed;
        }
        if (save) UpdateBell();
    }
    private void ShowPersistentPopup(DesiredAlarm alarm)
    {
        int seconds = alarm.Severity == Severity.Info ? _settings.GetInt("notify.info_popup_seconds") : _settings.GetInt("notify.warning_popup_seconds");
        _popups.Show(alarm, canAcknowledge: true, () => { _store.AcknowledgeNotification(alarm.Code, SignedInUser); UpdateBell(); },
            _settings.GetBool("notify.sound"), _settings.GetBool("notify.critical_siren"), seconds);
    }
    private void PublishOperational(DesiredAlarm notification, bool playSound = true)
    {
        _store.RecordNotificationEvent(notification); UpdateBell();
        if (!_settings.GetBool("notify.enabled") || !Enum.TryParse<Severity>(_settings.Get("notify.popup_min_severity"), out var min) || notification.Severity < min || !NotificationPopupPolicy.ShowsPopup(notification, DateTime.UtcNow - _startedUtc)) return;
        int seconds = notification.Severity == Severity.Info ? _settings.GetInt("notify.info_popup_seconds") : _settings.GetInt("notify.warning_popup_seconds");
        _popups.Show(notification, canAcknowledge: false, () => { }, playSound && _settings.GetBool("notify.sound"),
            playSound && _settings.GetBool("notify.critical_siren"), seconds);
    }
    private void PublishCommandFailure(string title, string message) =>
        PublishOperational(new DesiredAlarm($"COMMAND_FAILED_{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}", Severity.Warning, title,
            string.IsNullOrWhiteSpace(message) ? "لم يؤكد PLC تنفيذ الأمر. تحقق من الاتصال وحالة الدورة قبل إعادة المحاولة." : message));
    private static TextBlock MenuIcon(int n)
    {
        string g = n switch { 1 => "\uE8A5", 2 => "\uE713", 3 => "\uE768", 4 => "\uE81C", 5 => "\uE9D2", 6 => "\uE716", 7 => "\uE897", 8 => "\uE90F", _ => "\uE77B" };
        var t = new TextBlock { Text = g, FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 16, VerticalAlignment = VerticalAlignment.Center }; t.SetResourceReference(TextBlock.ForegroundProperty, "AccentText"); return t;
    }
    private void Theme_Click(object sender, RoutedEventArgs e)
    {
        bool dark = ThemeManager.Current.Dark; ThemeManager.Apply(dark ? "light" : "dark", ThemeManager.AccentKey);
    }
    private void UpdateThemeButton() { ThemeBtn.Content = new TextBlock { Text = ThemeManager.Current.Dark ? "\uE706" : "\uE708", FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 18, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center }; }
    private void UpdateBell()
    {
        int n = _store.UnacknowledgedCount(); int critical = _store.UnacknowledgedCount(Severity.Critical);
        BellBtn.Content = Views.BellIcon.Build(n, critical);
        BellBtn.ToolTip = n == 0 ? "لا توجد إشعارات جديدة" : $"{n} إشعار غير مقروء" + (critical > 0 ? $" — منها {critical} حرج" : "");
        BellBtn.Foreground = critical > 0 ? Ui.Tok("Danger") : n > 0 ? Ui.Tok("Warn") : Ui.Tok("FgMain");
    }
    private void Bell_Click(object s, RoutedEventArgs e) => Navigate("notifications");

    // ---------- full backups ----------
    private BackupResult RunBackup(string reason)
    {
        var r = BackupService.CreateFull(_store, BackupService.DefaultDir(_dbPath), _settings.GetInt("backup.keep_count"), reason, _settings.Get("backup.extra_dir").Trim(), AppVersionText());
        _lastBackup = DateTime.Now;
        if (r.ExtraError is not null) FlashBackup("تعذّرت النسخة الخارجية: " + r.ExtraError, true);
        return r;
    }
    private static string AppVersionText() => System.Reflection.Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "";
    private async Task<BackupResult?> RunBackupAsync(string reason)
    {
        if (Interlocked.Exchange(ref _backupBusy, 1) == 1) return null;
        try { return await Task.Run(() => RunBackup(reason)); }
        catch (Exception ex) { ApplicationFailureLog.Write("BACKUP_" + reason.ToUpperInvariant(), ex); FlashBackup("فشلت النسخة الاحتياطية: " + ex.Message, true); return null; }
        finally { Interlocked.Exchange(ref _backupBusy, 0); }
    }
    private void FlashBackup(string text, bool error)
    {
        Dispatcher.InvokeAsync(() => { AlertText.Text = (error ? "⚠ " : "✓ ") + text; AlertBar.Background = Ui.Bg(new SolidColorBrush(error ? Color.FromRgb(0x7A, 0x1F, 0x1F) : Color.FromRgb(0x18, 0x65, 0x3A))); AlertBar.Visibility = Visibility.Visible; _alertUntil = DateTime.Now.AddSeconds(error ? 30 : 8); });
    }
    private void BackupOnExit()
    {
        try { if (_settings is not null && _settings.GetBool("backup.on_exit") && _backupBusy == 0) RunBackup("exit"); }
        catch (Exception ex) { ApplicationFailureLog.Write("BACKUP_EXIT", ex); }
    }
    private void ScheduledBackupCheck()
    {
        int h = _settings.GetInt("backup.interval_hours");
        if (h > 0 && DateTime.Now - _lastBackup >= TimeSpan.FromHours(h)) { _lastBackup = DateTime.Now; _ = RunBackupAsync("scheduled"); }
    }

    // ---------- fast weights tick (read-only) ----------
    private bool _fastBusy;
    // ---------- freeze log: says whether the screen itself stopped or the PLC stopped answering ----------
    private System.Threading.Timer? _watchdog; private int _pinging; private long _weightsAt, _busyAt; private bool _stuckLogged;
    private void StartFreezeLog() => _watchdog = new(_ =>
    {
        if (System.Threading.Interlocked.CompareExchange(ref _pinging, 1, 0) != 0) return;   // the previous ping is still waiting for the screen
        long sent = Environment.TickCount64;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            long ms = Environment.TickCount64 - sent; Propeton.Infrastructure.Diagnostics.PerfStats.Add(Propeton.Infrastructure.Diagnostics.PerfStats.UiLatency, ms);
            if (Environment.TickCount64 - _perfLoggedAt > 600_000) LogPerf();
            if (ms > 1500) Propeton.Infrastructure.Plc.SerialDiag.Log("UI_STALL", new Dictionary<string, object?> { ["ms"] = ms, ["windowActive"] = IsActive });
            if (_busy && !_stuckLogged && Environment.TickCount64 - _busyAt > 10000)
            {
                _stuckLogged = true;
                Propeton.Infrastructure.Plc.SerialDiag.Log("TICK_STUCK", new Dictionary<string, object?> { ["ms"] = Environment.TickCount64 - _busyAt, ["windowActive"] = IsActive, ["sinceWeights"] = Environment.TickCount64 - _weightsAt });
            }
            System.Threading.Interlocked.Exchange(ref _pinging, 0);
        });
    }, null, 1000, 500);

    private long _perfLoggedAt = Environment.TickCount64;
    /// <summary>One line every ten minutes: slow spells below the stall thresholds stay visible without writing at every read.</summary>
    private void LogPerf()
    {
        _perfLoggedAt = Environment.TickCount64;
        var all = Propeton.Infrastructure.Diagnostics.PerfStats.Snapshot();
        if (all.Count > 0) Propeton.Infrastructure.Plc.SerialDiag.Log("PERF_SUMMARY", all.ToDictionary(x => x.Key, x => (object?)$"n={x.Samples} avg={x.Average:0} p50={x.P50:0} p95={x.P95:0} p99={x.P99:0} max={x.Max:0}")
            .Append(new("frames", Propeton.Infrastructure.Diagnostics.PerfStats.Frames)).Append(new("timeouts", Propeton.Infrastructure.Diagnostics.PerfStats.Timeouts)).ToDictionary(x => x.Key, x => x.Value));
    }

    /// <summary>The production screen is drawn only while it can be seen; watching, alarms and saving go on regardless, and coming back
    /// to the page draws the latest state at once.</summary>
    private void RenderProduction(PlantSnapshot p)
    {
        if (!TabProduction.IsSelected) return;
        long started = Propeton.Infrastructure.Diagnostics.PerfStats.Now;
        _production.Render(p, BuildConfig(), p.Phase.ToString(), _monitor?.Table);
        Propeton.Infrastructure.Diagnostics.PerfStats.Add(Propeton.Infrastructure.Diagnostics.PerfStats.Render, Propeton.Infrastructure.Diagnostics.PerfStats.MsSince(started));
    }
    private void NoteWeights()
    {
        long now = Environment.TickCount64, gap = now - _weightsAt;
        if (_weightsAt != 0 && gap > 2500 && _monitor?.Snapshot is { Connected: true })
            Propeton.Infrastructure.Plc.SerialDiag.Log("WEIGHTS_GAP", new Dictionary<string, object?> { ["ms"] = gap, ["windowActive"] = IsActive, ["lastError"] = _monitor.LastError });
        _weightsAt = now;
    }

    private DateTime _fastFailedAt;
    private async Task FastTickSafe()
    {
        if (_fastBusy || _monitor is null) return; _fastBusy = true;
        try { if (await _monitor.FastTickAsync()) { NoteWeights(); var p = _monitor.Snapshot; _last = p; RenderProduction(p); _production.SetCuttable(_monitor.CuttableRows().Keys.ToList()); } }
        catch (Exception ex)
        {
            if (DateTime.UtcNow - _fastFailedAt > TimeSpan.FromMinutes(1)) { _fastFailedAt = DateTime.UtcNow; ApplicationFailureLog.Write("FAST_TICK", ex); PlcStatusText.Text = "تعذّرت القراءة السريعة (راجع السجل)"; }
        }
        finally { _fastBusy = false; }
    }

    // ---------- tick ----------
    private async Task TickSafe()
    {
        if (_busy) return; _busy = true; _busyAt = Environment.TickCount64; _stuckLogged = false;
        try
        {
            var previous = _last;
            if (_monitor != null) await _monitor.TickAsync();
            var p = _monitor?.Snapshot ?? _last!; _last = p; _runtime?.Tick(p.LitOutputs, p.Connected, DateTime.UtcNow);
            foreach (var notification in OperationalNotificationRules.EvaluateTransition(previous, p)) if (notification.Code != "PLC_CONNECTED" || _linkReported) PublishOperational(notification);
            RenderProduction(p); _production.SetHeld(_monitor?.IsHeld == true); _production.SetDischargeReady(_monitor?.DischargeReady == true); _production.SetStartBlock(_monitor?.StartBlockReason ?? "", _monitor?.PlcPrereqBlock is { Length: > 0 }); _production.SetRecoveryPending(_monitor?.PendingRecovery is not null); _production.SetCuttable(_monitor?.CuttableRows().Keys.ToList() ?? new List<string>());
            if (_monitor?.PendingRecovery is { } pr && !ReferenceEquals(pr, _recoveryOffered) && p.Connected) { _recoveryOffered = pr; _ = Dispatcher.BeginInvoke(ShowRecovery); }
            ClockText.Text = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            ModeText.Text = _settings.Get("plc.mode").ToUpperInvariant(); PlcStatusText.Text = "PLC: " + (p.Connected ? "متصل" : "لا يردّ / غير متصل" + (_weightsAt == 0 ? "" : $" — الأوزان المعروضة قديمة (منذ {(Environment.TickCount64 - _weightsAt) / 1000} ث)")); PortText.Text = _monitor?.ConnectionText ?? "—"; WarnText.Text = WarningLine(p.Connected ? _monitor?.StaleScales : null, _monitor?.HasUnsavedConsumption == true);
            if (++_tick % 4 == 0) SyncAlarms();
            ReopenUnacknowledgedOverweight();
            if (_tick % 40 == 0) ScheduledBackupCheck();
            if (_monitor is { NextBatchDue: true } && !_nextPrompt)
            {
                if (_settings.GetBool("production.auto_next_batch")) await AutoNextAsync();
                else _ = Dispatcher.BeginInvoke(async () => await PromptNextBatchAsync());
            }
            if (_monitor?.OrderHeld is { } held && held != _heldShown && held != "أُجّلت الخلطة التالية." && p.Connected && !_nextPrompt)
            { _heldShown = held; _ = Dispatcher.BeginInvoke(async () => await AskHeldBatchAsync()); }
            if (_monitor?.OrderHeld is null) _heldShown = null;
            UpdateLinkBadge();
            if (AlertBar.Visibility == Visibility.Visible && DateTime.Now > _alertUntil) AlertBar.Visibility = Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            ApplicationFailureLog.Write("MONITOR_TICK", ex); EnterSafeFailure(ex);
            MessageBox.Show("توقفت قناة البرنامج احتياطياً بسبب خطأ في المراقبة:\n" + ex.Message + "\nاستخدم لوحة PLC الفيزيائية حتى إعادة تشغيل البرنامج.",
                "خطأ مراقبة", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally { _busy = false; }
    }
    /// <summary>What needs the operator's eye now: weights that are not live, and batches still waiting to be stored.</summary>
    public static string WarningLine(string? staleScales, bool unsaved) => string.Join("   ", new[]
    {
        string.IsNullOrEmpty(staleScales) ? "" : "⚠ وزن قديم: " + staleScales, unsaved ? "⚠ سجلات خلطات لم تُحفظ بعد" : ""
    }.Where(x => x.Length > 0));
    private static string OrderStatusAr(string s) => s switch
    {
        "COMPLETED" => "مكتملة", "COMPLETED_PARTIAL" => "انتهت وفيها خلطة غير مكتملة", "COMPLETED_UNSAVED" => "منتجة، سجلاتها معلّقة",
        "BATCH_COMPLETED" => "قيد الإنتاج", "OPERATOR_CANCELLED" => "ألغاها المشغل", "ALL_BATCHES_STARTED" => "بدأت كل الخلطات", "PLC_START_ABORTED" => "لم يبدأ الـPLC",
        "RECIPE_PLAN_REJECTED" => "الوصفة مرفوضة", "CEMENT_COMP_FAILED" => "تعذر تعويض السمنت", "RECOVERY_RUNNING" => "إكمال خلطة متوقفة", "START_UNKNOWN_RECONCILE" => "نتيجة البدء مجهولة", _ => s
    };
    private void RefreshGrids()
    {
        RecipesGrid.ItemsSource = _store.GetRecipes(); BatchesGrid.ItemsSource = _store.GetLiveBatches().Select(b => b with { Status = OrderStatusAr(b.Status) }).ToList();
        RecipeCountRun.Text = _store.Count("recipe_forms").ToString(CultureInfo.InvariantCulture); BatchCountRun.Text = _store.Count("live_batches").ToString(CultureInfo.InvariantCulture);
    }
}
