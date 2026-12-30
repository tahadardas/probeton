using System.Collections.ObjectModel;
using System.Globalization;
using Propeton.Domain;
using Propeton.Infrastructure.Database;
using Propeton.Infrastructure.Diagnostics;
using System.IO;
using Propeton.Infrastructure.Recovery;
using Propeton.Infrastructure.Plc;

namespace Propeton.Desktop.ViewModels;

public enum LinkPhase { Disconnected, Connecting, Connected, Failed }

public sealed class SignalRow : ViewModelBase
{
    private string _value = "0";
    public SignalRow(string name, string address, string meaning) { Name = name; Address = address; Meaning = meaning; }
    public string Name { get; }
    public string Address { get; }
    public string Meaning { get; }
    public string Value { get => _value; set => Set(ref _value, value); }
}

/// <summary>
/// Live batch handshake monitor + registered commands over a REAL Host Link serial link. There is no simulator in this path:
/// when the port is not answering, values are Unverified/Stale and the state is UnknownUntilReconciled.
/// </summary>
public sealed partial class MonitorViewModel : ViewModelBase
{
    private readonly TagCatalog _catalog;
    private readonly SqlitePlantStore _store;
    private readonly SettingsService _settings;
    private readonly Func<SerialSettings, IReadOnlySet<(int Word, ushort Value)>, ISerialTransport>? _transportFactory;
    private readonly SwitchableReader _liveReader = new();
    private readonly SwitchableExecutor _executor = new();
    private readonly BatchSignalReader _reader;
    private readonly BatchStateMachine _sm = new();
    private readonly PlcCommandCoordinator _commands;
    private int _ackLooks;
    private PlcLink? _link;
    private string? _engineerName;
    private string _commandMessage = "", _connectionText = "غير متصل", _lastError = "";
    private int? _batchId, _liveBatchRowId;
    private bool _busy, _connected;
    private string _stateText = "", _qualityText = "", _requestsText = "";

    public ITagReader LiveReader => _liveReader;
    public PlcCommandCoordinator Coordinator => _commands;
    public CommandRegistry Registry { get; }
    public PlantSnapshot Snapshot { get; private set; } = new(DateTimeOffset.UtcNow, false, "LIVE", ProductionPhase.UnknownUntilReconciled, 0, 0, 0, 0, 0, 0, "غير متصل بالـPLC");
    /// <summary>Set by the window: shows the engineer-authorization dialog; returns true when the engineer accepted.</summary>
    public Func<Task<bool>>? EnsureAuthorized { get; set; }
    public OperatorIdentity Operator => new(_engineerName ?? LoginName ?? Environment.UserName, _store.IsControllerAuthorized() ? new HashSet<string> { "Operator", "Engineer" } : new HashSet<string> { "Operator" });
    /// <summary>Signed-in program user; recorded as the operator on commands and batches.</summary>
    public string? LoginName { get; set; }
    public bool IsAuthorized => _store.IsControllerAuthorized();

    public MonitorViewModel(TagCatalog catalog, SqlitePlantStore store, SettingsService settings,
        Func<SerialSettings, IReadOnlySet<(int Word, ushort Value)>, ISerialTransport>? transportFactory = null)
    {
        _catalog = catalog; _store = store; _settings = settings; _transportFactory = transportFactory;
        _reader = new BatchSignalReader(_liveReader, catalog);
        Registry = CommandRegistry.Build(catalog);
        _commands = new PlcCommandCoordinator(Registry, _executor, store, () => _held && _sm.State is BatchState.Started or BatchState.Running ? BatchState.Waiting : _sm.State,
            async ct => { var sig = await _reader.ReadAsync(ct); _sm.Observe(sig, DateTimeOffset.UtcNow); return sig; },
            // Only wait here: a whole screen read (about 40 frames) between two looks at the acknowledgement made a reset take many seconds.
            // The screen timer keeps reading meanwhile. Quick looks first, then slower ones, so a slow PLC still has about 10 s.
            async ct => await Task.Delay(_ackLooks++ < 5 ? 200 : 1500, ct),
            liveAuthorized: () => _store.IsControllerAuthorized(), liveLinkFresh: () => _connected);
        string[] meaning = { "طلب بدء (كلمة)", "انتظار (كلمة)", "إعادة ضبط (كلمة)", "بدأت الدورة", "الإنتاج بدأ فعلًا", "انتظار", "اكتملت الصبة", "نهاية الإنتاج", "طلب دفعة تالية (نبضة)" };
        for (int i = 0; i < BatchSignalReader.TagNames.Count; i++)
        {
            var n = BatchSignalReader.TagNames[i];
            Signals.Add(new SignalRow(n, catalog.Get(n).Address.ToString(), meaning[i]));
        }
        _sm.Transitioned += t =>
        {
            Timeline.Insert(0, $"{t.AtUtc.LocalDateTime:HH:mm:ss}  {Arabic(t.From)} ← {Arabic(t.To)}  ({t.Reason})");
            while (Timeline.Count > 200) Timeline.RemoveAt(Timeline.Count - 1);
            try { _store.RecordBatchTransition(null, t, "PLC_OBSERVED", "Live"); } catch { /* UI must not crash on a log write */ }
        };
        StartCommand = new RelayCommand(async () => await SendAsync("START_REQUEST"), () => CanSend("START_REQUEST"));
        NextBatchCommand = new RelayCommand(async () => await SendAsync("RESET_NEXT_REQUEST"), () => CanSend("RESET_NEXT_REQUEST"));
        HoldCommand = new RelayCommand(async () => await PauseAsync("أمر شاشة المراقبة"), () => CanSend("HOLD_REQUEST"));
        ReleaseCommand = new RelayCommand(async () => await ResumeAsync(), () => CanSend("HOLD_RELEASE_REQUEST"));
        LinkCommand = new RelayCommand(() => { if (_link is null) { if (ConnectRequested is not null) ConnectRequested(); else _ = ConnectAndVerifyAsync(); } else Disconnect(keepRun: true); });
        TestCommand = new RelayCommand(async () => await TestConnectionAsync());
        ReconcileCommand = new RelayCommand(async () => { try { _sm.Reconcile(await _reader.ReadAsync(), DateTimeOffset.UtcNow); await RefreshAsync(); } catch (InvalidOperationException ex) { StateText = ex.Message; } });
        StateText = Arabic(_sm.State); QualityText = "غير متصل";
    }

    public ObservableCollection<SignalRow> Signals { get; } = new();
    public ObservableCollection<string> Timeline { get; } = new();
    public RelayCommand StartCommand { get; }
    public RelayCommand NextBatchCommand { get; }
    public RelayCommand HoldCommand { get; }
    public RelayCommand ReleaseCommand { get; }
    public RelayCommand LinkCommand { get; }
    public RelayCommand TestCommand { get; }
    public RelayCommand ReconcileCommand { get; }
    public string CommandMessage { get => _commandMessage; private set => Set(ref _commandMessage, value); }
    public string ConnectionText { get => _connectionText; private set => Set(ref _connectionText, value); }
    public string StateText { get => _stateText; private set => Set(ref _stateText, value); }
    public string QualityText { get => _qualityText; private set => Set(ref _qualityText, value); }
    public string RequestsText { get => _requestsText; private set => Set(ref _requestsText, value); }
    public bool IsLinkOpen => _link is not null;
    public LinkPhase Phase { get; private set; } = LinkPhase.Disconnected;
    public event Action? PhaseChanged; public event Action? ConnectRequested;
    private void SetPhase(LinkPhase p) { if (Phase == p) return; Phase = p; PhaseChanged?.Invoke(); }
    private bool CanSend(string commandId)
    {
        if (!_connected || !Registry.TryGet(commandId, out var command)) return false;
        var state = _held && _sm.State is BatchState.Started or BatchState.Running ? BatchState.Waiting : _sm.State;
        return command.AllowedStates.Contains(state);
    }
    private void RefreshCommandAvailability()
    {
        StartCommand.RaiseCanExecuteChanged(); NextBatchCommand.RaiseCanExecuteChanged();
        HoldCommand.RaiseCanExecuteChanged(); ReleaseCommand.RaiseCanExecuteChanged();
    }

    /// <summary>Opens the link and proves the PLC answers (reads D576 with FCS check). Drives the loading indicator and the green check.
    /// One attempt at a time: pressing again joins the one already under way.</summary>
    public Task<ConnectionTestResult> ConnectAndVerifyAsync()
        => _connecting is { IsCompleted: false } running ? running : _connecting = ConnectOnceAsync();
    private Task<ConnectionTestResult>? _connecting;
    private async Task<ConnectionTestResult> ConnectOnceAsync()
    {
        Disconnect(keepRun: true); int attempt = _linkEpoch; Array.Clear(_scaleSeen);   // the time without a link is not a reading gap
        SetPhase(LinkPhase.Connecting);
        if (!await ClosedAsync()) { ConnectionText = CommandMessage = PortBusy; SetPhase(LinkPhase.Failed); return new(false, PortBusy, 0, null); }
        if (attempt != _linkEpoch) return new(false, "أُلغي الاتصال", 0, null);   // disconnected (or the program is closing) while waiting
        Connect(); if (_link is null) { SetPhase(LinkPhase.Failed); return new(false, ConnectionText, 0, null); }
        SetPhase(LinkPhase.Connecting);
        var r = await TestConnectionAsync();
        if (r.Ok && _link is not null) await RefreshAsync();
        SetPhase(r.Ok && _connected ? LinkPhase.Connected : LinkPhase.Failed);
        return r;
    }
    public bool IsLinkAnswering => _connected;
    private const string PortBusy = "المنفذ لم يتحرر بعد من الاتصال السابق. انتظر لحظات ثم اضغط «اتصال»؛ إن استمر، افصل محوّل USB وأعد وصله.";
    private int _linkEpoch; private Task _closing = Task.CompletedTask;
    /// <summary>True while the port of a closed link is still being released: no second port may be opened until then.</summary>
    public bool IsPortClosing => !_closing.IsCompleted;
    /// <summary>Waits (without holding the window) for the port of a closed link. False when it is still not released: the close goes on and
    /// stays tracked.</summary>
    public async Task<bool> ClosedAsync()
    {
        var closing = _closing;
        try { await closing.WaitAsync(TimeSpan.FromMilliseconds(2500)); }
        catch (TimeoutException ex) { Propeton.Infrastructure.Diagnostics.ApplicationFailureLog.Write("PORT_CLOSE", ex); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException) { Propeton.Infrastructure.Diagnostics.ApplicationFailureLog.Write("PORT_CLOSE", ex); }   // it ended, with an error
        return _closing.IsCompleted;
    }
    public string LinkButtonText => _link is null ? "اتصال بالـPLC" : "قطع الاتصال";
    public string LastError => _lastError;

    /// <summary>Creates the link from the saved settings. The port itself opens on the first exchange. Never falls back to a simulator.</summary>
    public void Connect()
    {
        if (_link is not null) Disconnect(keepRun: true);   // reconnecting must not close the running batch: it is read again from the PLC
        if (IsPortClosing) { ConnectionText = PortBusy; return; }
        var port = _settings.Get("plc.com_port").Trim();
        if (port.Length == 0) { ConnectionText = "لم يُحدَّد منفذ COM (الإعدادات › الاتصال)"; return; }
        var serial = new SerialSettings(port, _settings.GetInt("plc.baud"), _settings.Get("plc.parity")[0], _settings.GetInt("plc.data_bits"), _settings.GetInt("plc.stop_bits"));
        bool control = _settings.Get("plc.mode") == "Control";
        _link = new PlcLink(serial, _settings.GetInt("plc.unit_no"), TimeSpan.FromMilliseconds(_settings.GetInt("plc.timeout_ms")), _catalog, Registry, control, _transportFactory);
        _liveReader.Inner = _link.Reader; _executor.Link = _link;
        ConnectionText = $"{port} {serial.Baud},{serial.Parity},{serial.DataBits},{serial.StopBits} — وحدة {_settings.GetInt("plc.unit_no"):00} — {(control ? "تحكم (أوامر مسجّلة)" : "قراءة فقط")}";
        try { _store.RecordConnectionEvent("CONNECT", ConnectionText); } catch { }
        Raise(nameof(LinkButtonText)); Raise(nameof(IsLinkOpen));
    }

    /// <summary>
    /// Closes the link. With <paramref name="keepRun"/> the batch being tracked is NOT closed as incomplete: the PLC keeps running on its own and keeps its
    /// measured weights (*OLC) and run totals (*TOP) until it is reset, so when the link comes back the same run is read again from the PLC and finished normally.
    /// </summary>
    public void Disconnect(bool keepRun = false)
    {
        if (keepRun) SaveRunState();
        if (!keepRun) PersistRun(_recorder.AbortRun(DateTimeOffset.UtcNow, Math.Max(1, _settings.GetInt("plc.weight_divisor"))));
        else if (_recorder.Active) CommandMessage = "انقطع الاتصال أثناء الصبّة: المجبل يكمل وحده، وستُقرأ أوزان هذه الصبّة من الـPLC فور عودة الاتصال.";
        var l = _link; _link = null; _liveReader.Inner = null; _executor.Link = null; _connected = false; _weightCache = null; _slow.Clear();
        Snapshot = Snapshot with { Connected = false }; Table = null; _lastLit = new HashSet<string>();   // never leave old numbers looking live
        _linkEpoch++; Array.Clear(_scaleStamp);   // another connection: its samples are not compared with the old ones
        if (l is not null) { var before = _closing; _closing = Task.Run(async () => { await before.ContinueWith(static _ => { }); await l.DisposeAsync(); }); try { _store.RecordConnectionEvent("DISCONNECT", ConnectionText); } catch { } }
        SaveRunState();   // the file must agree with what was just recorded or aborted
        ConnectionText = "غير متصل"; QualityText = "غير متصل"; SetPhase(LinkPhase.Disconnected);
        RefreshCommandAvailability();
        Raise(nameof(LinkButtonText)); Raise(nameof(IsLinkOpen));
    }

    public async Task<ConnectionTestResult> TestConnectionAsync()
    {
        if (_link is null) Connect();
        if (_link is null) return new(false, IsPortClosing ? PortBusy : "لا يوجد منفذ مضبوط", 0, null);
        int epoch = _linkEpoch;
        var r = await _link.TestAsync();
        if (epoch != _linkEpoch) return new(false, "أُغلق الاتصال أثناء الفحص", 0, null);
        CommandMessage = (r.Ok ? "✔ " : "✘ ") + r.Detail + $" ({r.ElapsedMs} م.ث)";
        try { _store.RecordConnectionEvent(r.Ok ? "CONNECTION_TEST_OK" : "CONNECTION_TEST_FAILED", r.Detail); } catch { }
        return r;
    }

    /// <summary>Records the engineer's authorization (name, program hash, reference). Required once before any live command.</summary>
    public void Authorize(string engineer, string sha, string reference)
    {
        _store.AuthorizeController(engineer, sha, reference); _engineerName = engineer;
        _settings.Set("plc.live_program_sha", sha, engineer);
        Raise(nameof(IsAuthorized));
    }

    private async Task<bool> AuthorizedAsync(bool interactive = true)
    {
        if (_store.IsControllerAuthorized()) return true;
        return interactive && EnsureAuthorized is not null && await EnsureAuthorized() && _store.IsControllerAuthorized();
    }

    private int _sending;
    public async Task<CommandReceipt?> SendAsync(string commandId, bool interactive = true)
    {
        _sending++;
        try
        {
            if (_link is null) Connect();
            if (!await AuthorizedAsync(interactive)) { CommandMessage = "لم يُعتمد التحكم الفعلي من المهندس؛ لم يُرسل شيء."; return null; }
            if (commandId is "FULL_RESET" or "RESET_NEXT_REQUEST") _abort.ProgramReset();
            _ackLooks = 0;
            if (commandId == "FULL_RESET") await LogResetDuringRunAsync();
            var r = await _commands.RequestAsync(Operator, commandId, Guid.NewGuid().ToString("N"));
            // Save the run the reset just ended before the caller clears the order; the screen timer may not have read since.
            if (commandId is "FULL_RESET" or "RESET_NEXT_REQUEST" && _sm.State == BatchState.Idle && _connected)
                PersistRun(_recorder.ObserveRun(_sm.State, new Dictionary<string, TagValue>(), DateTimeOffset.UtcNow, CurrentContext, Math.Max(1, _settings.GetInt("plc.weight_divisor"))));
            CommandMessage = r.Outcome switch
            {
                CommandOutcome.Acknowledged => "تم الأمر وأكّده الـPLC: " + r.Detail,
                CommandOutcome.SentUnverified => r.Detail,
                CommandOutcome.TimeoutUnknown => "نتيجة غير معروفة: " + PlcErrorTranslator.Short(r.Detail),
                _ => "رُفض/فشل الأمر: " + PlcErrorTranslator.Short(r.Detail)
            };
            return r;
        }
        catch (Exception ex) { CommandMessage = "خطأ: " + PlcErrorTranslator.Full(ex.Message); return null; }
        finally { _sending--; }
    }

    public decimal MaxBatchM3 => _settings.GetDecimal("production.max_batch_m3");
    /// <summary>Default order capacity (legacy «سعة الخلاطة»), never above the physical maximum.</summary>
    public decimal DefaultCapacityM3 => Math.Min(_settings.GetDecimal("production.batch_capacity_m3"), MaxBatchM3);
    public void RememberCapacity(decimal c) { if (c > 0 && c <= MaxBatchM3) _settings.Set("production.batch_capacity_m3", c.ToString(CultureInfo.InvariantCulture)); }
    public RecipeBasis Basis => _settings.Get("recipe.weights_basis") == "PerBatch" ? RecipeBasis.PerBatch : RecipeBasis.PerM3;

    /// <summary>Weights of ONE batch of the given volume as they will be written to the PLC (preview and real use the same code).</summary>
    /// <summary>«إضافة الماء» is litres (= kg) for the WHOLE order (legacy Probeton): every batch gets an equal share.</summary>
    public static decimal ExtraWaterPerBatch(decimal orderExtraKg, int batches) => orderExtraKg <= 0 || batches <= 0 ? 0 : Math.Round(orderExtraKg / batches, 1, MidpointRounding.AwayFromZero);
    public (RecipeForm Batch, IReadOnlyList<RecipeWord>? Words, string? Error) PlanFor(RecipeForm recipe, decimal volumeM3, int batchNo, int? cycles = null, decimal extraWaterKg = 0)
    {
        var b0 = OrderPlanner.ForBatch(recipe, volumeM3, Basis, MaxBatchM3);
        if (extraWaterKg > 0) b0 = b0 with { WaterKg = b0.WaterKg + extraWaterKg };   // this batch's share of the order's «إضافة الماء»
        var (b, rerr) = CementSiloRouting.Route(b0, _store.GetSiloSlots().Where(x => x.Selected).Select(x => x.Silo).ToHashSet());
        if (b is null) return (b0, null, rerr);
        var (w, e) = RecipeDownloadPlan.Build(b, batchNo, RecipeDownloadPlan.ParamsFrom(_settings, cycles), _catalog);
        return (b, w, e);
    }

    public sealed class ActiveOrder
    {
        public RecipeForm? CurrentBatch; public int CurrentNo;
        public int RowId; public RecipeForm Recipe = null!; public ProductionOrder Order = null!; public BatchSplit Split = null!;
        public int Started; public int Completed; public bool SawNonIdle;
        /// <summary>Why the next START is waiting for the operator (failed/unknown start, or deferred). While set nothing is sent by itself.</summary>
        public string? Held;
        /// <summary>Batches the PLC runs for the current START (D31 = SANAPER). Started already counts all of them; CurrentNo is the first one.</summary>
        public int RunCycles = 1;
        /// <summary>Batch that stopped before finishing; while set, the next batch is NOT offered (its missing part must be decided first).</summary>
        public ConsumptionRecord? Interrupted;
        public int Remaining => Split.Count - Started;
    }
    public ActiveOrder? Order { get; private set; }
    public bool NextBatchDue { get; private set; }
    public string? OrderHeld => Order?.Held;
    /// <summary>The operator said "not now": nothing starts until they ask for it.</summary>
    public void HoldNextBatch(string reason) { if (Order is { } o) { o.Held = reason; NextBatchDue = false; } }
    private void LatchStart(ActiveOrder o, string reason) { if (_settings.GetBool("safety.lock_unresolved_start")) o.Held = reason; }
    public IReadOnlyList<string> LastRecipeLines { get; private set; } = Array.Empty<string>();

    /// <summary>Starts a customer order: m³ → equal batches, saved with customer data, first batch downloaded + started.</summary>
    /// <summary>Tests inject () =&gt; true; production leaves it null and a fresh LicenseGate is evaluated here, independently of the startup gate in App.</summary>
    public Func<bool>? LicenceCheck { get; set; }
    private bool LicenceOk() { try { return LicenceCheck?.Invoke() ?? new Propeton.Infrastructure.Security.LicenseGate().Evaluate(DateTimeOffset.UtcNow).Ok; } catch { return false; } }

    public async Task<CommandReceipt?> StartProductionAsync(RecipeForm recipe, ProductionOrder order)
    {
        if (!LicenceOk()) { CommandMessage = "التفعيل مطلوب لهذا الجهاز؛ لم يُنشأ شيء."; return null; }
        if (!await AuthorizedAsync()) { CommandMessage = "لم يُعتمد التحكم الفعلي من المهندس؛ لم يُنشأ شيء."; return null; }
        if (_link is null || !_connected) { CommandMessage = "لا توجد قراءة حية من الـPLC؛ لم يبدأ الإنتاج."; return null; }
        if (_sm.State != BatchState.Idle) { CommandMessage = "لا يمكن إنشاء طلبية أو تنزيل وصفة إلا عندما يؤكد PLC أن الحالة خاملـة."; return null; }
        if (Order is { } active && (active.Remaining > 0 || active.Completed < active.Split.Count))
        { CommandMessage = "توجد طلبية غير مكتملة؛ أكملها أو ألغها صراحةً قبل إنشاء طلبية جديدة."; return null; }
        decimal cap = order.CapacityM3 > 0 ? order.CapacityM3 : DefaultCapacityM3;
        if (cap > MaxBatchM3) { CommandMessage = $"سعة الطلبية {cap} م³ أكبر من أقصى حجم للخلطة {MaxBatchM3} م³؛ لم يُنشأ شيء."; return null; }
        var (split, err) = OrderPlanner.Split(order.QuantityM3, cap);
        if (split is null) { CommandMessage = err!; return null; }
        if (CementSiloRouting.Route(recipe, _store.GetSiloSlots().Where(x => x.Selected).Select(x => x.Silo).ToHashSet()).Error is { } siloErr) { CommandMessage = "خطة الوصفة مرفوضة: " + siloErr; return null; }   // nothing created, nothing written
        int row = _store.CreateLiveBatch(recipe, split.Count, Operator.Name, order, split.VolumeM3);
        _orderDone.Clear(); _orderBatches.Clear(); _inMixer.Clear(); _liveM3 = 0; _loadingSeen = 0; _orderStart = _orderEnd = null;
        Order = new ActiveOrder { RowId = row, Recipe = recipe, Order = order, Split = split };
        _liveBatchRowId = row;
        return await StartNextBatchAsync();
    }

    /// <summary>Reads D208..D282 from the PLC (read-only) and returns seconds per word (null = not valid BCD) plus a message.</summary>
    public async Task<(string Message, Dictionary<int, decimal?>? Values)> ReadPlcTimesAsync()
    {
        if (_link is null || !_connected) return ("لا يوجد اتصال حي بالـPLC؛ اتصل أولاً.", null);
        try
        {
            int ps = PlcTimeSync.PerSecond(_settings);
            var raw = await PlcTimeSync.ReadEverythingAsync(_link);
            var d = new Dictionary<int, decimal?>();
            foreach (var p in PlcTimeTable.All) d[p.Word] = raw.TryGetValue(p.Word, out var w) ? PlcTimeSync.FromWord(w, ps) : null;
            foreach (var l in PlcWeightLimits.All) d[l.Word] = raw.TryGetValue(l.Word, out var lw) ? unchecked((short)lw) : null;
            string saved = "";
            if (PlcBaseline.Load(_settings).Count == 0 && PlcBaseline.Save(_settings, raw) is null) saved = " حُفظت هذه القيم تلقائياً كقيم أصلية للرجوع إليها (زر ↺).";
            int bad = PlcTimeTable.All.Count(p => d[p.Word] is null);
            return ($"قُرئت {d.Count} كلمة (الأزمنة D{PlcTimeSync.FirstWord}..D{PlcTimeSync.LastWord} + حدود الوزن)" + (bad > 0 ? $" — {bad} كلمة قيمتها غير معقولة (> 9999)" : "") + "." + saved, d);
        }
        catch (Exception ex) when (ex is HostLinkException or TimeoutException or InvalidOperationException or IOException)
        { return ("فشلت القراءة: " + PlcErrorTranslator.Short(ex.Message), null); }
    }

    /// <summary>Reads the ladder's weighing thresholds (BASAG / SONAG / VKNAG, read only) and formats one line per word: raw value and kg.</summary>
    public async Task<string> ReadWeightLimitsAsync()
    {
        if (_link is null || !_connected) return "لا يوجد اتصال حي بالـPLC؛ اتصل أولاً.";
        try
        {
            var raw = await PlcWeightLimitsIo.ReadAllAsync(_link);
            var sc = _settings.Read();
            var lines = PlcWeightLimits.All.Select(l =>
            {
                short v = raw.TryGetValue(l.Word, out var x) ? unchecked((short)x) : (short)0; decimal kg = sc.ToKg(l.Kind, v);
                return $"D{l.Word} {l.Tag} — {l.Title}: {v} (≈ {kg:0.#} كغ)\n     {l.Meaning}";
            });
            return $"قُرئت {raw.Count} كلمة (قراءة فقط، لم يُكتب شيء):\n" + string.Join("\n", lines);
        }
        catch (Exception ex) when (ex is HostLinkException or TimeoutException or InvalidOperationException or IOException)
        { return "فشلت القراءة: " + PlcErrorTranslator.Short(ex.Message); }
    }

    /// <summary>Stores the PLC's CURRENT time words and weighing limits as the "original" values (what the ↺ buttons go back to). Read only on the PLC side.</summary>
    public async Task<string> SaveBaselineAsync()
    {
        if (_link is null || !_connected) return "لا يوجد اتصال حي بالـPLC؛ لم يُحفظ شيء.";
        try
        {
            var raw = await PlcTimeSync.ReadEverythingAsync(_link);
            return PlcBaseline.Save(_settings, raw) is { } err ? "تعذّر الحفظ: " + err : $"حُفظت {raw.Count} كلمة من الـPLC الآن كقيم أصلية.";
        }
        catch (Exception ex) when (ex is HostLinkException or TimeoutException or InvalidOperationException or IOException)
        { return "فشلت القراءة: " + PlcErrorTranslator.Short(ex.Message); }
    }

    /// <summary>Sends the saved time settings that differ from the PLC (write + read-back each; stops at the first mismatch). Only while the PLC is idle.</summary>
    public async Task<(bool Ok, string Message, IReadOnlyList<string> Lines)> SendPlcTimesAsync(Func<IReadOnlyList<string>, bool> confirm)
    {
        var none = (IReadOnlyList<string>)Array.Empty<string>();
        if (_link is null || !_connected) return (false, "لا يوجد اتصال حي بالـPLC؛ لم يُرسل شيء.", none);
        if (_sm.State != BatchState.Idle) return (false, "PLC ليس خاملاً (هناك صبّة/حالة نشطة)؛ لا تُرسل الأزمنة أثناء الإنتاج.", none);
        var (words, err) = PlcTimeSync.BuildWords(_settings);
        if (words is null) return (false, "قيمة غير صالحة: " + err, none);
        if (_settings.GetBool("safety.auth_plc_times") && !await AuthorizedAsync()) return (false, "لم يُعتمد التحكم الفعلي من المهندس؛ لم يُرسل شيء.", none);
        Dictionary<int, ushort> cur;
        try { cur = await PlcTimeSync.ReadEverythingAsync(_link); }
        catch (Exception ex) when (ex is HostLinkException or TimeoutException or InvalidOperationException or IOException)
        { return (false, "تعذّرت قراءة الحالة الحالية: " + PlcErrorTranslator.Short(ex.Message), none); }
        // Keep the machine's own values BEFORE the first write; a word added after the baseline was saved (e.g. D566..D569) is added to it now.
        var kept = PlcBaseline.Load(_settings);
        if (cur.Keys.Any(w => !kept.ContainsKey(w))) PlcBaseline.Save(_settings, cur.ToDictionary(x => x.Key, x => kept.TryGetValue(x.Key, out var o) ? unchecked((ushort)o) : x.Value));
        int ps = PlcTimeSync.PerSecond(_settings);
        var diff = words.Where(w => !cur.TryGetValue(w.Word, out var c) || c != w.Value).ToList();
        if (diff.Count == 0) return (true, "كل الأزمنة مطابقة لما في الـPLC؛ لا حاجة للإرسال.", none);
        var preview = diff.Select(w => $"D{w.Word}: {(cur.TryGetValue(w.Word, out var c) ? (PlcWeightLimits.IsLimit(w.Word) ? unchecked((short)c).ToString() : PlcTimeSync.FromWord(c, ps)?.ToString("0.##") ?? "؟") : "؟")} → {w.Meaning}").ToList();
        if (!confirm(preview)) return (false, "أُلغي الإرسال.", none);
        var r = await RecipeDownloader.RunAsync(_link, diff);
        return (r.Ok, r.Detail, r.Lines);
    }

    /// <summary>Downloads the recipe words (write + readback) for the next batch of the active order, then sends START_REQUEST once.</summary>
    public async Task<CommandReceipt?> StartNextBatchAsync()
    {
        // One start at a time: the screen timer keeps running while the recipe downloads and must not start the same batch again.
        if (_starting) { CommandMessage = "طلب البدء قيد التنفيذ؛ لم يُرسل شيء آخر."; return null; }
        _starting = true;
        try { return await StartNextBatchCoreAsync(); }
        finally { _starting = false; }
    }
    private bool _starting;

    private async Task<CommandReceipt?> StartNextBatchCoreAsync()
    {
        var o = Order; if (o is null || o.Remaining <= 0) { CommandMessage = "لا توجد خلطة تالية في الطلبية."; return null; }
        if (_link is null || !_connected) { CommandMessage = "لا توجد قراءة حية من الـPLC؛ لم تُنزّل الوصفة ولم يبدأ شيء."; return null; }
        if (_sm.State != BatchState.Idle) { CommandMessage = "PLC ليس خاملًا؛ لم تُنزّل الوصفة ولم يُرسل طلب بدء جديد."; return null; }
        // Do not even download a recipe while the PLC reports a fault that makes the batch fail (nothing is sent).
        var blockers = PlcFaults.Where(a => a.Severity == Severity.Critical || a.Code is "PLC_GAGR1DH" or "PLC_GCMDH" or "PLC_GSUDH" or "PLC_GKTDH").ToList();
        if (blockers.Count > 0)
        { CommandMessage = "لم يُرسل شيء — عطل قائم في الـPLC: " + string.Join(" • ", blockers.Select(a => a.Title)); return null; }
        if (BlockedByUnsaved) { RetryUnsaved(true); if (BlockedByUnsaved) { CommandMessage = "لم يُرسل شيء: سجل خلطة سابقة لم يُحفظ بعد (قاعدة البيانات)."; return null; } }
        if (_redirectSet)
        {
            if (!await CementRedirect.ClearAsync(_link)) { CommandMessage = "لم يُرسل شيء: تعذّر إلغاء تحويل السيلو السابق في الـPLC."; LatchStart(o, CommandMessage); return null; }
            _redirectSet = false;
        }
        o.Held = null; NextBatchDue = false; ResetStages();
        int k = o.Started + 1;
        // Multi-cycle: one START makes up to N batches inside the PLC (D31 = N); the ladder counts 1..N itself and only the last one ends the run.
        bool multi = _settings.GetBool("production.multi_cycle");
        int cycles = multi ? Math.Clamp(Math.Min(o.Remaining, _settings.GetInt("production.max_cycles_per_run")), 1, 99) : 1;
        var (bform, words, err) = PlanFor(o.Recipe, o.Split.VolumeM3, (o.RowId % 300) * 100 + k, multi ? cycles : null, ExtraWaterPerBatch(o.Order.ExtraWaterKg, o.Split.Count));
        o.CurrentBatch = bform; o.CurrentNo = k; o.RunCycles = cycles;
        if (words is null) { CommandMessage = "خطة الوصفة مرفوضة: " + err; LatchStart(o, CommandMessage); _store.UpdateLiveBatch(o.RowId, "RECIPE_PLAN_REJECTED", null, null, err); return null; }
        var d = await RecipeDownloader.RunAsync(_link, words);
        LastRecipeLines = d.Lines;
        if (!d.Ok) { CommandMessage = "تنزيل الوصفة فشل: " + d.Detail + " — لم يُرسل طلب البدء."; LatchStart(o, CommandMessage); _store.UpdateLiveBatch(o.RowId, "RECIPE_DOWNLOAD_FAILED", null, null, d.Detail); return null; }
        if (await KeepCementCompensationAsync(bform!) is { } capError)
        { CommandMessage = "لم يُرسل طلب البدء: " + capError; LatchStart(o, CommandMessage); _store.UpdateLiveBatch(o.RowId, "CEMENT_COMP_FAILED", null, null, capError); return null; }
        // The ladder's run totals as they are before this START: the report counts from here, not from the first poll after it.
        var before = cycles > 1 ? await _liveReader.ReadAsync(StageMap.AllTopTags.ToArray()) : new Dictionary<string, TagValue>();
        _recorder.Prime(before.Where(t => t.Value.Quality == SignalQuality.Fresh).ToDictionary(t => t.Key, t => t.Value.Value));
        ForgetRunId();   // a start of ours is a new run
        var r = await SendAsync("START_REQUEST");
        string status = r?.Outcome switch { CommandOutcome.Acknowledged => "RUNNING", CommandOutcome.TimeoutUnknown => "START_UNKNOWN_RECONCILE", CommandOutcome.SentUnverified => "START_SENT", null => "NOT_SENT", _ => "START_REJECTED" };
        _store.UpdateLiveBatch(o.RowId, status, r?.CorrelationId, r?.Outcome.ToString(), cycles > 1 ? $"batches {k}-{k + cycles - 1}/{o.Split.Count} (one start, D31={cycles})" : $"batch {k}/{o.Split.Count}");
        if (r?.Outcome is CommandOutcome.Acknowledged or CommandOutcome.SentUnverified) { o.Started = k + cycles - 1; o.SawNonIdle = false; _store.SetLiveBatchesStarted(o.RowId, o.Started); }
        else LatchStart(o, "لم يتأكد بدء الخلطة " + k + ": " + CommandMessage);
        SaveRunState();
        if (o.Remaining == 0 && r?.Outcome == CommandOutcome.Acknowledged) _store.UpdateLiveBatch(o.RowId, "ALL_BATCHES_STARTED", null, null, null);
        return r;
    }
    // ---- completion of an interrupted batch (technician approves/edits the remaining quantities) ----
    public RecoveryFiles? Recovery { get; set; }
    public ConsumptionRecord? PendingRecovery { get; private set; }
    public event Action<ConsumptionRecord>? BatchInterrupted;
    private DateTimeOffset _lastCheckpoint;

    /// <summary>At startup: turns a crash checkpoint into an INCOMPLETE record and reloads a pending completion offer.</summary>
    public void RestoreRecovery()
    {
        _store.SettleCompensations();
        // information only, and recent: what holds a release is the current run's own result, whatever its age
        if (_store.UnreviewedCompensation(null) is { } open && (open.CreatedUtc > DateTimeOffset.UtcNow.AddDays(-7) || open.RunId == _store.GetRuntime("run_id")))
            CommandMessage = "⚠ يوجد تعويض نتيجته مجهولة من تشغيل سابق: لم يُعد إرساله. راجع تقرير التعويضات ووزن المادة.";
        if (Recovery is null) return;
        RestoreRunState();   // first the order, so a record saved now is counted in it
        RetryUnsaved(true);
        if (Recovery.Load(Recovery.InflightPath) is { } cp)
        {
            var rec = cp with { Status = cp.Status.EndsWith("_MULTI", StringComparison.Ordinal) ? "INCOMPLETE_CRASH_MULTI" : "INCOMPLETE_CRASH", EndedUtc = File.GetLastWriteTimeUtc(Recovery.InflightPath) };
            var saved = SaveOutcome.Inserted;
            try { rec = rec with { DbId = _store.SaveConsumption(rec, out saved) }; }
            catch (Exception ex)
            {
                Propeton.Infrastructure.Diagnostics.ApplicationFailureLog.Write("RESTORE_RECOVERY", ex);
                CommandMessage = "⚠ تعذر حفظ الصبّة المنقطعة " + rec.BatchNo + ": " + ex.Message;
                try { Recovery.Save(Recovery.UnsavedPath(rec), rec); _unsaved = true; }
                catch (Exception io) when (io is System.IO.IOException or UnauthorizedAccessException) { Propeton.Infrastructure.Diagnostics.ApplicationFailureLog.Write("RESTORE_RECOVERY", io); return; }   // the checkpoint stays
            }
            Recovery.Delete(Recovery.InflightPath);
            if (saved is SaveOutcome.KeptExisting or SaveOutcome.Conflict)
            {   // this run is already on the books further than the checkpoint: nothing left to offer from it
                if (saved == SaveOutcome.Conflict) CommandMessage = $"⚠ للخلطة {rec.BatchNo} سجلان متعارضان: أُبقي المحفوظ. راجع سجل التدقيق.";
            }
            else if (BatchRecovery.Plan(rec, out _) is not null) { PendingRecovery = rec; try { Recovery.Save(Recovery.PendingPath, rec); } catch (IOException) { } }
        }
        else if (Recovery.Load(Recovery.PendingPath) is { } p && BatchRecovery.Plan(p, out _) is not null) PendingRecovery = p;
    }

    /// <summary>The technician decided not to complete the batch. Recorded for audit; the order continues with its next batch.</summary>
    public void DismissRecovery(string technician)
    {
        if (PendingRecovery is { } r)
            _store.RecordNotificationEvent(new DesiredAlarm("RECOVERY_DISMISSED_" + DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), Severity.Info, "تجاهل إكمال خلطة متوقفة",
                $"الفني: {technician}. الخلطة {r.BatchNo} ({r.Recipe}) تُركت دون إكمال."));
        if (Order is { } o) o.Interrupted = null;
        PendingRecovery = null; if (Recovery is not null) Recovery.Delete(Recovery.PendingPath);
    }

    /// <summary>
    /// Re-activates the interrupted batch with the quantities the technician approved (absolute kg, already reviewed/edited by him).
    /// Same safeguards as a normal start: engineer authorization, fresh link, PLC idle, write+readback of the recipe words, START sent once.
    /// </summary>
    /// <summary>Screen hook: permission check and the operator's physical confirmation before any remaining quantity is sent.</summary>
    public Func<bool>? ConfirmRecovery { get; set; }
    /// <summary>A batch is being tracked right now.</summary>
    public bool BatchActive => _recorder.Active;

    public async Task<CommandReceipt?> StartRecoveryAsync(RecoveryPlan plan, IReadOnlyDictionary<string, decimal> approved, string technician)
    {
        if (string.IsNullOrWhiteSpace(technician)) { CommandMessage = "اسم الفني مطلوب للاعتماد."; return null; }
        if (ConfirmRecovery is not null && !ConfirmRecovery()) { CommandMessage = "لم يُعتمد الإكمال؛ لم يُرسل شيء."; return null; }
        if (!await AuthorizedAsync()) { CommandMessage = "لم يُعتمد التحكم الفعلي من المهندس؛ لم يُنشأ شيء."; return null; }
        if (_link is null || !_connected) { CommandMessage = "لا توجد قراءة حية من الـPLC؛ لم يبدأ شيء."; return null; }
        if (_sm.State != BatchState.Idle) { CommandMessage = "PLC ليس خاملاً: أعد المجبل إلى الحالة الخاملة من لوحة الـPLC أولاً."; return null; }
        var (batch, err) = BatchRecovery.ToBatch(plan, approved);
        if (batch is null) { CommandMessage = err!; return null; }
        var selected = _store.GetSiloSlots().Where(x => x.Selected).Select(x => x.Silo).ToHashSet();
        if (CementSiloPolicy.Validate(batch, selected) is { } siloErr) { CommandMessage = siloErr; return null; }
        var src = plan.Source; ActiveOrder o; int k;
        if (Order is { } cur && src.LiveBatchId == cur.RowId && src.BatchNo == cur.CurrentNo) { o = cur; k = src.BatchNo; }
        else
        {
            if (Order is { } open && (open.Remaining > 0 || open.Completed < open.Split.Count))
            { CommandMessage = "توجد طلبية غير مكتملة؛ أكملها أو ألغها صراحةً قبل إكمال خلطة متوقفة."; return null; }
            var po = new ProductionOrder(src.VolumeM3, src.Customer, src.Site, src.Truck, src.Driver, "", "", 0, src.OrderNo);
            int row = _store.CreateLiveBatch(batch, 1, Operator.Name, po, src.VolumeM3);
            _orderDone.Clear(); _orderBatches.Clear(); _inMixer.Clear(); _liveM3 = 0; _loadingSeen = 0; _orderStart = _orderEnd = null;
            o = Order = new ActiveOrder { RowId = row, Recipe = batch, Order = po, Split = new BatchSplit(1, src.VolumeM3) };
            _liveBatchRowId = row; k = 1;
        }
        var (words, werr) = RecipeDownloadPlan.Build(batch, (o.RowId % 300) * 100 + k, RecipeDownloadPlan.ParamsFrom(_settings, 1), _catalog);
        if (words is null) { CommandMessage = "خطة الوصفة مرفوضة: " + werr; return null; }
        NextBatchDue = false; ResetStages(); o.CurrentBatch = batch; o.CurrentNo = k; o.RunCycles = 1;
        var d = await RecipeDownloader.RunAsync(_link, words);
        LastRecipeLines = d.Lines;
        if (!d.Ok) { CommandMessage = "تنزيل الكميات فشل: " + d.Detail + " — لم يُرسل طلب البدء."; _store.UpdateLiveBatch(o.RowId, "RECOVERY_DOWNLOAD_FAILED", null, null, d.Detail); return null; }
        string summary = string.Join("، ", plan.Lines.Select(l => $"{l.Name}: نزل {l.Delivered:0.#} / متبقٍ مقترح {l.Remaining:0.#} / معتمد {(approved.TryGetValue(l.Key, out var a) ? a : 0):0.#}"));
        _store.RecordNotificationEvent(new DesiredAlarm("RECOVERY_APPROVED_" + DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), Severity.Warning, "اعتماد إكمال خلطة متوقفة",
            $"الفني: {technician}. الخلطة {src.BatchNo} ({src.Recipe}). {summary}"));
        ForgetRunId();   // a start of ours is a new run
        var r = await SendAsync("START_REQUEST");
        string status = r?.Outcome switch { CommandOutcome.Acknowledged => "RECOVERY_RUNNING", CommandOutcome.TimeoutUnknown => "START_UNKNOWN_RECONCILE", CommandOutcome.SentUnverified => "START_SENT", null => "NOT_SENT", _ => "START_REJECTED" };
        _store.UpdateLiveBatch(o.RowId, status, r?.CorrelationId, r?.Outcome.ToString(), $"إكمال الخلطة {src.BatchNo} بموافقة {technician}");
        if (r?.Outcome is CommandOutcome.Acknowledged or CommandOutcome.SentUnverified)
        {
            o.Started = Math.Max(o.Started, k); o.SawNonIdle = false; o.Interrupted = null; _store.SetLiveBatchesStarted(o.RowId, o.Started);
            PendingRecovery = null; Recovery?.Delete(Recovery.PendingPath);
        }
        return r;
    }

    public void CancelOrder()
    {
        if (Order is { } o && o.Completed < o.Split.Count) _store.UpdateLiveBatch(o.RowId, "OPERATOR_CANCELLED", null, null, $"started={o.Started}; completed={o.Completed}");
        Order = null; SaveRunState(); _checkResumedRun = false; NextBatchDue = false; _orderDone.Clear(); _orderBatches.Clear(); _inMixer.Clear(); _liveM3 = 0; _loadingSeen = 0; _orderStart = _orderEnd = null;
    }

    public void BindBatch(int? batchId) => _batchId = batchId;
    /// <summary>Every material of the running program batches is in (90% of target or more) and the PLC has not said it ended.
    /// Additives are left out: their small weight is within the scale's noise.</summary>
    public bool CanConfirmDischarged => Order is not null && _recorder.Active && _sm.State is BatchState.Started or BatchState.Running or BatchState.Waiting
        && _recorder.Checkpoint(DateTimeOffset.UtcNow, Math.Max(1, _settings.GetInt("plc.weight_divisor"))) is { LiveBatchId: not null } run
        && run.Items.Where(i => i.Group != "ADD" && i.TargetKg > 0).ToList() is { Count: > 0 } due && due.All(i => i.ActualKg >= i.TargetKg * 0.9m);
    public void ConfirmDischarged(bool yes) => _recorder.OperatorConfirmed = yes;

    public async Task TickAsync()
    {
        if (_busy || _link is null) return; _busy = true;
        long asked = Propeton.Infrastructure.Diagnostics.PerfStats.Now; await _pollGate.WaitAsync(); Propeton.Infrastructure.Diagnostics.PerfStats.Add(Propeton.Infrastructure.Diagnostics.PerfStats.GateWait, Propeton.Infrastructure.Diagnostics.PerfStats.MsSince(asked)); long started = Propeton.Infrastructure.Diagnostics.PerfStats.Now;
        try { await RefreshAsync(); Propeton.Infrastructure.Diagnostics.PerfStats.Add(Propeton.Infrastructure.Diagnostics.PerfStats.MainPoll, Propeton.Infrastructure.Diagnostics.PerfStats.MsSince(started)); await SettleCutsAsync(); await ApplyAirShockAsync(); }
        finally { _pollGate.Release(); _busy = false; }
    }

    private DateTimeOffset? _doneSince; private DateTimeOffset _autoResetAt = DateTimeOffset.MinValue; private bool _autoResetBusy;
    private async Task AutoResetAsync(BatchState st)
    {
        try { await SendAsync(st == BatchState.Discharged ? "FULL_RESET" : "RESET_NEXT_REQUEST", interactive: false); }
        finally { _autoResetBusy = false; }
    }

    private bool _wasConnected; private DateTimeOffset? _lostAt;
    /// <summary>Writes LINK_LOST / LINK_RESTORED to connection_events (with the transport error) so every outage is traceable in the database as well as in serial-diagnostics.jsonl.</summary>
    private void TrackLinkTransitions()
    {
        try
        {
            if (_wasConnected && !_connected) { _lostAt = DateTimeOffset.UtcNow; _store.RecordConnectionEvent("LINK_LOST", "حالة الصبّة: " + _sm.State + " — " + (_link?.Reader.LastError ?? "بلا نص خطأ") + " — التفاصيل: logs\\serial-diagnostics.jsonl"); }
            else if (!_wasConnected && _connected && _lostAt is { } l) { _store.RecordConnectionEvent("LINK_RESTORED", $"عاد الرد بعد {(DateTimeOffset.UtcNow - l).TotalSeconds:0} ث"); _lostAt = null; }
        }
        catch { }
        _wasConnected = _connected;
    }

    private async Task RefreshAsync()
    {
        int epoch = _linkEpoch;
        var s = await _reader.ReadAsync();
        if (epoch != _linkEpoch) return;   // closed or reopened while reading: an old answer changes nothing
        _sm.Observe(s, DateTimeOffset.UtcNow);
        _connected = s.Quality == SignalQuality.Fresh;
        TrackLinkTransitions();
        await SampleStartAsync(); WatchStartAbort();

        // A fresh reading after first connect / link drop must not leave the state stuck in UnknownUntilReconciled (Start would stay grey).
        if (_connected && _sm.State == BatchState.UnknownUntilReconciled) _sm.Reconcile(s, DateTimeOffset.UtcNow);
        StartBlockReason = BuildStartBlockReason(s);
        _held = _connected && (s.HoldWord != 0 || s.MPlcBek);
        if (_connected && !_held && _excessHeld && ExcessHoldState == HoldState.Confirmed) { _excessHeld = false; ExcessHoldState = HoldState.None; }   // released at the panel
        RefreshCommandAvailability();
        if (_link is not null && Phase != LinkPhase.Connecting) SetPhase(_connected ? LinkPhase.Connected : LinkPhase.Failed);
        RetryUnsaved();
        if (Order is { } od)
        {
            if (_sm.State is not BatchState.Idle and not BatchState.UnknownUntilReconciled) od.SawNonIdle = true;
            // D576 standing alone is only the request: nothing counts as started until the PLC says so (MSTART).
            if (_sm.State is BatchState.Started or BatchState.Running or BatchState.Waiting
                && od.CurrentNo == od.Started + 1)
            {
                od.Held = null; od.Started = od.CurrentNo + od.RunCycles - 1; _store.SetLiveBatchesStarted(od.RowId, od.Started);
                _store.UpdateLiveBatch(od.RowId, "RUNNING_RECONCILED", null, null, $"batch {od.CurrentNo}/{od.Split.Count}");
            }
            NextBatchDue = !_starting && od.Remaining > 0 && od.SawNonIdle && _sm.State == BatchState.Idle && _connected && od.Interrupted is null && od.Held is null && !BlockedByUnsaved;
            // Auto-next: when the PLC has finished the batch (Discharged/Ended/Completed) and more batches remain, reset it by itself after a short settle time.
            bool finished = _sm.State is BatchState.Discharged or BatchState.Ended or BatchState.Completed;
            // Same trigger for "next batch" and for the END of the order: the ladder keeps the incline belt (MBESLST) and the finished flags
            // until a reset request clears them (MAIN#46/47), so without it the belt keeps running and the completion state stays forever.
            bool wantReset = od.Remaining > 0 ? _settings.GetBool("production.auto_next_batch") : _settings.GetBool("production.auto_reset_at_end");
            if (finished && od.SawNonIdle && _connected && od.Interrupted is null && !_held && wantReset)
            {
                _doneSince ??= DateTimeOffset.UtcNow;
                if (!_autoResetBusy && DateTimeOffset.UtcNow - _doneSince >= TimeSpan.FromSeconds(Math.Clamp(_settings.GetInt("production.auto_reset_delay_s"), 2, 60)) && DateTimeOffset.UtcNow - _autoResetAt > TimeSpan.FromSeconds(30))
                { _autoResetBusy = true; _autoResetAt = DateTimeOffset.UtcNow; _ = AutoResetAsync(_sm.State); }
            }
            else _doneSince = null;
        }
        WatchStuckStart(s);
        _lastError = _link?.Reader.LastError ?? "";
        var vals = new[] { s.StartRequestWord, s.HoldWord, s.ResetWord, s.MStart ? 1 : 0, s.MPlcBas ? 1 : 0, s.MPlcBek ? 1 : 0, s.MUrtBit ? 1 : 0, s.MUrtSon ? 1 : 0, s.MUpdate ? 1 : 0 };
        for (int i = 0; i < vals.Length; i++) Signals[i].Value = vals[i].ToString(CultureInfo.InvariantCulture);
        StateText = Arabic(_sm.State);
        QualityText = _connected ? "حي" : s.Quality + (_lastError.Length > 0 ? " — " + PlcErrorTranslator.Short(_lastError) : "");
        RequestsText = "طلبات الدفعة التالية المرصودة: " + _sm.NextBatchRequests.ToString(CultureInfo.InvariantCulture);
        Snapshot = await BuildSnapshotAsync(s);
        await SampleStartAsync();
    }

    private readonly ConsumptionRecorder _recorder = new();
    private WeightScale? _scale;
    // ---- overweight protection + pause/resume (named commands only: HOLD_REQUEST D577=1, HOLD_RELEASE_REQUEST D581=1) ----
    private readonly OverweightGuard _guard = new();
    private IReadOnlySet<string> _lastLit = new HashSet<string>(); private long _outputReads;
    private bool _held, _pauseBusy;
    /// <summary>True while the PLC itself reports a hold (MURTBEK D577 != 0 or MPLCBEK 59.03). Read back from the PLC, not remembered by the program.</summary>
    public bool IsHeld => _held;
    /// <summary>Why Start is disabled (empty when allowed): shows the exact PLC signals under the buttons.</summary>
    public string StartBlockReason { get; private set; } = "";
    // Ladder MAIN#18/19/25/26 (PI150-04T == live PLC, verified 2026-11-07): the PLC accepts a PC start only when
    // ISYSOK 64.00 AND (IOTOMOD 64.01 OR SEMIOTO 97.02) AND NOT panel mode (PANEL_OK = P_On AND MSYS1KV 217.00). In panel mode it zeroes D576.
    /// <summary>Arabic PLC fault alarms computed from live bits (empty when not connected / nothing fresh).</summary>
    public IReadOnlyList<DesiredAlarm> PlcFaults { get; private set; } = Array.Empty<DesiredAlarm>();
    /// <summary>Cement silo MAX/MIN level switches from the PLC (null while not connected).</summary>
    public IReadOnlyList<SiloSensor>? SiloSensors { get; private set; }
    private readonly GateWatch _gateWatch = new();
    private DateTime? _stallSince; private bool _ranSinceStart;
    private void EvaluateFaults(IReadOnlyDictionary<string, TagValue> live, ISet<string> lit)
    {
        if (!_connected) { PlcFaults = Array.Empty<DesiredAlarm>(); SiloSensors = null; return; }
        bool? Lv(string n) => live.TryGetValue(n, out var lv) && lv.Quality == SignalQuality.Fresh ? lv.Value != 0 : null;
        SiloSensors = Enumerable.Range(1, 4).Select(k => new SiloSensor(k, Lv($"ICM{k}MAX"), Lv($"ICM{k}MIN"))).ToList();
        var bits = new Dictionary<string, bool>();
        foreach (var n in PlcFaultRules.Tags)
            if (live.TryGetValue(n, out var v) && v.Quality == SignalQuality.Fresh) bits[n] = v.Value != 0;
        bool active = _sm.State is BatchState.StartRequested or BatchState.Started or BatchState.Running or BatchState.Waiting or BatchState.Discharged;
        var faults = PlcFaultRules.Evaluate(bits, active, _settings.GetBool("mixer.bypass")).ToList();
        // Batch started but nothing is moving for 10 s: explain with the exact aggregate-start interlocks.
        // Only until something has worked: mixing and waiting are quiet too, and the message says no gate or belt ever ran.
        if (_sm.State is BatchState.Idle or BatchState.StartRequested) _ranSinceStart = false;
        else if (lit.Count > 0 || !_recorder.NothingWeighed) _ranSinceStart = true;
        bool starting = _sm.State is BatchState.Started or BatchState.Running && !_held && !_ranSinceStart;
        if (starting && lit.Count == 0) _stallSince ??= DateTime.UtcNow; else _stallSince = null;
        if (_stallSince is { } t0 && (DateTime.UtcNow - t0).TotalSeconds >= 10)
        {
            var vals = new Dictionary<string, long>();
            foreach (var n in StageMap.StallTags) if (live.TryGetValue(n, out var v) && v.Quality == SignalQuality.Fresh) vals[n] = n is "AGR1LCR" or "AGBASAG" ? (short)(ushort)v.Value : v.Value;
            var why = PlcFaultRules.GateStallReasons(vals);
            faults.Add(new("PLC_AGG_STALL", Severity.Warning, "الصبّة بدأت لكن لم تفتح أي بوابة ولم يعمل أي سير",
                why.Count > 0 ? "الأسباب المحتملة من السلم: " + string.Join(" • ", why) : "لا شرط ظاهر يفسّر التوقف؛ راجع الوصفة المنزّلة ولوحة PLC."));
        }
        // Jammed pneumatic gates (no position sensor exists): judge from the aggregate scale. OFF by default — these notifications stressed the link.
        if (_settings.GetBool("safety.gate_watch")) {
        _gateWatch.StuckSeconds = _settings.GetInt("safety.gate_stuck_seconds"); _gateWatch.MinRiseKg = _settings.GetInt("safety.gate_min_rise_kg"); _gateWatch.LeakKg = _settings.GetInt("safety.gate_leak_kg");
        int dv = _settings.GetInt("plc.weight_div_agg"); if (dv <= 0) dv = Math.Max(1, _settings.GetInt("plc.weight_divisor"));
        decimal ga = _settings.GetDecimal("plc.gain_agg");
        decimal? scale = live.TryGetValue("AGR1LCR", out var sv) && sv.Quality == SignalQuality.Fresh ? (ga > 0 ? (short)(ushort)sv.Value * ga : (short)(ushort)sv.Value / (decimal)dv) : null;
        var gon = Enumerable.Range(1, 6).Select(k => (live.TryGetValue($"QAG{k}1AC", out var a1) && a1.Value != 0) || (live.TryGetValue($"QAG{k}2AC", out var a2) && a2.Value != 0)).ToList();
        bool weighing = _sm.State is BatchState.Started or BatchState.Running;
        faults.AddRange(_gateWatch.Update(DateTimeOffset.UtcNow, gon, scale, weighing, out _, (ProgramRun ? Order?.CurrentBatch : _panelBatch)?.AggregatesKg));
        } else _gateWatch.Reset();
        // Jammed gate / overweight: alarm only. The program never pauses the plant by itself (operator decision).
        if (_settings.GetBool("silo.level_alarm"))
            foreach (var sn in SiloSensors) if (sn.Min == true) faults.Add(new($"PLC_SILO{sn.Silo}_MIN", Severity.Warning, $"سيلو الإسمنت {sn.Silo}: وصل الحد الأدنى", "حساس المستوى الأدنى (ICM" + sn.Silo + "MIN) فعّال — أعد التعبئة قبل الصبّة التالية."));
        faults.AddRange(ZeroGateAlarms(lit));
        PlcFaults = faults;
    }
    private readonly Dictionary<string, DesiredAlarm> _zeroGates = new();
    /// <summary>A material that is 0 in this batch must never open its gate/screw. The ladder skips it; if an output still comes on (manual button,
    /// stale weights in the PLC), say which one. Alarm only, latched until the batch ends; the program never stops the plant by itself.</summary>
    private IEnumerable<DesiredAlarm> ZeroGateAlarms(ISet<string> lit)
    {
        var batch = ProgramRun ? Order?.CurrentBatch : _panelBatch;
        if (batch is null || _sm.State is not (BatchState.Started or BatchState.Running or BatchState.Waiting)) { _zeroGates.Clear(); return _zeroGates.Values; }
        var kg = batch.AggregatesKg.Select((v, i) => (Key: "AGG" + (i + 1), Row: i, Kg: v))
            // a silo switched mid-batch feeds a silo the batch lists as 0, so cement is judged as one total
            .Concat(Enumerable.Range(0, 4).Select(i => (Key: "CEM" + (i + 1), Row: 4 + i, Kg: batch.CementKg.Sum())))
            .Append((Key: "WAT", Row: 8, Kg: batch.WaterKg)).Append((Key: "ADD", Row: 9, Kg: batch.AdditiveKg));
        foreach (var m in kg)
        {
            if (m.Kg > 0 || !OverweightGuard.OutputsOf(m.Key).Any(lit.Contains)) continue;
            var name = ProductionTable.Names[m.Row];
            _zeroGates[m.Key] = new("ZERO_GATE_" + m.Key, Severity.Critical, $"{name}: البوابة تعمل ووزنها في الخلطة صفر",
                $"خرج {name} فعّال في الـPLC مع أن المطلوب 0 كغ. أوقف التحميل من اللوحة وتأكد من مفتاح البوابة اليدوي ومن الوصفة.");
        }
        return _zeroGates.Values;
    }
    private static readonly string[] DischargeTags = { "MHAZIR", "MBOSALT" };
    /// <summary>PLC says weighing is done and waits for the PC discharge approval (MHAZIR 59.07 = 1 and D623 not yet 1).</summary>
    public bool DischargeReady { get; private set; }
    private bool _dischargeSent, _autoFailed;
    private void EvaluateDischarge(IReadOnlyDictionary<string, TagValue> live)
    {
        bool Fresh(string n) => live.TryGetValue(n, out var v) && v.Quality == SignalQuality.Fresh;
        if (!_connected || !DischargeTags.All(Fresh)) { DischargeReady = false; return; }
        bool haz = live["MHAZIR"].Value != 0;
        if (!haz) { _dischargeSent = false; _autoFailed = false; DischargeReady = false; return; }
        bool active = _sm.State is BatchState.Started or BatchState.Running or BatchState.Waiting or BatchState.Discharged;
        DischargeReady = active && live["MBOSALT"].Value != 1 && !_dischargeSent;
        if (DischargeReady && !_autoFailed && !_settings.GetBool("production.confirm_before_discharge") && !_held)
        {
            _dischargeSent = true; DischargeReady = false;
            _ = AutoApproveAsync();
        }
    }
    private async Task AutoApproveAsync()
    {
        var r = await SendAsync("APPROVE_DISCHARGE", interactive: false);
        if (r is null || r.Outcome is CommandOutcome.Rejected or CommandOutcome.Failed) { _autoFailed = true; _dischargeSent = false; }
    }
    public async Task ApproveDischargeAsync()
    {
        _dischargeSent = true; DischargeReady = false;
        var r = await SendAsync("APPROVE_DISCHARGE");
        if (r is null || r.Outcome is CommandOutcome.Rejected or CommandOutcome.Failed) _dischargeSent = false;
    }
    private static readonly string[] PrereqTags = { "ISYSOK", "IOTOMOD", "SEMIOTO", "MSYS1KV" };
    /// <summary>Hard PLC-side reason why a PC start would be ignored (empty = prerequisites satisfied or unknown).</summary>
    public string PlcPrereqBlock { get; private set; } = "";
    private void EvaluatePrereq(IReadOnlyDictionary<string, TagValue> live)
    {
        bool Fresh(string n) => live.TryGetValue(n, out var v) && v.Quality == SignalQuality.Fresh;
        bool On(string n) => live[n].Value != 0;
        if (!_connected || !PrereqTags.All(Fresh)) { PlcPrereqBlock = ""; return; }
        if (On("MSYS1KV")) PlcPrereqBlock = "الـPLC في وضع اللوحة (217.00 = ON): أوامر الحاسوب لا تُقبل، أعد وضع التحكم إلى الحاسوب من اللوحة";
        else if (!On("ISYSOK")) PlcPrereqBlock = "النظام غير جاهز (ISYSOK 64.00 = OFF): تحقق من الطوارئ والطاقة";
        else if (!On("IOTOMOD") && !On("SEMIOTO")) PlcPrereqBlock = "المفتاح ليس على الوضع الآلي (64.01 و97.02 = OFF)";
        else PlcPrereqBlock = "";
    }
    private string BuildStartBlockReason(BatchSignals s)
    {
        if (s.Quality != SignalQuality.Fresh) return "القراءة غير حديثة (" + s.Quality + ")";
        if (PlcPrereqBlock.Length > 0) return PlcPrereqBlock;
        if (_sm.State == BatchState.Idle && !_held) return "";
        var on = new List<string>();
        if (s.StartRequestWord != 0) on.Add("D576=" + s.StartRequestWord);
        if (s.HoldWord != 0) on.Add("D577=" + s.HoldWord);
        if (s.MStart) on.Add("59.01");
        if (s.MPlcBas) on.Add("59.02");
        if (s.MPlcBek) on.Add("59.03");
        if (s.MUrtBit) on.Add("59.04");
        if (s.MUrtSon) on.Add("59.00");
        return "الحالة " + _sm.State + " — إشارات PLC المفعّلة: " + (on.Count > 0 ? string.Join(" ", on) : "لا شيء");
    }
    public OverStatus? Over { get; private set; }
    public event Action<OverStatus>? OverweightRaised;
    public sealed record PauseResult(bool Sent, string Message, IReadOnlyList<string> StillOn);
    public PauseResult? LastPause { get; private set; }
    public void AcknowledgeOverweight() { _guard.Acknowledge(); Over = null; }
    private static bool IsLoadingOutput(string n) => (n.StartsWith("QAG") || n.StartsWith("QCM") || n.StartsWith("QSU") || n.StartsWith("QKT") || n.StartsWith("QWB")) && !n.EndsWith("KLAC");

    /// <summary>Sends ONE hold request (never re-sent), then checks the PLC outputs: loading outputs must go OFF. Not an emergency stop.</summary>
    public async Task<PauseResult> PauseAsync(string reason, bool interactive = true)
    {
        if (interactive) _excessHeld = false;   // the operator asked to wait: not ours to release
        if (_pauseBusy) return LastPause ?? new(false, "طلب إيقاف قيد التنفيذ", Array.Empty<string>());
        _pauseBusy = true;
        try
        {
            if (_held) return LastPause = new(true, "الـPLC في وضع الانتظار أصلاً.", Array.Empty<string>());
            var r = await SendAsync("HOLD_REQUEST", interactive);
            bool sent = r?.Outcome is CommandOutcome.Acknowledged or CommandOutcome.SentUnverified or CommandOutcome.TimeoutUnknown;
            if (!sent) return LastPause = new(false, "لم يُرسل طلب الانتظار: " + CommandMessage, Array.Empty<string>());
            long before = _outputReads;
            await Task.Delay(1600);
            if (_outputReads == before && _link is not null && await _pollGate.WaitAsync(4000)) { try { await RefreshAsync(); } finally { _pollGate.Release(); } }
            // "not in the lit list" proves nothing unless the outputs were read again AFTER the request.
            bool verified = _connected && _outputReads > before;
            var still = verified ? _lastLit.Where(IsLoadingOutput).OrderBy(x => x).ToList() : new List<string> { "غير مؤكد — لم تُقرأ الخرجات بعد الطلب" };
            string msg = (r!.Outcome == CommandOutcome.TimeoutUnknown ? "طلب الانتظار: نتيجة غير معروفة (لم يُعد الإرسال). " : "أُرسل طلب الانتظار (D577=1). ")
                + (!verified ? "تعذّر التحقق من إيقاف التحميل (لا قراءة بعد الطلب): راقب المجبل واستعمل زر الطوارئ الفعلي." : still.Count == 0 ? "خرجات التحميل مطفأة في الـPLC." : "تحذير: ما زالت هذه الخرجات تعمل: " + string.Join("، ", still) + " — استعمل زر الطوارئ الفعلي إن استمر التحميل.");
            return LastPause = new(true, msg + " [" + reason + "]", still);
        }
        finally { _pauseBusy = false; }
    }

    /// <summary>Resume exactly where the ladder paused: MBEKCOZ=1 clears the hold; the ladder's step flags are kept (it does not restart the batch).</summary>
    public async Task<string> ResumeAsync()
    {
        if (_releasing) return "طلب المتابعة قيد التنفيذ.";
        if (_compensating) return CommandMessage = "التعويض قيد التنفيذ؛ انتظر نتيجته قبل المتابعة.";
        try
        {   // a result nobody confirmed: pressing again is not a review. Stop and protection are not held by this.
            if (PendingReview() is { } open)
            {
                if (ConfirmCompensationReview?.Invoke(open) != true)
                    return CommandMessage = "⚠ نتيجة تعويض هذا التشغيل مجهولة ولن يُعاد إرساله. راجع تقرير التعويضات ووزن المادة، ثم أكّد المراجعة ليُسمح بالمتابعة.";
                _store.MarkCompensationReviewed(open.OperationId, LoginName ?? "");
            }
        }
        catch (Microsoft.Data.Sqlite.SqliteException ex) { return CommandMessage = "تعذر فحص حالة التعويض؛ لم يُرسل طلب المتابعة: " + ex.Message; }
        _releasing = true;
        try { return await ReleaseOnceAsync(); }
        finally { _releasing = false; }
    }

    /// <summary>Sent is not done: the hold is read again, after the request, and only that reading says it is gone.</summary>
    private async Task<string> ReleaseOnceAsync()
    {
        var r = await SendAsync("HOLD_RELEASE_REQUEST");
        if (r is null || r.Outcome is not (CommandOutcome.Acknowledged or CommandOutcome.SentUnverified or CommandOutcome.TimeoutUnknown)) return CommandMessage;
        bool? held = null;
        for (int attempt = 0; attempt < 3 && held != false; attempt++) { await Task.Delay(attempt == 0 ? 1600 : 700); held = await ReadHeldAsync(); }
        _guard.Acknowledge(); Over = null;
        if (held is null) return "أُرسل طلب المتابعة، لكن لا قراءة من الـPLC للتأكد — راجع اللوحة. لم يُعد الإرسال.";
        _held = held.Value;
        if (held.Value) return "أُرسل طلب المتابعة لكن الـPLC ما زال في وضع الانتظار — راجع اللوحة.";
        _excessHeld = false; ExcessHoldState = HoldState.None;   // released for certain: a later hold is someone else's
        return "عاد الـPLC من الانتظار ويتابع الخلطة من حيث توقفت.";
    }

    private bool _releasing;
    /// <summary>The hold word and bit read now; null when they could not be read.</summary>
    private async Task<bool?> ReadHeldAsync()
    {
        try
        {
            var v = await _liveReader.ReadAsync(new[] { "MURTBEK", "MPLCBEK" });
            if (!v.TryGetValue("MURTBEK", out var w) || !v.TryGetValue("MPLCBEK", out var b) || w.Quality != SignalQuality.Fresh || b.Quality != SignalQuality.Fresh) return null;
            return w.Value != 0 || b.Value != 0;
        }
        catch (Exception ex) when (ex is HostLinkException or TimeoutException or System.IO.IOException or InvalidOperationException) { return null; }
    }

    private readonly PlantHealthEvaluator _health = new();
    /// <summary>Set by the UI while the live diagnostics page is open: adds the health tags to the (already block-read) cycle.</summary>
    public bool DiagnosticsActive { get; set; }
    private bool WantHealth => DiagnosticsActive || _settings.GetBool("notify.health_alarms");
    public HealthReport? Health { get; private set; }
    public ProductionTable? Table { get; private set; }
    /// <summary>Recipe shown on the table when no customer order is running (per 1 m³).</summary>
    public RecipeForm? IdleRecipe { get; set; }
    private readonly Dictionary<string, decimal> _orderDone = new();
    private readonly List<(decimal M3, double Seconds)> _orderBatches = new();
    // What the PLC has confirmed as dropped into the mixer, per run (key = the run's first batch number). Independent of when/whether the batch is recorded:
    // a batch closed by «إعادة البدء» after its materials reached the mixer still counts.
    private readonly Dictionary<int, decimal> _inMixer = new(); private int _loadingSeen;

    private decimal _liveM3;
    /// <summary>The part of the order already on the scales or past them, so the produced number moves while the material is weighed. Computed from the readings
    /// already made (no extra PLC traffic). Only while a run of this order is loading, never past that run's batches, and it never steps back. 0 otherwise.</summary>
    private decimal LiveProducedM3(ActiveOrder o, ProductionTable t, IReadOnlyDictionary<string, decimal> m, IReadOnlyDictionary<string, decimal> cum, bool addLive, Func<string, bool> on, bool stale)
    {
        if (_sm.State is not (BatchState.Started or BatchState.Running or BatchState.Waiting)) return _liveM3 = 0;
        if (stale || t.BatchRequired <= 0) return _liveM3;   // the finished-weight words may still hold the previous batch
        bool Filling(string key) => key switch
        {
            "WAT" => on("QSU11AC") || on("QSU12AC") || on("QSU21AC") || on("QSU22AC"),
            "ADD" => on("QKT1ST") || on("QKT2ST"),
            _ when key.StartsWith("AGG", StringComparison.Ordinal) => on($"QAG{key[3]}1AC") || on($"QAG{key[3]}2AC"),
            _ => on($"QCM{key[3]}ST")
        };
        // a multi-cycle run: the ladder's totals hold the finished items, so only what is filling right now is added to them
        decimal weighed = ProductionTable.Keys.Sum(k => cum.GetValueOrDefault(k) + (addLive || Filling(k) ? m.GetValueOrDefault(k) : 0));
        decimal cap = (o.CurrentNo - 1 + Math.Max(1, o.RunCycles)) * o.Split.VolumeM3;
        return _liveM3 = Math.Max(_liveM3, Math.Min(cap, Math.Round(weighed / t.BatchRequired * o.Split.VolumeM3, 2)));
    }
    private decimal InMixerM3(ActiveOrder o)
    {
        if (_sm.State is BatchState.Started or BatchState.Running or BatchState.Waiting) _loadingSeen = o.CurrentNo;
        if (_loadingSeen == o.CurrentNo && _sm.State != BatchState.Idle)   // never read the previous run's finished flags/counter as this one's
        {
            bool all = _sm.State is BatchState.Ended or BatchState.Completed or BatchState.Discharged;   // MURTSON: the last cycle is in the mixer
            int done = all ? o.RunCycles : o.RunCycles > 1 ? Math.Clamp(_mxper - 1, 0, o.RunCycles) : 0;
            decimal m3 = done * o.Split.VolumeM3;
            if (m3 > _inMixer.GetValueOrDefault(o.CurrentNo)) _inMixer[o.CurrentNo] = m3;
        }
        return Math.Max(_inMixer.Values.Sum(), _orderBatches.Sum(b => b.M3));
    }
    public event Action<ConsumptionRecord>? BatchRecorded;
    public ConsumptionRecord? LastConsumption { get; private set; }
    /// <summary>A batch this program started is not finished yet; any other run comes from the PLC panel.</summary>
    private bool ProgramRun => Order is { CurrentBatch: not null } o && o.Started > o.Completed;
    private bool PanelRun => !ProgramRun && _sm.State is BatchState.Started or BatchState.Running or BatchState.Waiting;
    // The weights the PLC itself is working to (D16..D28): the only targets a panel run has.
    private static readonly string[] TargetTags = { "SAG1IST", "SAG2IST", "SAG3IST", "SAG4IST", "SCM1IST", "SCM2IST", "SCM3IST", "SCM4IST", "SSU1IST", "SKT1IST" };
    private RecipeForm? _panelBatch;
    private bool _panelRead;
    private RecipeForm? PanelTargets(IReadOnlyDictionary<string, TagValue> live)
    {
        if (!TargetTags.All(t => live.TryGetValue(t, out var v) && v.Quality == SignalQuality.Fresh)) return _panelBatch;
        _panelRead = true;
        var p = RecipeDownloadPlan.ParamsFrom(_settings);
        decimal Kg(string tag)
        {
            var kind = WeightScale.KindOf(tag.Replace("SAG", "AG").Replace("SCM", "CM").Replace("SSU", "SU").Replace("SKT", "KT"));
            decimal units = live[tag].Value;
            return p.Gains is { } g && g.ToUnits(kind, 1000) is not null ? g.ToKg(kind, units) : units / Math.Max(1, p.Scale);
        }
        var kg = TargetTags.Select(Kg).ToArray();
        return kg.All(x => x == 0) ? null : new RecipeForm(0, 0, "لوحة", "لوحة", kg[..4], kg[4..8], kg[8], 0, kg[9]);
    }
    private void BuildGuardTargets(IReadOnlyDictionary<string, TagValue> live)
    {
        if (!PanelRun || !_settings.GetBool("safety.guard_panel_runs")) { _panelBatch = null; _panelRead = false; return; }
        _panelBatch = PanelTargets(live);
    }
    private BatchContext? CurrentContext()
    {
        var o = Order; if (!ProgramRun || o?.CurrentBatch is not { } b) return null;   // a panel run is never booked to an old order
        return new BatchContext(o.RowId, o.CurrentNo, (o.Recipe.Code + " " + o.Recipe.Name).Trim(), o.Split.VolumeM3, o.Order.Customer, o.Order.Site, o.Order.Truck, o.Order.Driver, o.Order.OrderNo, b.AggregatesKg, b.CementKg, b.WaterKg, b.AdditiveKg, o.RunCycles);
    }
    /// <summary>Number of batches and first batch number of the run announced by the last <see cref="BatchRecorded"/> (cycles &gt; 1 = a multi-cycle run, announced once).</summary>
    public int LastRunCycles { get; private set; } = 1;
    public int LastRunFirst { get; private set; }
    /// <summary>How the run just finished was stored: set before <see cref="BatchRecorded"/> is raised.</summary>
    public RunSummary LastRun { get; private set; } = new(Array.Empty<int>(), Array.Empty<int>(), "");
    private void PersistRun(IReadOnlyList<ConsumptionRecord> recs)
    {
        if (recs.Count == 0) return;
        _topKg.Clear();   // these weights now count in the order's own total: not twice
        if (_orderStart is not null) _orderEnd = recs.Max(r => r.EndedUtc ?? r.StartedUtc);
        _times = Times(null, recs.Select(r => Math.Max(0, ((r.EndedUtc ?? r.StartedUtc) - r.StartedUtc).TotalSeconds)).ToList(), false);
        bool journaled = false;
        if (Recovery is not null)
            try
            {
                foreach (var r in recs) Recovery.Save(Recovery.UnsavedPath(r), r);
                journaled = true;
                Recovery.Delete(Recovery.InflightPath);   // the journal holds more than the checkpoint did
            }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException) { Propeton.Infrastructure.Diagnostics.ApplicationFailureLog.Write("RUN_JOURNAL", ex); }
        // without a journal the checkpoint goes only when every batch is in the database
        void DropCheckpoint(int saved) { if (!journaled && saved == recs.Count) Recovery?.Delete(Recovery.InflightPath); }
        _lastRunKey = recs[0].RunKey;
        if (recs.Count == 1)
        {
            int no = recs[0].BatchNo;
            LastRunCycles = 1; LastRunFirst = no; LastRun = new(new[] { no }, Array.Empty<int>(), recs[0].Status);   // read by BatchRecorded, raised inside Persist
            var one = Persist(recs[0]);
            if (one == SaveOutcome.Failed) LastRun = LastRun with { Saved = Array.Empty<int>(), Pending = new[] { no } };
            if (one == SaveOutcome.Conflict) { LastRun = LastRun with { Saved = Array.Empty<int>(), Conflicts = new[] { no } }; CommandMessage = "⚠ " + LastRun.Describe(); }
            DropCheckpoint(one == SaveOutcome.Failed ? 0 : 1); return;
        }
        // A multi-cycle run is stored as one row per batch (reports/forecasts unchanged) but announced to the operator ONCE.
        var stored = new List<ConsumptionRecord>(); var pending = new List<int>(); var conflicts = new List<int>();
        foreach (var r in recs)
        {
            var result = Persist(r, announce: false);
            if (result == SaveOutcome.Conflict) conflicts.Add(r.BatchNo);   // its data is in the audit: nothing to retry
            else if (result != SaveOutcome.Failed && LastConsumption is { } lc && lc.BatchNo == r.BatchNo) stored.Add(lc);
            else pending.Add(r.BatchNo);
        }
        DropCheckpoint(stored.Count + conflicts.Count);
        LastRun = new(stored.Select(x => x.BatchNo).ToArray(), pending.ToArray(), stored.Count == 0 ? "" : ConsumptionRecorder.Combine(stored).Status) { Conflicts = conflicts.ToArray() };
        if (stored.Count == 0) { CommandMessage = "⚠ " + LastRun.Describe(); return; }
        LastRunCycles = stored.Count; LastRunFirst = stored[0].BatchNo;
        var sum = ConsumptionRecorder.Combine(stored) with { DbId = stored[^1].DbId };
        BatchRecorded?.Invoke(sum);
        if (LastRun.IsPartial) CommandMessage = "⚠ " + LastRun.Describe();
        if (recs.Any(x => x.Status.EndsWith("_MULTI", StringComparison.Ordinal)) && Order is { } o && recs[0].LiveBatchId == o.RowId)
        {
            o.Interrupted = stored[^1];
            CommandMessage = "توقفت الطلبية أثناء تشغيل متعدد الخلطات: حُفظ ما نزل فعلاً، ولا يُعاد تغذيته كخلطة واحدة. ألغِ الطلبية وابدأ طلبية جديدة بالكمية المتبقية.";
        }
    }

    /// <summary>After a completed batch, nudges each aggregate's fine-weigh value (recipe.fine_kg.agN) toward (baseline + this batch's overshoot). Bounded and pure (WeightAutoTune). Aggregates only.</summary>
    private void AutoTuneFine(ConsumptionRecord rec)
    {
        if (!_settings.GetBool("weighing.auto_fine_tune")) return;
        foreach (var it in rec.Items)
        {
            if (it.Group != "AGG" || it.TargetKg is not { } tgt || tgt <= 0) continue;
            var parts = it.Material.Split(' '); if (parts.Length == 0 || !int.TryParse(parts[^1], out var n) || n is < 1 or > 6) continue;
            // the batch after a manual compensation is short on purpose
            if (rec.LiveBatchId is { } order && _store.IsCompensationTarget(order, rec.BatchNo, n)) continue;
            var key = RecipeDownloadPlan.FineKey(n);
            int cur = _settings.GetInt(key);
            int next = WeightAutoTune.NextFine(cur, it.ActualKg - tgt, tgt);
            if (next != cur) { try { _settings.Set(key, next.ToString(System.Globalization.CultureInfo.InvariantCulture)); } catch { } }
        }
    }

    private bool _unsaved; private long _unsavedTriedAt;
    /// <summary>True while a finished batch exists only in a file.</summary>
    public bool HasUnsavedConsumption => _unsaved;
    private bool BlockedByUnsaved => _unsaved && _settings.GetBool("safety.hold_next_until_saved");
    /// <summary>Tries the records the database refused, now.</summary>
    public void RestoreRecoveryRetryOnly() => RetryUnsaved(true);
    private void RetryUnsaved(bool now = false)
    {
        if (Recovery is null || (!now && (!_unsaved || Environment.TickCount64 - _unsavedTriedAt < 10_000))) return;
        _unsavedTriedAt = Environment.TickCount64;
        foreach (var f in Recovery.Unsaved) if (Recovery.Load(f) is { } r) NoteRetried(r, Persist(r, retry: true));
        _unsaved = Recovery.Unsaved.Count > 0;
    }
    private string? _lastRunKey;
    /// <summary>A batch of the last run that was waiting is now stored (or found to contradict the books): the summary says so.</summary>
    private void NoteRetried(ConsumptionRecord r, SaveOutcome result)
    {
        if (result == SaveOutcome.Failed) return;
        if (r.RunKey == _lastRunKey && LastRun.Pending.Contains(r.BatchNo))
            LastRun = result == SaveOutcome.Conflict
                ? LastRun with { Pending = LastRun.Pending.Where(n => n != r.BatchNo).ToArray(), Conflicts = LastRun.Conflicts.Append(r.BatchNo).ToArray() }
                : LastRun with { Pending = LastRun.Pending.Where(n => n != r.BatchNo).ToArray(), Saved = LastRun.Saved.Append(r.BatchNo).Order().ToArray() };
        if (LastRun.Conflicts.Count > 0) CommandMessage = "⚠ " + LastRun.Describe();   // a later success never covers an open contradiction
    }
    /// <summary>What happened to the record; Failed = not in the database yet. A retry of an old record never touches the checkpoint of the run going on now.</summary>
    private SaveOutcome Persist(ConsumptionRecord? rec, bool announce = true, bool retry = false)
    {
        if (rec is null) return SaveOutcome.Failed;
        SaveOutcome? done = null;
        try
        {
            int id;
            SaveOutcome outcome;
            try { long started = Propeton.Infrastructure.Diagnostics.PerfStats.Now; id = _store.StoreBatch(rec, out outcome); Propeton.Infrastructure.Diagnostics.PerfStats.Add(Propeton.Infrastructure.Diagnostics.PerfStats.Save, Propeton.Infrastructure.Diagnostics.PerfStats.MsSince(started)); }
            catch (Exception ex) when (Recovery is not null)
            {
                Recovery.Save(Recovery.UnsavedPath(rec), rec);   // nothing is lost: retried until the database accepts it (a failure here is reported below)
                _unsaved = true; CommandMessage = "تعذر حفظ استهلاك الصبّة " + rec.BatchNo + " (حُفظ في ملف وسيُعاد المحاولة): " + ex.Message;
                return SaveOutcome.Failed;
            }
            done = outcome;
            Recovery?.Delete(Recovery.UnsavedPath(rec));
            if (outcome is SaveOutcome.KeptExisting or SaveOutcome.Conflict)
            {   // the stored record stands: this one is not shown as made, offered for completion or counted
                if (outcome == SaveOutcome.Conflict) CommandMessage = "⚠ " + new RunSummary(Array.Empty<int>(), Array.Empty<int>(), "") { Conflicts = new[] { rec.BatchNo } }.Describe();
                LastConsumption = _store.LoadConsumptionById(id) ?? LastConsumption;
                return outcome;
            }
            LastConsumption = rec with { DbId = id };
            if (outcome == SaveOutcome.Updated && Order is { } u && rec.LiveBatchId == u.RowId) RebuildOrderTotals(u);
            if (outcome == SaveOutcome.Inserted && Order is { } o && rec.LiveBatchId == o.RowId)
            {
                foreach (var it in rec.Items) if (ProductionTable.KeyOf(it) is { } k) _orderDone[k] = (_orderDone.TryGetValue(k, out var x) ? x : 0) + it.ActualKg;
                if (rec.EndedUtc is { } e && rec.Status.StartsWith("COMPLETE", StringComparison.Ordinal))
                {
                    _orderBatches.Add((rec.VolumeM3, (e - rec.StartedUtc).TotalSeconds));
                    if (rec.Status == "COMPLETE") AutoTuneFine(rec);   // an allow-list: estimated, unwatched or cut-short weights teach nothing
                }
            }
            // produced, also when the record was already stored before a restart; what is booked was settled with the record
            if (Order is { } made && rec.LiveBatchId == made.RowId && rec.EndedUtc is not null && rec.Status.StartsWith("COMPLETE", StringComparison.Ordinal))
                made.Completed = Math.Max(made.Completed, rec.BatchNo);
            if (rec.Status == ConsumptionRecorder.Unwatched) CommandMessage = "⚠ لم يقرأ البرنامج الميزان أثناء جزء من التشغيل: كميات هذه الخلطات المسجلة أقل من الحقيقة. راجع المخزون يدوياً.";
            // a record stored late says so quietly: the run was announced (or reported unsaved) when it ended
            if (retry) { if (Recovery?.Unsaved.Count == 0) CommandMessage = $"✓ حُفظت الخلطة {rec.BatchNo} بعد إعادة المحاولة؛ لا سجلات معلّقة."; }
            else if (announce) BatchRecorded?.Invoke(LastConsumption);
            if (BatchRecovery.IsInterrupted(rec))
            {
                if (!retry) Recovery?.Delete(Recovery.InflightPath);
                if (LastConsumption is { } lc && BatchRecovery.Plan(lc, out _) is not null)
                {
                    PendingRecovery = lc; try { Recovery?.Save(Recovery.PendingPath, lc); } catch (IOException) { }
                    if (Order is { } oi && lc.LiveBatchId == oi.RowId) oi.Interrupted = lc;
                    BatchInterrupted?.Invoke(lc);
                }
            }
        }
        catch (Exception ex) { CommandMessage = "تعذر حفظ استهلاك الصبّة: " + ex.Message; return done ?? SaveOutcome.Failed; }   // stored is stored, whatever failed after
        return done ?? SaveOutcome.Failed;
    }
    private readonly Dictionary<string, StageState> _stages = StageMap.All.ToDictionary(x => x.Id, _ => StageState.Waiting);
    private BatchState _prevState = BatchState.Idle;

    /// <summary>Latches per-stage progress for the current batch: Waiting → Active (output on) → Done (was active, now off). Reset when a batch starts or returns to Idle.</summary>
    private HashSet<string> UpdateStages(IReadOnlyDictionary<string, TagValue> vals)
    {
        var lit = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var n in StageMap.AllBits) if (vals.TryGetValue(n, out var v) && v.Quality == SignalQuality.Fresh && v.Value != 0) lit.Add(n);
        if (_sm.State == BatchState.StartRequested && _prevState != BatchState.StartRequested)
            foreach (var k in _stages.Keys.ToList()) _stages[k] = StageState.Waiting;
        _prevState = _sm.State;
        foreach (var st in StageMap.All)
        {
            bool on = st.Bits.Any(lit.Contains);
            _stages[st.Id] = on ? StageState.Active : _stages[st.Id] == StageState.Active ? StageState.Done : _stages[st.Id];
        }
        return lit;
    }
    public void ResetStages() { foreach (var k in _stages.Keys.ToList()) _stages[k] = StageState.Waiting; }

    /// <summary>Analog input unit CJ1W-AD081 (CIO 2001-2008 values, CIO 2009 disconnection bits) — read only, one frame. Addresses from the PLC IO table (iotaple.pdf).</summary>
    private async Task<IReadOnlyList<AnalogChannel>?> ReadAnalogAsync()
    {
        try
        {
            if (_link is null) return null;
            var w = await _link.Reader.ReadRawAsync(HostLinkArea.Cio, 2001, 9);
            return Enumerable.Range(0, 8).Select(i => new AnalogChannel(i + 1, (short)w[i], ((w[8] >> i) & 1) != 0)).ToList();
        }
        catch (Exception ex) when (ex is HostLinkException or TimeoutException or System.IO.IOException or InvalidOperationException or ArgumentOutOfRangeException) { return null; }
    }

    private readonly Dictionary<string, int> _gated = new();   // item each scale weighed last
    private readonly Dictionary<string, (decimal Kg, string Context)> _lastGood = new();
    private int[] _scaleCycleNow = new int[4];
    /// <summary>What a kept reading belongs to. A scale may weigh ahead of the mixer, so each has its own cycle.</summary>
    private string ScaleContext(int scale) => $"{Order?.RowId}|{Order?.CurrentNo}|{_scaleCycleNow[scale]}|{_recorder.StartedAt?.UtcTicks}";
    private static int ScaleOf(string tag) => (int)WeightScale.KindOf(tag);
    private static readonly string[] ScaleNames = { "الركام", "السمنت", "الماء", "المضاف" };
    private readonly long[] _scaleAt = new long[4]; private readonly int[] _scaleShown = new int[4];
    /// <summary>Milliseconds that date the scale readings; replaced by tests.</summary>
    public Func<long> ScaleClock { get; set; } = () => Environment.TickCount64;
    /// <summary>The computer's clock, which stamps the samples; replaced by tests.</summary>
    public Func<DateTimeOffset> ScaleWallClock { get; set; } = () => DateTimeOffset.UtcNow;
    private TimeSpan? _scaleWallOffset;
    private static readonly TimeSpan ClockSlack = TimeSpan.FromSeconds(2);
    /// <summary>The monotonic clock cannot be set, the computer's clock can. Only a change between the two proves it was moved: the kept
    /// stamps are then moved by the same step, so old and new samples keep their order.</summary>
    private DateTimeOffset FollowWallClock(long mono)
    {
        var wall = ScaleWallClock(); var offset = wall - DateTimeOffset.UnixEpoch - TimeSpan.FromMilliseconds(mono);
        if (_scaleWallOffset is not { } before) _scaleWallOffset = offset;
        else if ((offset - before).Duration() > ClockSlack)
        {
            for (int i = 0; i < _scaleStamp.Length; i++) if (_scaleStamp[i] != default) _scaleStamp[i] += offset - before;
            _scaleWallOffset = offset;
        }
        return wall;
    }
    /// <summary>Scales on screen that show an older reading, with its age; empty when all are live.</summary>
    public string StaleScales { get; private set; } = "";
    private (int Agg, int Cem, int Wat, int AddG, int Unavailable) HoldScales((int Agg, int Cem, int Wat, int AddG) w, IReadOnlyDictionary<string, TagValue> live)
    {
        int[] v = { w.Agg, w.Cem, w.Wat, w.AddG }; var old = new List<string>(); long now = ScaleClock(); int unavailable = 0, held = 0;
        var wall = FollowWallClock(now);
        string[] custom = { "plc.tag.agg_weight", "plc.tag.cement_weight", "plc.tag.water_weight", "plc.tag.additive_weight" };
        for (int i = 0; i < 4; i++)
        {
            var named = _settings.Get(custom[i]).Trim(); var source = named.Length > 0 ? named : StageMap.LiveScale[i];   // the word the number really comes from
            var context = source + "|" + ScaleContext(i);
            bool known = _scaleAt[i] != 0 && _scaleContext[i] == context;
            if (live.TryGetValue(source, out var x) && x.Quality == SignalQuality.Fresh)
            {
                // Age is that of the sample, not of the drawing. An older sample never replaces a newer one, however much older;
                // one stamped ahead of the clock was taken before the clock was set back and is not trusted over what is shown.
                if (!known || x.TimestampUtc > _scaleStamp[i] && x.TimestampUtc <= wall + ClockSlack)
                { long at = Propeton.Infrastructure.Diagnostics.PerfStats.Now; if (_scaleSeen[i] != 0 && _connected) Propeton.Infrastructure.Diagnostics.PerfStats.Add(Propeton.Infrastructure.Diagnostics.PerfStats.ScaleGap[i], Propeton.Infrastructure.Diagnostics.PerfStats.MsSince(_scaleSeen[i])); _scaleSeen[i] = at; _scaleStamp[i] = x.TimestampUtc <= wall + ClockSlack ? x.TimestampUtc : wall; _scaleShown[i] = v[i]; _scaleAt[i] = now; _scaleContext[i] = context; }
                else
                {   // the same answer drawn again, or an older one: the newest reading stays, and grows old
                    v[i] = _scaleShown[i];
                    if (now - _scaleAt[i] >= 3000) { held |= 1 << i; old.Add($"{ScaleNames[i]} منذ {(now - _scaleAt[i]) / 1000} ث"); }
                }
            }
            else if (known) { v[i] = _scaleShown[i]; held |= 1 << i; old.Add($"{ScaleNames[i]} منذ {(now - _scaleAt[i]) / 1000} ث"); }
            else if (_connected) { unavailable |= 1 << i; old.Add(ScaleNames[i] + " غير متاح"); }
        }
        StaleScales = string.Join("، ", old);
        _oldScales = held;
        return (v[0], v[1], v[2], v[3], unavailable);
    }
    private readonly string[] _scaleContext = new string[4]; private int _oldScales; private readonly long[] _scaleSeen = new long[4]; private readonly DateTimeOffset[] _scaleStamp = new DateTimeOffset[4];
    private ProductionTable BuildTable(IReadOnlyDictionary<string, TagValue> live, int div)
    {
        var ws = _scale ?? WeightScale.Legacy(div);
        BuildGuardTargets(live);
        var missing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        decimal W(string tag)
        {
            var context = ScaleContext(ScaleOf(tag));
            if (live.TryGetValue(tag, out var v) && v.Quality == SignalQuality.Fresh)
            { var kg = ws.ToKg(WeightScale.KindOf(tag), Math.Max(0, (int)(short)(ushort)v.Value)); _lastGood[tag] = (kg, context); return kg; }
            if (_lastGood.TryGetValue(tag, out var kept) && kept.Context == context) return kept.Kg;   // same batch: shown only
            missing.Add(tag); return 0;
        }
        bool On(string bit) => live.TryGetValue(bit, out var v) && v.Quality == SignalQuality.Fresh && v.Value != 0;
        NoteFeeding(On);
        var m = ProductionTable.Measure(W, On, _gated, _sm.State is not (BatchState.Idle or BatchState.UnknownUntilReconciled));
        bool anyOut = Enumerable.Range(1, 4).Any(k => On($"QAG{k}1AC") || On($"QAG{k}2AC") || On($"QCM{k}ST")) || On("QSU11AC") || On("QSU12AC") || On("QSU21AC") || On("QSU22AC") || On("QKT1ST") || On("QKT2ST");
        bool stale = _sm.State is BatchState.StartRequested or BatchState.Started && !anyOut && m.Values.Any(v => v > 0);
        var o = Order; double sec = _orderBatches.Sum(b => b.Seconds);
        decimal rate = sec > 0 ? Math.Round(_orderBatches.Sum(b => b.M3) / (decimal)(sec / 3600.0), 2) : 0;
        if (o is not null && !PanelRun)
        {
            // Multi-cycle run: the counter follows the PLC's own cycle counter (1,2,3…) and the cumulative column follows the ladder's run totals.
            int cur = o.CurrentNo; IReadOnlyDictionary<string, decimal> cum = _orderDone; bool addLive = _recorder.Active;
            if (o.RunCycles > 1)
            {
                if (_mxper > 0) cur = o.CurrentNo + Math.Clamp(_mxper - 1, 0, o.RunCycles - 1);
                if (_topKg.Count > 0) { var dd = new Dictionary<string, decimal>(_orderDone); foreach (var kv in _topKg) dd[kv.Key] = (dd.TryGetValue(kv.Key, out var x0) ? x0 : 0) + kv.Value; cum = dd; addLive = false; }
            }
            decimal produced = InMixerM3(o);
            // the PLC counters restart at 1 on every START and end one above the run's cycle count
            var scy = _scaleCyc is null || _sm.State == BatchState.Idle ? null : _scaleCyc.Select(c => c <= 0 ? 0 : o.CurrentNo + Math.Min(c, Math.Max(1, o.RunCycles)) - 1).ToArray();
            var table = ProductionTable.Build(o.CurrentBatch, o.Split.VolumeM3, o.Order.QuantityM3, cur, o.Split.Count, true, m, cum, addLive, rate);
            produced = Math.Max(produced, LiveProducedM3(o, table, m, cum, addLive, On, stale));
            return table with { Unavailable = UnavailableRows(missing), ProducedM3 = Math.Min(produced, o.Order.QuantityM3), MaybeStale = stale, Comp = _comp, Times = _times, ScaleCycles = scy };
        }
        return ProductionTable.Build(_panelBatch ?? (PanelRun ? null : IdleRecipe), 1, 1, 0, 1, false, m, new Dictionary<string, decimal>(), true, 0) with { Unavailable = UnavailableRows(missing), MaybeStale = stale, Comp = _comp, Times = _times, ScaleCycles = _sm.State == BatchState.Idle ? null : _scaleCyc };
    }

    /// <summary>Table rows fed by a word that is missing: the live weight and the tare of a scale, or an item's finished weight.</summary>
    private static IReadOnlySet<string> UnavailableRows(HashSet<string> missing)
    {
        var rows = new HashSet<string>();
        void Rows(int scale, string[] words, string[] live, params string[] keys)
        {
            bool net = live.Any(missing.Contains);
            for (int i = 0; i < keys.Length; i++) if (net || (i < words.Length && missing.Contains(words[i]))) rows.Add(keys[i]);
        }
        Rows(0, StageMap.AggWeights, new[] { "AGR1LCR", "AG1DARA" }, "AGG1", "AGG2", "AGG3", "AGG4");
        Rows(1, StageMap.CemWeights, new[] { "CMLCR", "DARACM1" }, "CEM1", "CEM2", "CEM3", "CEM4");
        if (StageMap.WatWeights.Concat(new[] { "SU1LCR", "DARASU1" }).Any(missing.Contains)) rows.Add("WAT");
        if (StageMap.AddWeights.Concat(new[] { "KT1LCR", "DARAKT1" }).Any(missing.Contains)) rows.Add("ADD");
        return rows;
    }
    private CompInfo? _comp;
    // ---- batch timing: start of the batch -> its end. A multi-cycle run is cut at the PLC's cycle counter (MXPER), so each number is the time that batch added to the run. ----
    private TimesInfo? _times; private DateTimeOffset _tStart; private int _tMx; private bool _tWasActive; private readonly List<double> _tDone = new();
    private void UpdateTimes()
    {
        var now = DateTimeOffset.UtcNow;
        if (!_recorder.Active) { _tWasActive = false; if (_times is { Running: true }) _times = Times(null, _tDone.ToList(), false); return; }
        if (!_tWasActive) { _tWasActive = true; _tDone.Clear(); _tStart = _recorder.StartedAt ?? now; _tMx = Math.Max(1, _mxper);
            // the order clock starts with its first batch; a panel run after a finished order has none
            _orderStart = Order is { } po && po.Completed < po.Split.Count ? _orderStart ?? _tStart : null; _orderEnd = null;
        }
        if (Order is { RunCycles: > 1 } && _mxper > _tMx)
        {
            while (_tMx < _mxper) { _tDone.Add(Math.Max(0, (now - _tStart).TotalSeconds)); _tStart = now; _tMx++; }
        }
        _times = Times(_tStart, _tDone.ToList(), true);
    }
    private DateTimeOffset? _orderStart, _orderEnd;
    private TimesInfo Times(DateTimeOffset? current, IReadOnlyList<double> done, bool running) => new(current, done, running) { OrderStart = _orderStart, OrderEnd = _orderEnd };
    /// <summary>Reads the ladder's between-batch compensation (read only). Null when the words are not all fresh, so the screen shows nothing instead of a guess.</summary>
    private CompInfo? BuildComp(IReadOnlyDictionary<string, TagValue> live)
    {
        if (!_connected || !StageMap.CompTags.All(t => live.TryGetValue(t, out var v) && v.Quality == SignalQuality.Fresh)) return null;
        var ws = _scale ?? WeightScale.Legacy(Math.Max(1, _settings.GetInt("plc.weight_divisor")));
        decimal Kg(string t) => ws.ToKg(WeightScale.KindOf(t), (short)(ushort)live[t].Value);
        CompRow Row(string name, string p, int n) => new(name, Enumerable.Range(1, n).Sum(k => Kg($"{p}{k}HATA")), Enumerable.Range(1, n).Sum(k => Kg($"{p}{k}INC")), Enumerable.Range(1, n).Sum(k => Kg($"{p}{k}TARD")));
        int P(string t) => (short)(ushort)live[t].Value;
        string Co(string name, string p) => $"{name} ÷{P(p + "HTBOL")} ×{P(p + "HTCRP")}";
        return new CompInfo(new[] { Row("ركام", "AG", 4), Row("سمنت", "CM", 4), Row("ماء", "SU", 2), Row("مضاف", "KT", 2) },
            "معاملات الـPLC (الفرق ÷ أ × ب): " + string.Join(" — ", Co("ركام", "AG"), Co("سمنت", "CM"), Co("ماء", "SU"), Co("مضاف", "KT")));
    }

    // ---- cement stall watch and silo change while weighing ----
    private readonly CementFlowWatch _cementFlow = new();
    /// <summary>A cement screw runs but the scale does not rise: the UI opens the silo-change window.</summary>
    public event Action<CementStall>? CementStalled;
    /// <summary>Weights were re-read in the middle of a long full read; the screen should redraw them now.</summary>
    public event Action? WeightsRefreshed;
    private void WatchCement(IReadOnlySet<string> lit, decimal cementKg)
    {
        int screw = Enumerable.Range(1, 4).FirstOrDefault(n => lit.Contains($"QCM{n}ST"));
        var stall = _cementFlow.Observe(screw, cementKg, DateTimeOffset.UtcNow, TimeSpan.FromSeconds(_settings.GetInt("safety.cement_stall_seconds")), _settings.GetInt("safety.cement_stall_kg"));
        if (stall is not null) CementStalled?.Invoke(stall);
    }

    /// <summary>The operator picked another silo. During a run the PLC is told to draw from it (continues where it stopped); the selection is saved so the next batches use it too.</summary>
    private bool _switching, _redirectSet;
    public async Task<(bool Ok, string Message)> SwitchCementSiloAsync(int silo)
    {
        if (_switching) return (false, "هناك تحويل قيد التنفيذ؛ انتظر نتيجته.");
        _switching = true;
        try { return await SwitchCoreAsync(silo); }
        finally { _switching = false; }
    }
    private async Task<(bool Ok, string Message)> SwitchCoreAsync(int silo)
    {
        if (silo is < 1 or > 4) return (false, "سايلو غير صالح");
        bool running = _sm.State is not (BatchState.Idle or BatchState.UnknownUntilReconciled);
        if (_link is not null && _connected && running)
        {
            if (!await AuthorizedAsync()) return (false, "لم يُعتمد التحكم الفعلي من المهندس؛ لم يُرسل شيء.");
            var (ok, detail) = await CementRedirect.RunAsync(_link, silo);
            try { _store.RecordConnectionEvent(ok ? "SILO_SWITCH" : "SILO_SWITCH_FAILED", $"سايلو {silo}: {detail}"); } catch { }
            if (!ok)
            {
                _redirectSet = true;   // some words may have been written
                var actual = await CementRedirect.DescribeAsync(_link);
                return (false, CommandMessage = "لم يتأكد التحويل: " + detail + " — " + (actual ?? "حالة الـPLC غير معروفة: راجع اللوحة."));
            }
            _redirectSet = true;
            if (_recorder.Active)
            {
                bool booked = false;
                try
                {
                    var w = await _liveReader.ReadAsync(new[] { "CMLCR", "DARACM1" });
                    if (w["CMLCR"].Quality == SignalQuality.Fresh && w["DARACM1"].Quality == SignalQuality.Fresh)
                        booked = _recorder.Redirect(silo, (short)(ushort)w["CMLCR"].Value - (short)(ushort)w["DARACM1"].Value);
                }
                catch (Exception ex) when (ex is HostLinkException or TimeoutException or IOException or InvalidOperationException) { }
                if (!booked) _recorder.RedirectUnknown(silo);
                if (!booked) try { _store.RecordConnectionEvent("SILO_SPLIT_UNKNOWN", $"حُوّل إلى سايلو {silo} دون قراءة وزن لحظة التحويل"); } catch { }
            }
        }
        else if (running) return (false, "لا يوجد اتصال حي بالـPLC؛ لم يتم التحويل.");
        _store.SelectSilo(silo);   // one transaction: never none or two selected
        _cementFlow.Reset();
        return (true, CommandMessage = running ? $"حُوّل سحب الإسمنت إلى سايلو {silo}؛ يتابع الوزن من حيث توقف." : $"اختير سايلو {silo} للصبّات القادمة.");
    }

    private long _guardAt;
    /// <summary>Overweight guard: runs from the full poll and from the fast weights poll; samples closer than 200 ms are ignored so "two consecutive samples" keeps its meaning.</summary>
    private void EvaluateGuard(ProductionTable tb, IReadOnlySet<string> lit, bool fresh, bool throttle = false)
    {
        if (!fresh) return;   // an unread scale is not «0 kg»: keep the last judgement
        if (throttle) { long now = Environment.TickCount64; if (now - _guardAt < 200) return; _guardAt = now; }
            _guard.PauseOver = _settings.GetInt("safety.pause_over_kg"); _guard.AlarmOver = _settings.GetInt("safety.alarm_over_kg"); _guard.RealarmOnEscalation = _settings.GetBool("safety.realarm_on_escalation");
            _guard.ToleranceKg = k => _settings.GetInt(OverweightGuard.ToleranceSetting(k));
            // Program batches use the recipe; a panel run is compared with the weights the PLC itself holds.
            bool active = (ProgramRun || _panelBatch is not null) && _sm.State is BatchState.Started or BatchState.Running or BatchState.Waiting;
            var st = _guard.Evaluate(active, tb.Rows.Select(r => new OverInput(r.Key, r.Name, r.Required, r.Measured, true)).ToList(), lit);
            Over = st.Level == OverLevel.None ? null : st;
            if (st.Escalated && st.Level != OverLevel.None)
            {
                OverweightRaised?.Invoke(st);
            }
    }

    private static IReadOnlySet<string> FastLit(IReadOnlyDictionary<string, TagValue> live) => FastBits.Where(b => live.TryGetValue(b, out var v) && v.Quality == SignalQuality.Fresh && v.Value != 0).ToHashSet();

    private ProductionPhase? _knownPhase; private DateTimeOffset? _unknownSince;
    /// <summary>How long the signals must stay unreadable before the «unknown batch state» alarm is raised.</summary>
    public TimeSpan UnknownAlarmDelay { get; set; } = TimeSpan.FromSeconds(5);

    private async Task<PlantSnapshot> BuildSnapshotAsync(BatchSignals s)
    {
        int epoch = _linkEpoch;
        var phase = _sm.State switch
        {
            BatchState.Idle => ProductionPhase.Idle, BatchState.StartRequested or BatchState.Started => ProductionPhase.Preparing,
            BatchState.Running => ProductionPhase.Weighing, BatchState.Waiting => ProductionPhase.Paused, BatchState.Discharged => ProductionPhase.Discharging,
            BatchState.Ended or BatchState.Completed => ProductionPhase.Completed, _ => ProductionPhase.UnknownUntilReconciled
        };
        // One failed exchange must not raise the critical «unknown state» alarm: keep the last known phase for a few seconds (commands stay blocked by _sm and _connected).
        if (phase != ProductionPhase.UnknownUntilReconciled) { _knownPhase = phase; _unknownSince = null; }
        else if (_knownPhase is { } kp && DateTimeOffset.UtcNow - (_unknownSince ??= DateTimeOffset.UtcNow) < UnknownAlarmDelay) phase = kp;
        decimal progress = _sm.State switch { BatchState.StartRequested => 5, BatchState.Started => 10, BatchState.Running or BatchState.Waiting => 50, BatchState.Discharged => 85, BatchState.Ended or BatchState.Completed => 100, _ => 0 };
        // Live outputs + measured weights in one read (guard + serialised link; read-only).
        IReadOnlyDictionary<string, TagValue> live = _connected
            ? await ReadStatusAsync(StageMap.AllBits.Concat(PanelTags()).Concat(ResumeTags()).Concat(StageMap.AllWeightTags).Concat(WantHealth ? PlantLayout.Tags : Array.Empty<string>()).Concat(PrereqTags).Concat(DischargeTags).Concat(PlcFaultRules.Tags).Concat(StageMap.LiveTags).Concat(CementStock.LevelTags).Concat(StageMap.AllBits).Concat(MultiRunTags()).Concat(StageMap.CompTags).Concat(StageMap.ScaleCycleTags).Concat(DoneTags).Concat(SonagTags).Concat(ExcessTags()).Distinct().ToArray())
            : new Dictionary<string, TagValue>();
        if (epoch != _linkEpoch) return Snapshot;
        var lit = _connected ? UpdateStages(live) : new HashSet<string>();
        EvaluatePrereq(live); EvaluateOperatorNotices(live); EvaluateDischarge(live); EvaluateFaults(live, lit);
        int div = Math.Max(1, _settings.GetInt("plc.weight_divisor"));
        _scale = _settings.Read(); _recorder.Scale = _scale;
        UpdateRunProgress(live); _comp = BuildComp(live); UpdateTimes();
        // a counter not read is not the last one read: -1 matches no earlier reading of that scale (0 is not shown)
        int Cycle(string t) => live.TryGetValue(t, out var cv) && cv.Quality == SignalQuality.Fresh ? (int)cv.Value : -1;
        if (_connected) _scaleCycleNow = StageMap.ScaleCycleTags.Select(Cycle).ToArray();   // a lost link keeps what the kept weights belong to
        _scaleCyc = _connected && _scaleCycleNow.Any(c => c >= 0) ? _scaleCycleNow.Select(c => Math.Max(0, c)).ToArray() : null;
        if (_connected && WantHealth) Health = _health.Evaluate(live, DiagnosticsActive ? await ReadAnalogAsync() : null, DateTimeOffset.UtcNow);
        else if (!_connected) Health = null;
        if (_connected || Table is null) Table = BuildTable(live, div) with { Stale = !FastBits.All(n => live.TryGetValue(n, out var b) && b.Quality == SignalQuality.Fresh) };   // a failed read is not an empty scale: keep the last weights
        else if (Table is { Stale: false }) Table = Table with { Stale = true };
        _lastLit = lit;
        if (_connected && StageMap.AllBits.Where(IsLoadingOutput).All(n => live.TryGetValue(n, out var q) && q.Quality == SignalQuality.Fresh)) _outputReads++;
        if (_connected && Table is { } tb) EvaluateGuard(tb, lit, WeightsFresh(live));
        if (_connected && live.TryGetValue("CMLCR", out var cem) && cem.Quality == SignalQuality.Fresh) WatchCement(lit, ComputeWeights(live, div).Cem);
        VerifyResumedRun(live, div);
        if (_connected) PersistRun(_recorder.ObserveRun(_sm.State, live, DateTimeOffset.UtcNow, CurrentContext, div));
        ObserveExcess(live);
        SaveRunState();
        if (_connected && Recovery is not null && _recorder.Active && (DateTimeOffset.UtcNow - _lastCheckpoint).TotalSeconds >= 3)
        {
            _lastCheckpoint = DateTimeOffset.UtcNow;
            try { if (_recorder.Checkpoint(_lastCheckpoint, div) is { } cp) Recovery.Save(Recovery.InflightPath, cp); } catch (IOException) { }
        }
        // Live gross scale word (the number the PLC panel/HMI shows) divided by its own divisor; follows the PLC every poll (rises and falls with the scale).
        var w = HoldScales(ComputeWeights(live, div), live);
        return new PlantSnapshot(DateTimeOffset.UtcNow, _connected, "LIVE", phase, w.Agg, w.Cem, w.Wat, w.AddG, 0, progress,
            Arabic(_sm.State), new Dictionary<string, StageState>(_stages), lit) { Unavailable = w.Unavailable, Held = _oldScales };
    }

    public static string Arabic(BatchState s) => s switch
    {
        BatchState.Idle => "خامل",
        BatchState.StartRequested => "طلب بدء (D576=1)",
        BatchState.Started => "بدأت الدورة (MSTART)",
        BatchState.Running => "قيد الإنتاج (MPLCBAS)",
        BatchState.Waiting => "انتظار (MPLCBEK)",
        BatchState.Discharged => "اكتملت الصبة (MURTBIT)",
        BatchState.Ended => "نهاية الإنتاج (MURTSON)",
        BatchState.Completed => "اكتمال الدورة (MURTSON + MURTBIT)",
        _ => "غير معروف — يلزم مصالحة مع PLC"
    };

    /// <summary>Weights shown on the production screen: the PLC word the panel/HMI shows (gain-scaled), or a configured weight tag. Same logic for the full and the fast poll.</summary>
    private (int Agg, int Cem, int Wat, int AddG) ComputeWeights(IReadOnlyDictionary<string, TagValue> live, int div)
    {
        decimal Lcr(string tag, string divKey) { int d = _settings.GetInt(divKey); if (d <= 0) d = div; decimal g = _settings.GetDecimal(divKey.Replace("weight_div_", "gain_")); return live.TryGetValue(tag, out var tv) && tv.Quality == SignalQuality.Fresh ? (g > 0 ? Math.Max(0, (int)(short)(ushort)tv.Value) * g : Math.Max(0, (int)(short)(ushort)tv.Value) / (decimal)d) : 0; }
        int Weight(string key) { var n = _settings.Get(key).Trim(); return n.Length > 0 && live.TryGetValue(n, out var tv) && tv.Quality == SignalQuality.Fresh ? (int)tv.Value : -1; }
        int agg = Weight("plc.tag.agg_weight"), cem = Weight("plc.tag.cement_weight"), wat = Weight("plc.tag.water_weight"), add = Weight("plc.tag.additive_weight");
        return (agg >= 0 ? agg : (int)Math.Round(Lcr("AGR1LCR", "plc.weight_div_agg")), cem >= 0 ? cem : (int)Math.Round(Lcr("CMLCR", "plc.weight_div_cem")), wat >= 0 ? wat : (int)Math.Round(Lcr("SU1LCR", "plc.weight_div_wat")), add >= 0 ? add : (int)Math.Round(Lcr("KT1LCR", "plc.weight_div_add") * 1000));
    }

    // ---- multi-cycle run progress (read-only): cycle counter MXPER and the ladder's run totals *TOP, converted to kg ----
    private readonly Dictionary<string, decimal> _topKg = new(); private int _mxper;
    private int[]? _scaleCyc;
    private static bool WeightsFresh(IReadOnlyDictionary<string, TagValue> live) => StageMap.AllWeightTags.All(n => live.TryGetValue(n, out var v) && v.Quality == SignalQuality.Fresh);
    private IEnumerable<string> ResumeTags() => _checkResumedRun ? new[] { "SURTNO" } : Array.Empty<string>();
    private IEnumerable<string> PanelTags() => PanelRun ? TargetTags : Array.Empty<string>();
    private IEnumerable<string> MultiRunTags() => Order is { RunCycles: > 1 } && _sm.State != BatchState.Idle ? StageMap.AllTopTags.Append(StageMap.CycleTag) : Array.Empty<string>();
    private void UpdateRunProgress(IReadOnlyDictionary<string, TagValue> live)
    {
        if (Order is not { RunCycles: > 1 } || _sm.State == BatchState.Idle) { _topKg.Clear(); _mxper = 0; return; }
        if (live.TryGetValue(StageMap.CycleTag, out var mx) && mx.Quality == SignalQuality.Fresh) _mxper = (int)mx.Value;
        if (!_recorder.Active) { _topKg.Clear(); return; }
        var sc = _scale ?? WeightScale.Legacy(Math.Max(1, _settings.GetInt("plc.weight_divisor")));
        bool Fresh(string t) => live.TryGetValue(t, out var v) && v.Quality == SignalQuality.Fresh;
        decimal T(string t) => Fresh(t) ? sc.ToKg(WeightScale.KindOf(t), _recorder.RunTotal(t, live[t].Value)) : 0;   // as the report counts it
        if (!StageMap.AllTopTags.All(Fresh)) return;   // keep the last complete picture rather than a partial one
        for (int i = 0; i < 4; i++) { _topKg["AGG" + (i + 1)] = T(StageMap.AggTops[i]); _topKg["CEM" + (i + 1)] = T(StageMap.CemTops[i]); }
        _topKg["WAT"] = StageMap.WatTops.Sum(T); _topKg["ADD"] = StageMap.AddTops.Sum(T);
    }

    private readonly SemaphoreSlim _pollGate = new(1, 1);
    private static readonly string[] FastBits = Enumerable.Range(1, 4).SelectMany(k => new[] { $"QAG{k}1AC", $"QAG{k}2AC", $"QCM{k}ST" }).Concat(new[] { "QSU11AC", "QSU12AC", "QSU21AC", "QSU22AC", "QKT1ST", "QKT2ST" }).ToArray();
    private Task<IReadOnlyDictionary<string, TagValue>> ReadWeightsAsync()
    {
        var names = StageMap.AllWeightTags.Concat(StageMap.LiveScale).Concat(StageMap.Tares).Concat(FastBits);
        foreach (var k in new[] { "plc.tag.agg_weight", "plc.tag.cement_weight", "plc.tag.water_weight", "plc.tag.additive_weight" }) { var n = _settings.Get(k).Trim(); if (n.Length > 0) names = names.Append(n); }
        return _liveReader.ReadAsync(names.Distinct().ToArray());
    }

    // Short scale read: the PLC's weight words and the four live scales (D128..D148, one frame) and the output bits (one frame). Tares are kept from the
    // last whole weight read, which is repeated as soon as an output changes (a new material starts) and at least once a second.
    private Dictionary<string, TagValue>? _weightCache; private long _weightCacheAt;
    private async Task<IReadOnlyDictionary<string, TagValue>> ReadScaleAsync()
    {
        if (_weightCache is { } cache && Environment.TickCount64 - _weightCacheAt < 1000)
        {
            var names = StageMap.AllWeightTags.Concat(StageMap.LiveScale).Concat(FastBits);
            foreach (var k in new[] { "plc.tag.agg_weight", "plc.tag.cement_weight", "plc.tag.water_weight", "plc.tag.additive_weight" }) { var n = _settings.Get(k).Trim(); if (n.Length > 0) names = names.Append(n); }
            var now = await _liveReader.ReadAsync(names.Distinct().ToArray());
            if (!now.Values.Any(v => v.Quality == SignalQuality.Fresh)) return now;   // the link is silent: do not ask twice
            // a word missing: read everything again, tares included, rather than pair weights with old tares
            // an output or a finished weight changed: the ladder has a new tare too, so the cached one no longer belongs to these weights
            if (now.Values.All(v => v.Quality == SignalQuality.Fresh) && FastLit(now).SetEquals(FastLit(cache)) && StageMap.AllWeightTags.All(n => cache.TryGetValue(n, out var old) && now.TryGetValue(n, out var cur) && old.Value == cur.Value))
            {
                foreach (var kv in now) cache[kv.Key] = kv.Value;
                return cache;
            }
        }
        var all = await ReadWeightsAsync();
        _weightCache = all.Values.All(v => v.Quality == SignalQuality.Fresh) ? new Dictionary<string, TagValue>(all, StringComparer.OrdinalIgnoreCase) : null;
        _weightCacheAt = Environment.TickCount64;
        return all;
    }

    private void ApplyWeights(IReadOnlyDictionary<string, TagValue> live)
    {
        ObserveExcessReading(live);
        int div = Math.Max(1, _settings.GetInt("plc.weight_divisor"));
        var read = ComputeWeights(live, div); var lit = FastLit(live); var w = HoldScales(read, live);
        // with the output words unknown, which material a weight belongs to is unknown too: the table stays as it was and nothing is judged
        bool bits = FastBits.All(n => live.TryGetValue(n, out var b) && b.Quality == SignalQuality.Fresh);
        if (bits) { Table = BuildTable(live, div); EvaluateGuard(Table, lit, WeightsFresh(live), true); }
        else if (Table is { Stale: false }) Table = Table with { Stale = true };
        if (live.TryGetValue("CMLCR", out var cem) && cem.Quality == SignalQuality.Fresh && bits) WatchCement(lit, read.Cem);
        if (Snapshot is not null) Snapshot = Snapshot with { TimestampUtc = DateTimeOffset.UtcNow, AggregateKg = w.Agg, CementKg = w.Cem, WaterKg = w.Wat, AdditiveGrams = w.AddG, Unavailable = w.Unavailable, Held = _oldScales };
    }

    /// <summary>Splits tags into parts of about <paramref name="frames"/> read frames each (same merge rule as the reader).</summary>
    private string[][] SplitByFrames(string[] names, int frames)
    {
        var parts = new List<List<string>> { new() }; var area = (PlcArea?)null; int start = 0, last = 0, runs = 0;
        foreach (var x in names.Select(n => (Name: n, _catalog.Get(n).Address)).OrderBy(x => x.Address.Area).ThenBy(x => x.Address.Word))
        {
            if (x.Address.Area != area || x.Address.Word - last > HostLinkTagReader.MergeGap || x.Address.Word - start + 1 > 28)
            {
                if (runs == frames) { parts.Add(new()); runs = 0; }
                area = x.Address.Area; start = x.Address.Word; runs++;
            }
            last = x.Address.Word; parts[^1].Add(x.Name);
        }
        return parts.Select(p => p.ToArray()).ToArray();
    }

    private readonly Dictionary<string, TagValue> _slow = new(StringComparer.OrdinalIgnoreCase); private int _pass;
    private async Task<IReadOnlyDictionary<string, TagValue>> ReadStatusAsync(string[] names)
    {
        var fast = StageMap.AllBits.Concat(StageMap.AllWeightTags).Concat(PrereqTags).Concat(DischargeTags).Concat(PlcFaultRules.Tags).Concat(StageMap.LiveTags).Concat(PanelTags()).Concat(ResumeTags()).Concat(MultiRunTags()).Concat(StageMap.CompTags).Concat(StageMap.ScaleCycleTags).Concat(DoneTags).Concat(ExcessTags()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var slow = names.Where(n => !fast.Contains(n)).ToArray();
        bool all = DiagnosticsActive || _pass++ % 3 == 0 || !slow.All(_slow.ContainsKey);
        var read = await ReadWithFreshWeightsAsync(all ? names : names.Where(fast.Contains).ToArray());
        if (all) { _slow.Clear(); foreach (var n in slow) if (read.TryGetValue(n, out var v) && v.Quality == SignalQuality.Fresh) _slow[n] = v; return read; }
        var merged = new Dictionary<string, TagValue>(read, StringComparer.OrdinalIgnoreCase);
        foreach (var kv in _slow) merged[kv.Key] = kv.Value;
        return merged;
    }

    /// <summary>The full status read is many frames (about a second at 19200 baud). It is split, and the weights are re-read and shown between the parts.</summary>
    private async Task<IReadOnlyDictionary<string, TagValue>> ReadWithFreshWeightsAsync(string[] names)
    {
        var all = new Dictionary<string, TagValue>(StringComparer.OrdinalIgnoreCase);
        var newest = new Dictionary<string, TagValue>(StringComparer.OrdinalIgnoreCase);
        var parts = SplitByFrames(names, 1);
        long shown = Environment.TickCount64; int epoch = _linkEpoch;
        for (int i = 0; i < parts.Length; i++)
        {
            foreach (var kv in await _liveReader.ReadAsync(parts[i])) all[kv.Key] = kv.Value;
            if (epoch != _linkEpoch) break;   // closed or reopened meanwhile: the caller drops the whole answer
            if (i == parts.Length - 1 || Environment.TickCount64 - shown < 80 || !_connected || Snapshot is null) continue;
            var fresh = await ReadScaleAsync(); shown = Environment.TickCount64;
            if (!Showable(fresh, epoch)) continue;
            foreach (var kv in fresh) if (kv.Value.Quality == SignalQuality.Fresh) newest[kv.Key] = kv.Value;
            ApplyWeights(fresh); WeightsRefreshed?.Invoke();
        }
        foreach (var kv in newest) if (!all.TryGetValue(kv.Key, out var read) || kv.Value.TimestampUtc >= read.TimestampUtc) all[kv.Key] = kv.Value;   // neither way may the picture step back to an older weight
        return all;
    }

    /// <summary>A short weight read may be shown: it belongs to the link that is open and at least one scale answered. Each scale is then
    /// shown, dated or marked unavailable on its own. This is about the screen only: every control decision checks the words it needs.</summary>
    private bool Showable(IReadOnlyDictionary<string, TagValue> live, int epoch) =>
        _connected && epoch == _linkEpoch && StageMap.LiveScale.Any(n => live.TryGetValue(n, out var v) && v.Quality == SignalQuality.Fresh);

    /// <summary>Fast weights-only poll (read-only): re-reads just the scale/tare/final-weight words and the few output bits the table needs, so the numbers follow the PLC within ~0.15 s instead of waiting for the full status read. Skipped while the full read holds the link.</summary>
    public async Task<bool> FastTickAsync()
    {
        if (_link is null || !_connected || Snapshot is null) return false;
        if (!await _pollGate.WaitAsync(0)) return false;
        try
        {
            int epoch = _linkEpoch; long started = Propeton.Infrastructure.Diagnostics.PerfStats.Now;
            var live = await ReadScaleAsync(); Propeton.Infrastructure.Diagnostics.PerfStats.Add(Propeton.Infrastructure.Diagnostics.PerfStats.FastPoll, Propeton.Infrastructure.Diagnostics.PerfStats.MsSince(started));
            // one silent scale does not freeze the others: each is shown, dated or marked unavailable on its own
            if (!Showable(live, epoch)) return false;
            ApplyWeights(live);
            return true;
        }
        catch (Exception ex) when (ex is HostLinkException or TimeoutException or System.IO.IOException or InvalidOperationException or ArgumentOutOfRangeException) { return false; }
        finally { _pollGate.Release(); }
    }
}
