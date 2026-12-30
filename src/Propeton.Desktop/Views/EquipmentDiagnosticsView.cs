using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using Microsoft.Win32;
using Propeton.Infrastructure.Database;
using Propeton.Infrastructure.Diagnostics;
using Propeton.Domain;
using Propeton.Desktop.ViewModels;
using Propeton.Infrastructure.Plc;

namespace Propeton.Desktop.Views;

/// <summary>Equipment diagnosis workbench, OFFLINE ONLY. Never opens COM or actuates a motor/valve.</summary>
public sealed class EquipmentDiagnosticsView : UserControl
{
    private readonly SqlitePlantStore _store;
    private readonly TagCatalog _legacyCatalog;
    private readonly IReadOnlyDictionary<string, string> _reference04;
    private readonly Dictionary<string, DiagnosticCheck> _results = new(StringComparer.Ordinal);
    private readonly DataGrid _grid = new();
    private readonly TextBlock _details = new() { TextWrapping = TextWrapping.Wrap, FontSize = 14 };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, FontSize = 13 };
    private readonly TextBox _search = new() { MinWidth = 210 };
    private readonly List<DiagnosticListRow> _rows;
    private readonly MonitorViewModel? _monitor;
    private readonly EquipmentTestService _tests;
    private readonly ComboBox _cmd = new() { MinWidth = 230, Margin = new Thickness(0,0,8,0) };

    private sealed class DiagnosticListRow
    {
        public EquipmentDiagnostic Item { get; }
        public string Area => Item.Area;
        public string Title => Item.Title;
        public string Symbols => Item.SymbolNames.Count == 0 ? "—" : string.Join(", ", Item.SymbolNames);
        public string Status { get; set; } = "لم يُفحص";
        public DiagnosticListRow(EquipmentDiagnostic item) => Item = item;
    }

    public EquipmentDiagnosticsView(TagCatalog catalog, SqlitePlantStore store, MonitorViewModel? monitor = null)
    {
        _legacyCatalog = catalog; _store = store; _monitor = monitor;
        _reference04 = EquipmentDiagnostics.LoadHistorical04TAddresses();
        _tests = new EquipmentTestService(catalog, _reference04, store, Environment.UserName);
        _rows = EquipmentDiagnostics.Catalog.Select(x => new DiagnosticListRow(x)).ToList();
        FlowDirection = FlowDirection.RightToLeft;
        Background = Brushes.Transparent;
        Build();
        ApplyFilter();
    }

    private static SolidColorBrush Brush(string color) => (SolidColorBrush)new BrushConverter().ConvertFromString(color)!;
    private static TextBlock Label(string value, double font, bool bold = false) => new()
    {
        Text = value, FontSize = font, TextWrapping = TextWrapping.Wrap,
        Foreground = Ui.F(Brush("#18324B")), FontWeight = bold ? FontWeights.Bold : FontWeights.Normal
    };
    private static Button MakeButton(string value, RoutedEventHandler action, string background)
    {
        var b = new Button { Content = value, Background = Ui.Bg(Brush(background)), Foreground = Ui.F(Brushes.White), Margin = new Thickness(0,0,8,6), Padding = new Thickness(16,8,16,8), MinHeight = 36 };
        b.Click += action; return b;
    }

    /// <summary>Timings since the program started (the last 512 of each). Reading them sends nothing to the PLC.</summary>
    private void ShowPerformance()
    {
        var all = Propeton.Infrastructure.Diagnostics.PerfStats.Snapshot();
        _details.Text = "أداء الاتصال والواجهة (ms)\n\n" + (all.Count == 0 ? "لا قياسات بعد." : string.Join("\n\n", all.Select(x =>
            $"{x.Label}\n   Average {x.Average:0} ms · P50 {x.P50:0} ms · P95 {x.P95:0} ms\n   P99 {x.P99:0} ms · Maximum {x.Max:0} ms · Samples {x.Samples}")))
            + $"\n\nإطارات القراءة: {Propeton.Infrastructure.Diagnostics.PerfStats.Frames} · انتهت مهلتها: {Propeton.Infrastructure.Diagnostics.PerfStats.Timeouts}";
    }

    private void Build()
    {
        var root = new DockPanel { Margin = new Thickness(16) };
        Content = root;
        var header = new StackPanel { Margin = new Thickness(0,0,0,12) };
        header.Children.Add(Label("مركز تشخيص المجبل — معدات وموازين وسيور", 24, true));
        header.Children.Add(new TextBlock {
            Text = "ثلاثة أنواع نتائج منفصلة: Offline Mapping / Online Readback (PLC حقيقي) / Engineer-Functional (أمر مسجّل واحد على PLC حقيقي بعد اعتماد المهندس)",
            FontSize = 14, FontWeight = FontWeights.Bold, Foreground = Ui.F(Brush("#9B3C20")), Margin = new Thickness(0,5,0,0)
        });
        header.Children.Add(new TextBlock {
            Text = "المصدر: رموز PI150-04T التاريخية مقارنة بكتالوج 04T المضمّن (فحص اتساق وليس اختبار أجهزة). الخلاط في الخدمة (قراءة فقط). لا يعني تطابق العناوين صلاحية تشغيل المعدات.",
            FontSize = 13, Foreground = Ui.F(Brush("#52667A")), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,5,0,0)
        });
        DockPanel.SetDock(header, Dock.Top); root.Children.Add(header);
        var toolbar = new WrapPanel { Margin = new Thickness(0,0,0,10) };
        var t = Label("بحث: ",14); t.VerticalAlignment=VerticalAlignment.Center; toolbar.Children.Add(t);
        _search.Width = 240; _search.VerticalAlignment = VerticalAlignment.Center; _search.Margin = new Thickness(0,0,12,0); _search.TextChanged += (_,_) => ApplyFilter(); toolbar.Children.Add(_search);
        // three kinds of action, each framed and named: what only reads files, what reads the PLC, and what sends a command to it
        WrapPanel Group(string caption, string color)
        {
            var inside = new WrapPanel();
            var box = new StackPanel(); box.Children.Add(new TextBlock { Text = caption, FontSize = 12, FontWeight = FontWeights.Bold, Foreground = Ui.F(Brush(color)), Margin = new Thickness(0,0,0,4) }); box.Children.Add(inside);
            toolbar.Children.Add(new Border { Child = box, BorderBrush = Ui.Bd(Brush(color)), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Padding = new Thickness(8,4,0,0), Margin = new Thickness(0,0,8,6) });
            return inside;
        }
        var local = Group("محلياً — ملفات المشروع فقط", "#146A74");
        local.Children.Add(MakeButton("فحص جميع الخرائط Offline", (_,_) => Run(_rows), "#146A74"));
        local.Children.Add(MakeButton("فحص العنصر المحدد", (_,_) => { if (_grid.SelectedItem is DiagnosticListRow r) Run(new[]{r}); }, "#1E5B9B"));
        local.Children.Add(MakeButton("تصدير النتائج CSV", (_,_) => Export(), "#334E68"));
        local.Children.Add(MakeButton("أداء الاتصال", (_,_) => ShowPerformance(), "#4A5568"));
        var reading = Group("قراءة من PLC الحقيقي", "#2D7A4F");
        reading.Children.Add(MakeButton("قراءة Online (PLC حقيقي)", async (_,_) => await RunReadbackAsync(), "#2D7A4F"));
        if (_monitor is not null)
        {
            foreach (var c in _monitor.Registry.All.Where(c => c.Status != CommandStatus.OutOfService)) _cmd.Items.Add(c.CommandId);
            _cmd.SelectedIndex = 0;
            var writing = Group("أمر على PLC الحقيقي (مهندس)", "#9B3C20");
            _cmd.Margin = new Thickness(0,0,8,6); writing.Children.Add(_cmd);
            writing.Children.Add(MakeButton("اختبار وظيفي (مهندس — حقيقي)", async (_,_) => await RunFunctionalAsync(), "#9B3C20"));
        }
        DockPanel.SetDock(toolbar, Dock.Top); root.Children.Add(toolbar);

        _status.Text = "جاهز لفحص ملفات المشروع فقط؛ لم يُفحص أي جهاز حقيقي.";
        _status.Foreground = Ui.F(Brush("#7B4E20")); _status.Margin = new Thickness(0,0,0,9);
        DockPanel.SetDock(_status, Dock.Bottom); root.Children.Add(_status);

        var body = new Grid(); body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
        _grid.AutoGenerateColumns = false; _grid.IsReadOnly = true; _grid.MinHeight = 250;
        _grid.SelectionChanged += (_,_) => ShowSelection();
        var wrap = new Style(typeof(TextBlock)); wrap.Setters.Add(new Setter(TextBlock.TextWrappingProperty, TextWrapping.Wrap));   // long equipment names are shown whole
        _grid.RowHeight = double.NaN;
        _grid.Columns.Add(new DataGridTextColumn { Header = "المجموعة", Binding = new Binding("Area"), Width = 110, ElementStyle = wrap });
        _grid.Columns.Add(new DataGridTextColumn { Header = "الاختبار", Binding = new Binding("Title"), Width = new DataGridLength(1, DataGridLengthUnitType.Star), MinWidth = 180, ElementStyle = wrap });
        _grid.Columns.Add(new DataGridTextColumn { Header = "نتيجة فحص التعريف", Binding = new Binding("Status"), Width = 150, ElementStyle = wrap });
        Grid.SetColumn(_grid,0); body.Children.Add(_grid);
        var detailCard = new Border { Background = Ui.Bg(Brushes.White), BorderBrush = Ui.Bd(Brush("#CBD9E6")), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(15), Margin = new Thickness(12,0,0,0) };
        var detailsStack = new StackPanel(); detailsStack.Children.Add(Label("إجراءات التحقق والمخاطر", 18, true));
        _details.Margin = new Thickness(0,12,0,0); detailsStack.Children.Add(_details);
        detailsStack.Children.Add(new TextBlock {
            Text = "التشغيل الميداني: مراجعة متطلبات الأمان ونسخة البرنامج المحمّل في CPU، ثم اختبار موقع بإجراءات تصريح مستقلة. هذه الشاشة لا يمكنها تشغيل الأجهزة.",
            FontSize = 12, Foreground = Ui.F(Brush("#9B3C20")), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,18,0,0)
        });
        detailCard.Child = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = detailsStack };
        Grid.SetColumn(detailCard,1); body.Children.Add(detailCard); root.Children.Add(body);
        _grid.SelectedItem = _rows.FirstOrDefault();
    }
    private void ApplyFilter()
    {
        if (_grid is null || _rows is null) return;
        string q = _search.Text.Trim();
        _grid.ItemsSource = _rows.Where(r => q.Length == 0 || (r.Area+" "+r.Title+" "+r.Symbols).Contains(q,StringComparison.OrdinalIgnoreCase)).ToList();
    }
    private void ShowSelection()
    {
        if (_grid.SelectedItem is not DiagnosticListRow r) { _details.Text = "اختر اختبارًا من القائمة."; return; }
        var signals = r.Item.SymbolNames.Count == 0 ? "لا توجد إشارات محددة" :
            string.Join("\n", r.Item.SymbolNames.Select(n => n + " : " + (_reference04.TryGetValue(n,out var addr) ? addr : "مفقود")));
        _details.Text = r.Title + "\n\nخطة المراجعة:\n" + r.Item.FieldProcedure +
            "\n\nرموز مرشحة من CXT التاريخي:\n" + signals +
            "\n\nنتيجة فحص الملف:\n" + (_results.TryGetValue(r.Item.Id,out var v) ? v.Details : "لم يُنفذ الفحص المحلي بعد");
    }
    private static string OutcomeAr(EquipmentOutcome o) => o switch { EquipmentOutcome.Pass => "نجح", EquipmentOutcome.Fail => "فشل", EquipmentOutcome.NotRun => "لم يُنفّذ (رُفض)", EquipmentOutcome.FieldRequired => "يتطلب إثباتًا ميدانيًا", _ => "معطّل — محظور" };
    private async Task RunReadbackAsync()
    {
        if (_monitor is null || _grid.SelectedItem is not DiagnosticListRow r) { _status.Text = "اختر عنصرًا (والمراقبة غير متاحة؟)."; return; }
        try
        {
            var run = await _tests.RunOnlineReadbackAsync(r.Item, _monitor.LiveReader);
            r.Status = "Readback[" + run.DataMode + "]: " + OutcomeAr(run.Outcome); ApplyFilter();
            _details.Text = r.Title + "\n\n[ONLINE_READBACK / " + run.DataMode + "]\n" + run.ObservedState + "\n\n" + run.Notes;
            _status.Text = "قراءة وسوم فقط (" + run.DataMode + ") — لا تثبت سلامة الجهاز الفيزيائي.";
        }
        catch (Exception ex) { _status.Text = "تعذرت القراءة: " + ex.Message; }
    }
    private async Task RunFunctionalAsync()
    {
        if (_monitor is null || _grid.SelectedItem is not DiagnosticListRow r || _cmd.SelectedItem is not string cmd) return;
        if (MessageBox.Show($"سيُرسَل الأمر المسجّل {cmd} إلى الـPLC الحقيقي مرة واحدة (قد يحرّك المعدات). متابعة؟", "اختبار وظيفي", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        try
        {
            if (!_monitor.IsAuthorized && (_monitor.EnsureAuthorized is null || !await _monitor.EnsureAuthorized())) { _status.Text = "لم يُعتمد التحكم الفعلي؛ لم يُرسل شيء."; return; }
            var run = await _tests.RunFunctionalAsync(r.Item, cmd, _monitor.Coordinator, _monitor.Operator, "REAL");
            r.Status = "Functional[REAL]: " + OutcomeAr(run.Outcome); ApplyFilter();
            _details.Text = r.Title + "\n\n[ENGINEER_FUNCTIONAL / REAL]\nالأمر: " + cmd + "\nالنتيجة: " + run.OutcomeCode + "\n" + run.Notes;
            _status.Text = "نتيجة اختبار وظيفي على PLC حقيقي بإشراف المهندس؛ المراقبة البصرية للمعدات مسؤوليته.";
        }
        catch (Exception ex) { _status.Text = "فشل الاختبار الوظيفي: " + ex.Message; }
    }
    private void Run(IEnumerable<DiagnosticListRow> selected)
    {
        int count = 0, disagreements = 0, locked = 0;
        try
        {
            foreach (var row in selected.ToList())
            {
                var result = EquipmentDiagnostics.CheckHistoricalDefinition(row.Item,_legacyCatalog,_reference04);
                if (row.Item.Id == "db")
                {
                    try { _store.VerifyIntegrity(); result = new DiagnosticCheck(DateTimeOffset.UtcNow,row.Item.Id,DiagnosticVerdict.LocalDatabaseOk,
                        "SQLite integrity_check / foreign_key_check نجح محليًا. هذا ليس اختبارًا للمعدات.",EquipmentDiagnostics.SourceId); }
                    catch(Exception ex) { result = new DiagnosticCheck(DateTimeOffset.UtcNow,row.Item.Id,DiagnosticVerdict.LocalDatabaseError,ex.Message,EquipmentDiagnostics.SourceId); }
                }
                _results[row.Item.Id] = result;
                row.Status = result.Verdict switch
                {
                    DiagnosticVerdict.HistoricalSymbolMatch => "متطابق Offline فقط",
                    DiagnosticVerdict.SymbolMismatch => "اختلاف ملفي",
                    DiagnosticVerdict.MixerOutOfService => "معطّل — محظور",
                    DiagnosticVerdict.LocalDatabaseOk => "SQLite سليم محليًا",
                    DiagnosticVerdict.LocalDatabaseError => "خطأ SQLite",
                    _ => "بحاجة إلى إثبات ميداني"
                };
                _store.RecordOfflineDiagnostic(result);
                if (row.Item.Id != "db") _tests.RunOfflineMapping(row.Item);
                if (result.Verdict is DiagnosticVerdict.SymbolMismatch or DiagnosticVerdict.LocalDatabaseError) disagreements++;
                if (result.Verdict == DiagnosticVerdict.MixerOutOfService) locked++;
                count++;
            }
            _status.Text = $"فحص Offline: {count} بند | خلافات: {disagreements} | معدات معطلة: {locked} | لا تشغيل فعلي ولا اتصال بـ PLC.";
            ApplyFilter(); ShowSelection();
        }
        catch(Exception ex) { _status.Text = "تعذر توثيق نتائج الفحص المحلي: " + ex.Message; }
    }
    private void Export()
    {
        var dlg = new SaveFileDialog { Filter="CSV UTF-8|*.csv", FileName="propeton-equipment-offline-diagnostics.csv" };
        if (dlg.ShowDialog()!=true) return;
        static string Esc(string s) => "\"" + s.Replace("\"", "\"\"").Replace("\r", " ").Replace("\n", " ") + "\"";
        var sb=new StringBuilder("Item,Area,Title,Verdict,TimestampUtc,Details,Reference,PhysicalTestPerformed\r\n");
        foreach (var row in _rows)
        {
            _results.TryGetValue(row.Item.Id,out var r);
            sb.AppendLine(string.Join(",", new[]{row.Item.Id,row.Area,row.Title,r?.Verdict.ToString()??"NOT_RUN",
                r?.CheckedAt.ToString("O",CultureInfo.InvariantCulture)??"",r?.Details??"",r?.Reference??"", "FALSE"}.Select(Esc)));
        }
        System.IO.File.WriteAllText(dlg.FileName,sb.ToString(),new UTF8Encoding(true));
        _status.Text = "تم تصدير تقرير فحص الملفات: " + dlg.FileName;
    }
}
