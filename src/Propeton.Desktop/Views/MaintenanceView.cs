using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using Microsoft.Win32;
using Propeton.Domain;
using Propeton.Infrastructure.Database;

namespace Propeton.Desktop.Views;

public sealed record PlanRow(string State, string Equipment, string Task, string Kind, string Last, string Detail, DueState Raw, int PlanId, int EquipmentId, MaintKind KindRaw);
public sealed record EventRow(int Id, string When, string Equipment, string Kind, string Technician, string Description, string Lube, string Parts, int Downtime, string Counters, string State, bool Voided);
public sealed record EquipRow(int Id, string Code, string Name, string Group, string Source, string Usage, string Active);
public sealed record PlanAdminRow(int Id, string Equipment, string Task, string Kind, string Every, string Active);
internal sealed record PlanChoice(int? Id, string Text);

/// <summary>Typed ComboBox wrapper. The app theme's ComboBox template ignores DisplayMemberPath, so items are ComboBoxItems carrying the object in Tag (the plain ComboBox keeps the themed style).</summary>
internal sealed class Pick<T> where T : class
{
    private readonly Func<T, string> _text; public ComboBox Box { get; } = new();
    public Pick(Func<T, string> text, double width) { _text = text; Box.Width = width; }
    public IEnumerable<T>? ItemsSource { set { Box.Items.Clear(); if (value != null) foreach (var x in value) Box.Items.Add(new ComboBoxItem { Content = _text(x), Tag = x }); } }
    public T? SelectedItem
    {
        get => (Box.SelectedItem as ComboBoxItem)?.Tag as T;
        set { Box.SelectedIndex = -1; if (value == null) return; foreach (ComboBoxItem it in Box.Items) if (ReferenceEquals(it.Tag, value)) { Box.SelectedItem = it; return; } }
    }
}


/// <summary>Maintenance and traceability: what is due, logging a service (parts replaced, lubrication), the full history per machine, and the machine/plan setup.</summary>
public sealed class MaintenanceView : UserControl
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private readonly SqlitePlantStore _store; private readonly SettingsService _settings; private readonly Func<string> _who; private readonly Func<bool> _isAdmin;
    public const string MenuTitle = "الصيانة والتتبع";
    public event Action? Changed;

    private readonly Tabs _tabs = new();
    /// <summary>Plain button row + content (the app theme styles TabControl headers as hidden).</summary>
    private sealed class Tabs : DockPanel
    {
        private readonly StackPanel _bar = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4) }; private readonly ContentControl _body = new();
        private readonly List<(Button B, UIElement Page)> _items = new(); private int _sel = -1;
        public Tabs() { DockPanel.SetDock(_bar, Dock.Top); Children.Add(_bar); Children.Add(_body); }
        public void Add(string title, UIElement page) { var b = new Button { Content = title, Padding = new Thickness(18, 7, 18, 7), Margin = new Thickness(0, 0, 8, 0) }; int i = _items.Count; b.Click += (_, _) => SelectedIndex = i; _items.Add((b, page)); _bar.Children.Add(b); if (_sel < 0) SelectedIndex = 0; else Paint(); }
        public int SelectedIndex { get => _sel; set { if (value < 0 || value >= _items.Count) return; _sel = value; _body.Content = _items[value].Page; Paint(); } }
        private void Paint() { for (int i = 0; i < _items.Count; i++) { if (i == _sel) _items[i].B.ClearValue(FrameworkElement.StyleProperty); else _items[i].B.SetResourceReference(FrameworkElement.StyleProperty, "GhostButton"); } }
    }
    // tab 1
    private readonly DataGrid _dueGrid = Grid(); private readonly TextBlock _dueSummary = new() { FontSize = 15, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 8) };
    // tab 2
    private readonly Pick<MaintEquipment> _eq = new(e => e.Name, 220); private readonly Pick<PlanChoice> _plan = new(x => x.Text, 300);
    private readonly ComboBox _kind = new() { Width = 150 }, _point = new() { Width = 260, IsEditable = true };
    private readonly DatePicker _date = new() { SelectedDate = DateTime.Today, Width = 130 };
    private readonly TextBox _time = new() { Width = 84, FlowDirection = FlowDirection.LeftToRight }, _tech = new() { Width = 200 }, _down = new() { Width = 70, Text = "0", FlowDirection = FlowDirection.LeftToRight },
        _lube = new() { Width = 220 }, _desc = new() { Height = 80, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
        _pName = new() { Width = 200 }, _pNo = new() { Width = 120, FlowDirection = FlowDirection.LeftToRight }, _pQty = new() { Width = 60, Text = "1", FlowDirection = FlowDirection.LeftToRight }, _pUnit = new() { Width = 70, Text = "قطعة" }, _pNote = new() { Width = 180 };
    private readonly StackPanel _lubePanel = new() { Orientation = Orientation.Horizontal };
    private readonly ObservableCollection<MaintPart> _parts = new(); private readonly DataGrid _partsGrid = Grid();
    private readonly TextBlock _msg = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0), FontSize = 14 };
    // tab 3
    private readonly Pick<MaintEquipment> _fEq = new(e => e.Name, 220);
    private readonly DatePicker _fFrom = new() { Width = 130 }, _fTo = new() { Width = 130 };
    private readonly CheckBox _fVoid = new() { Content = "إظهار الملغاة", Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly DataGrid _logGrid = Grid(); private readonly TextBlock _logSummary = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 6) }, _logDetail = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
    private readonly TextBox _voidReason = new() { Width = 260 }; private IReadOnlyList<MaintEvent> _events = Array.Empty<MaintEvent>();
    // tab 4
    private readonly DataGrid _eqGrid = Grid(), _planGrid = Grid(); private readonly TextBlock _adminMsg = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
    private readonly TextBox _nCode = new() { Width = 110, FlowDirection = FlowDirection.LeftToRight }, _nName = new() { Width = 180 }, _nGroup = new() { Width = 130 }, _nBits = new() { Width = 200, FlowDirection = FlowDirection.LeftToRight },
        _pTask = new() { Width = 260 }, _pDays = new() { Width = 60 }, _pHours = new() { Width = 70 }, _pBatches = new() { Width = 70 }, _pM3 = new() { Width = 70 };
    private readonly Pick<MaintEquipment> _pEq = new(e => e.Name, 200); private readonly ComboBox _nSource = new() { Width = 170 }, _pKind = new() { Width = 140 };
    private readonly StackPanel _adminForms = new();
    private IReadOnlyList<MaintEquipment> _equipment = Array.Empty<MaintEquipment>(); private IReadOnlyList<MaintPlan> _plans = Array.Empty<MaintPlan>(); private IReadOnlyList<PlanStatus> _statuses = Array.Empty<PlanStatus>();

    private static DataGrid Grid() => new() { AutoGenerateColumns = false, IsReadOnly = true, CanUserAddRows = false, SelectionMode = DataGridSelectionMode.Single, HeadersVisibility = DataGridHeadersVisibility.Column, FontSize = 13, MinHeight = 120 };
    private static void Col(DataGrid g, string h, string path, double w = 0) => g.Columns.Add(new DataGridTextColumn { Header = h, Binding = new Binding(path) { Mode = BindingMode.OneWay }, Width = w > 0 ? new DataGridLength(w) : DataGridLength.Auto });
    private static TextBlock Label(string t) { var b = new TextBlock { Text = t, FontSize = 12, Margin = new Thickness(0, 0, 0, 2) }; b.SetResourceReference(TextBlock.ForegroundProperty, "FgMuted"); return b; }
    private static StackPanel Field(string label, FrameworkElement el) { var p = new StackPanel { Margin = new Thickness(0, 0, 14, 8) }; p.Children.Add(Label(label)); p.Children.Add(el); return p; }
    private static Button Btn(string text, Action a, bool ghost = false) { var b = new Button { Content = text, Padding = new Thickness(16, 6, 16, 6), Margin = new Thickness(0, 0, 8, 0) }; if (ghost) b.SetResourceReference(FrameworkElement.StyleProperty, "GhostButton"); b.Click += (_, _) => a(); return b; }
    private static Style StateStyle(string prop)
    {
        var st = new Style(typeof(DataGridRow));
        var over = new DataTrigger { Binding = new Binding(prop), Value = DueState.Overdue }; over.Setters.Add(new Setter(Control.BackgroundProperty, new DynamicResourceExtension("DangerBg"))); st.Triggers.Add(over);
        var soon = new DataTrigger { Binding = new Binding(prop), Value = DueState.Soon }; soon.Setters.Add(new Setter(Control.BackgroundProperty, new DynamicResourceExtension("WarnBg"))); st.Triggers.Add(soon);
        return st;
    }
    private void Say(TextBlock t, string text, bool ok) { t.Text = text; t.SetResourceReference(TextBlock.ForegroundProperty, ok ? "Ok" : "Danger"); }

    public MaintenanceView(SqlitePlantStore store, SettingsService settings, Func<string> technicianName, Func<bool> isAdmin)
    {
        _store = store; _settings = settings; _who = technicianName; _isAdmin = isAdmin; FlowDirection = FlowDirection.RightToLeft;
        var root = new DockPanel { Margin = new Thickness(18) };
        var head = new StackPanel(); DockPanel.SetDock(head, Dock.Top);
        head.Children.Add(new TextBlock { Text = "الصيانة والتتبع", FontSize = 26, FontWeight = FontWeights.Bold });
        var sub = new TextBlock { Text = "سجّل كل صيانة أو تشحيم أو قطعة مستبدلة. السجل لا يُعدَّل ولا يُحذف؛ الخطأ يُلغى بسبب ويبقى ظاهراً للمراجعة. ساعات التشغيل تقديرية: يحسبها البرنامج أثناء اتصاله بالـPLC فقط.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 10) };
        sub.SetResourceReference(TextBlock.ForegroundProperty, "FgMuted"); head.Children.Add(sub); root.Children.Add(head);
        _tabs.Add("المستحقات", BuildDue());
        _tabs.Add("تسجيل عمل", BuildForm());
        _tabs.Add("السجل", BuildLog());
        _tabs.Add("المعدات والخطط", BuildAdmin());
        root.Children.Add(_tabs); Content = root;
        _time.Text = DateTime.Now.ToString("HH:mm", Inv);
        foreach (var k in MaintText.AllKinds) { _kind.Items.Add(new ComboBoxItem { Content = MaintText.Kind(k), Tag = k }); _pKind.Items.Add(new ComboBoxItem { Content = MaintText.Kind(k), Tag = k }); }
        _kind.SelectedIndex = 0; _pKind.SelectedIndex = 0;
        foreach (var s in new[] { "بدون عدّاد ساعات", "من مدة الصبّات (للخلاط)", "من مخارج PLC (أسماء أدناه)" }) _nSource.Items.Add(s); _nSource.SelectedIndex = 0;
        foreach (var p in new[] { "محامل الخلاط", "محور الخلاط الأيمن", "محور الخلاط الأيسر", "علبة تروس الخلاط", "بكرات سير الوزن", "بكرات السير الصاعد", "مفصلات البوابات", "أخرى" }) _point.Items.Add(p);
        _eq.Box.SelectionChanged += (_, _) => FillPlans(); _kind.SelectionChanged += (_, _) => { FillPlans(); _lubePanel.Visibility = SelectedKind == MaintKind.Lubrication ? Visibility.Visible : Visibility.Collapsed; };
        _partsGrid.ItemsSource = _parts; Reload();
    }

    public void ShowTab(int i) => _tabs.SelectedIndex = i;

    private MaintKind SelectedKind => _kind.SelectedItem is ComboBoxItem { Tag: MaintKind k } ? k : MaintKind.Service;

    // ---------------- tab 1: due ----------------
    private UIElement BuildDue()
    {
        var p = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
        var top = new StackPanel(); DockPanel.SetDock(top, Dock.Top); top.Children.Add(_dueSummary);
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
        bar.Children.Add(Btn("سجّل تنفيذ المهمة المحددة", UseSelectedPlan)); bar.Children.Add(Btn("تحديث", Reload, true)); top.Children.Add(bar); p.Children.Add(top);
        Col(_dueGrid, "الحالة", "State", 80); Col(_dueGrid, "المعدة", "Equipment", 170); Col(_dueGrid, "المهمة", "Task", 300); Col(_dueGrid, "النوع", "Kind", 110); Col(_dueGrid, "آخر تنفيذ", "Last", 110); Col(_dueGrid, "الموعد", "Detail", 170);
        _dueGrid.RowStyle = StateStyle("Raw"); _dueGrid.MouseDoubleClick += (_, _) => UseSelectedPlan(); p.Children.Add(_dueGrid); return p;
    }
    private void UseSelectedPlan()
    {
        if (_dueGrid.SelectedItem is not PlanRow r) return;
        _eq.SelectedItem = _equipment.FirstOrDefault(e => e.Id == r.EquipmentId);
        foreach (ComboBoxItem it in _kind.Items) if (it.Tag is MaintKind k && k == r.KindRaw) _kind.SelectedItem = it;
        FillPlans(r.PlanId); _tabs.SelectedIndex = 1; _desc.Focus();
    }

    // ---------------- tab 2: form ----------------
    private UIElement BuildForm()
    {
        var sv = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(0, 10, 0, 0) }; var p = new StackPanel();
        var r1 = new WrapPanel(); r1.Children.Add(Field("المعدة", _eq.Box)); r1.Children.Add(Field("نوع العمل", _kind)); r1.Children.Add(Field("التاريخ", _date)); r1.Children.Add(Field("الوقت (24 ساعة)", _time)); r1.Children.Add(Field("اسم الفني", _tech)); r1.Children.Add(Field("مدة التوقف (دقيقة)", _down));
        p.Children.Add(r1);
        p.Children.Add(Field("المهمة المجدولة التي أُنجزت (اختياري — تُصفِّر عدّادها)", _plan.Box));
        _lubePanel.Children.Add(Field("نقطة التشحيم", _point)); _lubePanel.Children.Add(Field("نوع الشحم / الزيت", _lube)); _lubePanel.Visibility = Visibility.Collapsed; p.Children.Add(_lubePanel);
        _desc.MinWidth = 520; p.Children.Add(Field("وصف العمل المنجز", _desc));
        p.Children.Add(new TextBlock { Text = "القطع المستبدلة", FontSize = 15, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 6, 0, 4) });
        var pr = new WrapPanel(); pr.Children.Add(Field("اسم القطعة", _pName)); pr.Children.Add(Field("رقم القطعة", _pNo)); pr.Children.Add(Field("الكمية", _pQty)); pr.Children.Add(Field("الوحدة", _pUnit)); pr.Children.Add(Field("ملاحظة", _pNote));
        var add = Btn("إضافة القطعة", AddPart); add.VerticalAlignment = VerticalAlignment.Bottom; add.Margin = new Thickness(0, 0, 8, 8); pr.Children.Add(add); p.Children.Add(pr);
        Col(_partsGrid, "القطعة", "Name", 200); Col(_partsGrid, "الرقم", "PartNo", 120); Col(_partsGrid, "الكمية", "Qty", 70); Col(_partsGrid, "الوحدة", "Unit", 70); Col(_partsGrid, "ملاحظة", "Note", 200);
        _partsGrid.MaxHeight = 160; p.Children.Add(_partsGrid);
        p.Children.Add(Btn("حذف القطعة المحددة", () => { if (_partsGrid.SelectedItem is MaintPart m) _parts.Remove(m); }, true));
        var save = Btn("حفظ السجل", Save); save.Margin = new Thickness(0, 12, 0, 0); save.HorizontalAlignment = HorizontalAlignment.Right; p.Children.Add(save); p.Children.Add(_msg);
        sv.Content = p; return sv;
    }
    private void AddPart()
    {
        if (string.IsNullOrWhiteSpace(_pName.Text)) { Say(_msg, "اكتب اسم القطعة.", false); return; }
        if (!decimal.TryParse(_pQty.Text.Trim().Replace(',', '.'), NumberStyles.Number, Inv, out var q) || q <= 0) { Say(_msg, "كمية القطعة غير صحيحة.", false); return; }
        _parts.Add(new MaintPart(_pName.Text.Trim(), _pNo.Text.Trim(), q, _pUnit.Text.Trim(), _pNote.Text.Trim())); _pName.Text = ""; _pNo.Text = ""; _pNote.Text = ""; _pQty.Text = "1"; _msg.Text = "";
    }
    private void FillPlans(int? select = null)
    {
        var eq = _eq.SelectedItem as MaintEquipment; var list = new List<PlanChoice> { new(null, "— بدون —") };
        if (eq != null) list.AddRange(_plans.Where(p => p.EquipmentId == eq.Id && p.Active).Select(p => new PlanChoice(p.Id, p.Task + " (" + MaintText.Kind(p.Kind) + ")")));
        _plan.ItemsSource = list; _plan.Box.SelectedIndex = 0;
        if (select is int id) _plan.SelectedItem = list.FirstOrDefault(x => x.Id == id) ?? list[0];
        else if (eq != null) { var m = _plans.FirstOrDefault(p => p.EquipmentId == eq.Id && p.Active && p.Kind == SelectedKind); if (m != null) _plan.SelectedItem = list.FirstOrDefault(x => x.Id == m.Id) ?? list[0]; }
    }
    private void Save()
    {
        if (_eq.SelectedItem is not MaintEquipment eq) { Say(_msg, "اختر المعدة أولاً.", false); return; }
        if (!TimeSpan.TryParseExact(_time.Text.Trim(), new[] { "h\\:mm", "hh\\:mm" }, Inv, out var ts)) { Say(_msg, "الوقت بصيغة 14:30.", false); return; }
        if (!int.TryParse(_down.Text.Trim(), NumberStyles.Integer, Inv, out var down)) { Say(_msg, "مدة التوقف رقم صحيح بالدقائق.", false); return; }
        var kind = SelectedKind; var at = (_date.SelectedDate ?? DateTime.Today).Date + ts; int? planId = (_plan.SelectedItem as PlanChoice)?.Id;
        var input = new MaintEventInput(eq.Id, kind, at, _tech.Text.Trim(), _desc.Text, kind == MaintKind.Lubrication ? _lube.Text : "", kind == MaintKind.Lubrication ? (_point.Text ?? "") : "", down, planId, _parts.ToList());
        try { _store.AddMaintEvent(input, _who()); }
        catch (ArgumentException ex) { Say(_msg, ex.Message, false); return; }
        catch (Exception ex) { Say(_msg, "تعذّر الحفظ: " + ex.Message, false); return; }
        Say(_msg, "تم حفظ السجل.", true); _desc.Text = ""; _lube.Text = ""; _point.Text = ""; _down.Text = "0"; _parts.Clear(); _time.Text = DateTime.Now.ToString("HH:mm", Inv); _date.SelectedDate = DateTime.Today;
        Reload(); Changed?.Invoke();
    }

    // ---------------- tab 3: log ----------------
    private UIElement BuildLog()
    {
        var p = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
        var top = new StackPanel(); DockPanel.SetDock(top, Dock.Top);
        var f = new WrapPanel(); f.Children.Add(Field("المعدة", _fEq.Box)); f.Children.Add(Field("من", _fFrom)); f.Children.Add(Field("إلى", _fTo)); f.Children.Add(_fVoid);
        var go = Btn("عرض", ReloadLog); go.Margin = new Thickness(12, 0, 8, 8); go.VerticalAlignment = VerticalAlignment.Bottom; f.Children.Add(go);
        var csv = Btn("تصدير CSV", ExportCsv, true); csv.Margin = new Thickness(0, 0, 8, 8); csv.VerticalAlignment = VerticalAlignment.Bottom; f.Children.Add(csv);
        top.Children.Add(f); top.Children.Add(_logSummary); p.Children.Add(top);
        var bottom = new StackPanel(); DockPanel.SetDock(bottom, Dock.Bottom); bottom.Children.Add(_logDetail);
        var vr = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) }; vr.Children.Add(Field("سبب إلغاء السجل المحدد", _voidReason)); var vb = Btn("إلغاء السجل", VoidSelected, true); vb.VerticalAlignment = VerticalAlignment.Bottom; vb.Margin = new Thickness(0, 0, 8, 8); vr.Children.Add(vb); bottom.Children.Add(vr); p.Children.Add(bottom);
        Col(_logGrid, "التاريخ", "When", 130); Col(_logGrid, "المعدة", "Equipment", 140); Col(_logGrid, "النوع", "Kind", 100); Col(_logGrid, "الفني", "Technician", 110); Col(_logGrid, "الوصف", "Description", 260); Col(_logGrid, "التشحيم", "Lube", 170); Col(_logGrid, "القطع", "Parts", 200); Col(_logGrid, "توقف (د)", "Downtime", 70); Col(_logGrid, "العدّادات", "Counters", 150); Col(_logGrid, "الحالة", "State", 80);
        var vs = new Style(typeof(DataGridRow)); var vt = new DataTrigger { Binding = new Binding("Voided"), Value = true }; vt.Setters.Add(new Setter(UIElement.OpacityProperty, .5)); vs.Triggers.Add(vt); _logGrid.RowStyle = vs;
        _logGrid.SelectionChanged += (_, _) => ShowDetail(); p.Children.Add(_logGrid); return p;
    }
    private void ReloadLog()
    {
        int? eqId = _fEq.SelectedItem is MaintEquipment { Id: > 0 } e ? e.Id : null;
        _events = _store.ListMaintEvents(eqId, _fFrom.SelectedDate, _fTo.SelectedDate, _fVoid.IsChecked == true);
        _logGrid.ItemsSource = _events.Select(v => new EventRow(v.Id, v.PerformedAt.ToString("yyyy-MM-dd HH:mm", Inv), v.EquipmentName, MaintText.Kind(v.Kind), v.Technician, v.Description,
            string.Join(" — ", new[] { v.LubePoint, v.Lubricant }.Where(x => x.Length > 0)), string.Join("، ", v.Parts.Select(x => $"{x.Name} ×{x.Qty:0.##}")), v.DowntimeMin,
            $"{v.Usage.Batches} صبّة / {v.Usage.Hours:0.#} س", v.Voided ? "ملغى" : "", v.Voided)).ToList();
        var live = _events.Where(x => !x.Voided).ToList();
        _logSummary.Text = $"{live.Count} عملاً — توقف إجمالي {live.Sum(x => x.DowntimeMin)} دقيقة — قطع مستبدلة: {live.Sum(x => x.Parts.Count)}"
            + (live.FirstOrDefault(x => x.Kind == MaintKind.Lubrication) is { } l ? $" — آخر تشحيم: {l.PerformedAt:yyyy-MM-dd}" : "")
            + (live.FirstOrDefault(x => x.Kind == MaintKind.Repair) is { } r ? $" — آخر إصلاح: {r.PerformedAt:yyyy-MM-dd}" : "");
        _logDetail.Text = "";
    }
    private void ShowDetail()
    {
        if (_logGrid.SelectedItem is not EventRow r || _events.FirstOrDefault(x => x.Id == r.Id) is not { } v) { _logDetail.Text = ""; return; }
        var sb = new StringBuilder($"{v.EquipmentName} — {MaintText.Kind(v.Kind)} — {v.PerformedAt:yyyy-MM-dd HH:mm} — الفني: {v.Technician} — سجّله: {v.RecordedBy}");
        if (v.Description.Length > 0) sb.Append("\n" + v.Description);
        foreach (var p in v.Parts) sb.Append($"\n• {p.Name}" + (p.PartNo.Length > 0 ? $" [{p.PartNo}]" : "") + $" × {p.Qty:0.##} {p.Unit}" + (p.Note.Length > 0 ? " — " + p.Note : ""));
        if (v.Voided) sb.Append("\nملغى: " + v.VoidReason);
        _logDetail.Text = sb.ToString();
    }
    private void VoidSelected()
    {
        if (_logGrid.SelectedItem is not EventRow r) { Say(_logDetail, "اختر السجل أولاً.", false); return; }
        if (r.Voided) { Say(_logDetail, "السجل ملغى سابقاً.", false); return; }
        if (MessageBox.Show("سيُلغى هذا السجل ويبقى ظاهراً كملغى مع السبب، ولا يمكن التراجع. متابعة؟", "إلغاء سجل صيانة", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        try { _store.VoidMaintEvent(r.Id, _voidReason.Text, _who()); } catch (ArgumentException ex) { Say(_logDetail, ex.Message, false); return; }
        _voidReason.Text = ""; Reload(); Changed?.Invoke();
    }
    private void ExportCsv()
    {
        if (_events.Count == 0) { Say(_logSummary, "لا توجد سجلات لتصديرها.", false); return; }
        var dlg = new SaveFileDialog { Filter = "CSV|*.csv", FileName = "maintenance-" + DateTime.Today.ToString("yyyyMMdd", Inv) + ".csv" }; if (dlg.ShowDialog() != true) return;
        static string Q(string s) { s = (s ?? "").Replace("\"", "\"\""); if (s.Length > 0 && "=+-@".Contains(s[0])) s = "'" + s; return "\"" + s + "\""; }   // keeps spreadsheets from running text as a formula
        var sb = new StringBuilder("التاريخ,المعدة,النوع,الفني,الوصف,نقطة التشحيم,نوع الشحم,القطع,توقف(د),صبّات عند التنفيذ,ساعات عند التنفيذ,سجّله,ملغى,سبب الإلغاء\r\n");
        foreach (var v in _events)
            sb.Append(string.Join(",", Q(v.PerformedAt.ToString("yyyy-MM-dd HH:mm", Inv)), Q(v.EquipmentName), Q(MaintText.Kind(v.Kind)), Q(v.Technician), Q(v.Description), Q(v.LubePoint), Q(v.Lubricant),
                Q(string.Join("; ", v.Parts.Select(p => $"{p.Name} [{p.PartNo}] x{p.Qty:0.##} {p.Unit}"))), v.DowntimeMin.ToString(Inv), v.Usage.Batches.ToString(Inv), v.Usage.Hours.ToString("0.###", Inv), Q(v.RecordedBy), v.Voided ? "1" : "0", Q(v.VoidReason))).Append("\r\n");
        try { File.WriteAllText(dlg.FileName, sb.ToString(), new UTF8Encoding(true)); Say(_logSummary, "تم التصدير: " + dlg.FileName, true); } catch (Exception ex) { Say(_logSummary, "تعذّر التصدير: " + ex.Message, false); }
    }

    // ---------------- tab 4: equipment and plans ----------------
    private UIElement BuildAdmin()
    {
        var sv = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(0, 10, 0, 0) }; var p = new StackPanel();
        p.Children.Add(new TextBlock { Text = "المعدات وعدّاداتها", FontSize = 17, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 4) });
        Col(_eqGrid, "الرمز", "Code", 90); Col(_eqGrid, "المعدة", "Name", 180); Col(_eqGrid, "المجموعة", "Group", 120); Col(_eqGrid, "مصدر الساعات", "Source", 190); Col(_eqGrid, "العدّادات الحالية", "Usage", 230); Col(_eqGrid, "فعّالة", "Active", 70);
        _eqGrid.MaxHeight = 230; p.Children.Add(_eqGrid);
        p.Children.Add(new TextBlock { Text = "الخطط المتكررة", FontSize = 17, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 14, 0, 4) });
        Col(_planGrid, "المعدة", "Equipment", 160); Col(_planGrid, "المهمة", "Task", 280); Col(_planGrid, "النوع", "Kind", 100); Col(_planGrid, "كل", "Every", 220); Col(_planGrid, "فعّالة", "Active", 70);
        _planGrid.MaxHeight = 260; p.Children.Add(_planGrid);
        var note = new TextBlock { Text = "القيم الافتراضية عامة؛ عدّلها حسب دليل الشركة المصنّعة بتعطيل الخطة وإضافة بديلتها. التعديل للمدير فقط.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 6) }; note.SetResourceReference(TextBlock.ForegroundProperty, "FgMuted"); p.Children.Add(note);
        _adminForms.Children.Add(new WrapPanel { Children = { Btn("تعطيل/تفعيل المعدة المحددة", ToggleEquipment, true), Btn("تعطيل/تفعيل الخطة المحددة", TogglePlan, true) } });
        _adminForms.Children.Add(new TextBlock { Text = "إضافة معدة", FontSize = 15, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 10, 0, 4) });
        var e = new WrapPanel(); e.Children.Add(Field("الرمز (إنجليزي)", _nCode)); e.Children.Add(Field("الاسم", _nName)); e.Children.Add(Field("المجموعة", _nGroup)); e.Children.Add(Field("مصدر الساعات", _nSource)); e.Children.Add(Field("مخارج PLC", _nBits));
        var ae = Btn("إضافة المعدة", AddEquipment); ae.VerticalAlignment = VerticalAlignment.Bottom; ae.Margin = new Thickness(0, 0, 8, 8); e.Children.Add(ae); _adminForms.Children.Add(e);
        _adminForms.Children.Add(new TextBlock { Text = "إضافة خطة (حدّد فترة واحدة على الأقل)", FontSize = 15, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 10, 0, 4) });
        var pl = new WrapPanel(); pl.Children.Add(Field("المعدة", _pEq.Box)); pl.Children.Add(Field("المهمة", _pTask)); pl.Children.Add(Field("النوع", _pKind)); pl.Children.Add(Field("كل (يوم)", _pDays)); pl.Children.Add(Field("كل (ساعة)", _pHours)); pl.Children.Add(Field("كل (صبّة)", _pBatches)); pl.Children.Add(Field("كل (م³)", _pM3));
        var ap = Btn("إضافة الخطة", AddPlan); ap.VerticalAlignment = VerticalAlignment.Bottom; ap.Margin = new Thickness(0, 0, 8, 8); pl.Children.Add(ap); _adminForms.Children.Add(pl);
        p.Children.Add(_adminForms); p.Children.Add(_adminMsg); sv.Content = p; return sv;
    }
    private void ToggleEquipment()
    {
        if (_eqGrid.SelectedItem is not EquipRow r) { Say(_adminMsg, "اختر معدة.", false); return; }
        _store.SetEquipmentActive(r.Id, r.Active != "نعم", _who()); Reload(); Changed?.Invoke();
    }
    private void TogglePlan()
    {
        if (_planGrid.SelectedItem is not PlanAdminRow r) { Say(_adminMsg, "اختر خطة.", false); return; }
        _store.SetPlanActive(r.Id, r.Active != "نعم", _who()); Reload(); Changed?.Invoke();
    }
    private void AddEquipment()
    {
        string src = _nSource.SelectedIndex switch { 1 => "BATCH", 2 => "BITS:" + _nBits.Text.Trim().Replace(" ", "").ToUpperInvariant(), _ => "NONE" };
        try { _store.AddEquipment(_nCode.Text, _nName.Text, _nGroup.Text, src, _who()); } catch (ArgumentException ex) { Say(_adminMsg, ex.Message, false); return; }
        _nCode.Text = ""; _nName.Text = ""; _nGroup.Text = ""; _nBits.Text = ""; Say(_adminMsg, "تمت إضافة المعدة.", true); Reload(); Changed?.Invoke();
    }
    private static bool Num(string s, out decimal? v) { v = null; s = (s ?? "").Trim().Replace(',', '.'); if (s.Length == 0) return true; if (!decimal.TryParse(s, NumberStyles.Number, Inv, out var d)) return false; v = d; return true; }
    private void AddPlan()
    {
        if (_pEq.SelectedItem is not MaintEquipment eq) { Say(_adminMsg, "اختر المعدة.", false); return; }
        if (!Num(_pDays.Text, out var d) || !Num(_pHours.Text, out var h) || !Num(_pBatches.Text, out var b) || !Num(_pM3.Text, out var m)) { Say(_adminMsg, "الفترات أرقام فقط.", false); return; }
        var kind = _pKind.SelectedItem is ComboBoxItem { Tag: MaintKind k } ? k : MaintKind.Service;
        try { _store.AddPlan(eq.Id, _pTask.Text, kind, d.HasValue ? (int)d.Value : null, h, b.HasValue ? (int)b.Value : null, m, _who()); } catch (ArgumentException ex) { Say(_adminMsg, ex.Message, false); return; }
        _pTask.Text = ""; _pDays.Text = ""; _pHours.Text = ""; _pBatches.Text = ""; _pM3.Text = ""; Say(_adminMsg, "تمت إضافة الخطة.", true); Reload(); Changed?.Invoke();
    }

    // ---------------- loading ----------------
    public void Reload()
    {
        _adminForms.IsEnabled = _isAdmin(); if (_tech.Text.Length == 0 || _tech.Text == _lastWho) { _lastWho = _who(); _tech.Text = _lastWho; }
        var selEq = (_eq.SelectedItem as MaintEquipment)?.Id; var selPlan = (_dueGrid.SelectedItem as PlanRow)?.PlanId;
        _equipment = _store.ListEquipment(); var all = _store.ListEquipment(true); _plans = _store.ListPlans(true);
        _statuses = _store.GetPlanStatuses(DateTime.Today, _settings.GetInt("maint.soon_percent") / 100m);
        _eq.ItemsSource = _equipment; _pEq.ItemsSource = _equipment; _eq.SelectedItem = _equipment.FirstOrDefault(e => e.Id == selEq) ?? _equipment.FirstOrDefault();
        var fl = new List<MaintEquipment> { new(0, "", "الكل", "", "NONE", true) }; fl.AddRange(all); int fsel = (_fEq.SelectedItem as MaintEquipment)?.Id ?? 0; _fEq.ItemsSource = fl; _fEq.SelectedItem = fl.FirstOrDefault(e => e.Id == fsel) ?? fl[0];
        _pEq.SelectedItem ??= _equipment.FirstOrDefault();
        string Lbl(DueState s) => s switch { DueState.Overdue => "متأخرة", DueState.Soon => "قريبة", _ => "سليمة" };
        _dueGrid.ItemsSource = _statuses.Select(s => new PlanRow(Lbl(s.State), s.EquipmentName, s.Plan.Task, MaintText.Kind(s.Plan.Kind), s.LastDone.ToString("yyyy-MM-dd", Inv), s.Detail, s.State, s.Plan.Id, s.Plan.EquipmentId, s.Plan.Kind)).ToList();
        if (selPlan is int sp) _dueGrid.SelectedItem = ((IEnumerable<PlanRow>)_dueGrid.ItemsSource).FirstOrDefault(x => x.PlanId == sp);
        int over = _statuses.Count(s => s.State == DueState.Overdue), soon = _statuses.Count(s => s.State == DueState.Soon);
        _dueSummary.Text = over == 0 && soon == 0 ? "لا توجد مهام صيانة مستحقة الآن." : $"متأخرة: {over} — قريبة: {soon}";
        _dueSummary.SetResourceReference(TextBlock.ForegroundProperty, over > 0 ? "Danger" : soon > 0 ? "Warn" : "Ok");
        var usage = _store.GetUsages(all);
        _eqGrid.ItemsSource = all.Select(e => new EquipRow(e.Id, e.Code, e.Name, e.Group, e.RuntimeSource switch { "NONE" => "بدون", "BATCH" => "مدة الصبّات", var s => "مخارج: " + s[5..] }, $"{usage[e.Id].Batches} صبّة — {usage[e.Id].M3:0.#} م³" + (e.RuntimeSource == "NONE" ? "" : $" — {usage[e.Id].Hours:0.#} ساعة"), e.Active ? "نعم" : "لا")).ToList();
        var names = all.ToDictionary(e => e.Id, e => e.Name);
        _planGrid.ItemsSource = _plans.Select(p => new PlanAdminRow(p.Id, names.GetValueOrDefault(p.EquipmentId, "?"), p.Task, MaintText.Kind(p.Kind),
            string.Join(" أو ", new[] { p.EveryDays is { } d ? $"{d} يوم" : "", p.EveryHours is { } h ? $"{h:0.#} ساعة" : "", p.EveryBatches is { } b ? $"{b} صبّة" : "", p.EveryM3 is { } m ? $"{m:0.#} م³" : "" }.Where(x => x.Length > 0)), p.Active ? "نعم" : "لا")).ToList();
        FillPlans(); ReloadLog();
    }
    private string _lastWho = "";
}
