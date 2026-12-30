using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Propeton.Domain;
using Propeton.Infrastructure.Database;
using Propeton.Infrastructure.Reports;

namespace Propeton.Desktop.Views;

internal static class CementUi
{
    public static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    public static string T(decimal kg) => (kg / 1000m).ToString("0.00", Inv);
    public static string Signed(decimal kg) => (kg < 0 ? "−" : "+") + Math.Abs(kg / 1000m).ToString("0.00", Inv);
    public static bool TryTons(string s, out decimal kg)
    {
        kg = 0; s = (s ?? "").Trim().Replace(',', '.'); if (s.Length == 0) return true;
        if (!decimal.TryParse(s, NumberStyles.Number, Inv, out var t)) return false; kg = Math.Round(t * 1000m, 0); return true;
    }
    public static TextBlock Lbl(string t, double size = 13, bool bold = false, Brush? fg = null) => new() { Text = t, FontSize = size, FontWeight = bold ? FontWeights.Bold : FontWeights.Normal, Foreground = Ui.F(fg ?? Brushes.Black), VerticalAlignment = VerticalAlignment.Center };
}

/// <summary>Purchase invoices of cement. One invoice can be split over several silos (e.g. half in silo 1, half in silo 2).</summary>
public sealed class CementPurchasesView : UserControl
{
    private readonly SqlitePlantStore _store; private readonly SettingsService _settings;
    private readonly DatePicker _date = new() { SelectedDate = DateTime.Today, Width = 130 };
    private readonly TextBox _doc = new() { Width = 120 }, _sup = new() { Width = 160 }, _note = new() { Width = 200 };
    private readonly TextBox[] _t = Enumerable.Range(0, 4).Select(_ => new TextBox { Width = 80, Text = "" }).ToArray();
    private readonly TextBlock _sum = new() { FontSize = 16, FontWeight = FontWeights.Bold }, _msg = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
    private readonly DataGrid _grid = new() { AutoGenerateColumns = false, IsReadOnly = true, CanUserAddRows = false, Margin = new Thickness(0, 10, 0, 0) };
    private IReadOnlyList<CementPurchase> _list = Array.Empty<CementPurchase>();
    public event Action? Changed;

    public CementPurchasesView(SqlitePlantStore store, SettingsService settings)
    {
        _store = store; _settings = settings; FlowDirection = FlowDirection.RightToLeft;
        var root = new DockPanel { Margin = new Thickness(18) };
        var top = new StackPanel();
        top.Children.Add(new TextBlock { Text = "مشتريات الإسمنت (فواتير الشراء)", FontSize = 26, FontWeight = FontWeights.Bold });
        top.Children.Add(new TextBlock { Text = "أدخل كل فاتورة وكم طناً نزل منها في كل سيلو. يمكن تقسيم الفاتورة على أكثر من سيلو (اكتب كمية في كل سيلو). الكميات بالطن.", Foreground = Ui.Tok("FgMuted"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 10) });
        var r1 = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        void Add(WrapPanel p, string l, FrameworkElement e) { p.Children.Add(CementUi.Lbl(l)); e.Margin = new Thickness(6, 0, 16, 0); p.Children.Add(e); }
        Add(r1, "التاريخ", _date); Add(r1, "رقم الفاتورة", _doc); Add(r1, "المورّد", _sup); Add(r1, "ملاحظة", _note);
        var r2 = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        for (int i = 0; i < 4; i++) { Add(r2, $"سيلو {i + 1} (طن)", _t[i]); _t[i].TextChanged += (_, _) => UpdateSum(); }
        r2.Children.Add(CementUi.Lbl("إجمالي الفاتورة: ", 15, true)); r2.Children.Add(_sum);
        var save = new Button { Content = "حفظ الفاتورة", Padding = new Thickness(18, 6, 18, 6), Margin = new Thickness(0, 0, 8, 0) }; save.Click += (_, _) => Save();
        var del = new Button { Content = "حذف الفاتورة المحددة", Padding = new Thickness(14, 6, 14, 6) }; del.Click += (_, _) => Delete();
        var btns = new StackPanel { Orientation = Orientation.Horizontal }; btns.Children.Add(save); btns.Children.Add(del);
        top.Children.Add(r1); top.Children.Add(r2); top.Children.Add(btns); top.Children.Add(_msg); DockPanel.SetDock(top, Dock.Top); root.Children.Add(top);
        Col("التاريخ", "[0]"); Col("رقم الفاتورة", "[1]"); Col("المورّد", "[2]"); for (int i = 0; i < 4; i++) Col($"سيلو {i + 1} (طن)", $"[{3 + i}]"); Col("الإجمالي (طن)", "[7]"); Col("ملاحظة", "[8]");
        root.Children.Add(_grid); Content = root; Reload();
    }
    private void Col(string h, string path) => _grid.Columns.Add(new DataGridTextColumn { Header = h, Binding = new System.Windows.Data.Binding(path) { Mode = System.Windows.Data.BindingMode.OneWay } });
    private bool Read(out decimal[] kg)
    {
        kg = new decimal[4];
        for (int i = 0; i < 4; i++) if (!CementUi.TryTons(_t[i].Text, out kg[i])) return false;
        return true;
    }
    private void UpdateSum() { _sum.Text = Read(out var kg) ? CementUi.T(kg.Sum()) + " طن" : "—"; }
    public void Reload()
    {
        _list = _store.ListCementPurchases(); var start = _store.GetCementLedgerStart();
        _grid.ItemsSource = _list.Select(p => new[] { p.Date.ToString("yyyy-MM-dd") + (p.Date.Date < start ? " ⚠ قبل بداية الجرد" : ""), p.DocNo, p.Supplier, CementUi.T(p.ForSilo(1)), CementUi.T(p.ForSilo(2)), CementUi.T(p.ForSilo(3)), CementUi.T(p.ForSilo(4)), CementUi.T(p.TotalKg), p.Note }).ToList();
        UpdateSum();
    }
    private void Save()
    {
        if (!Read(out var kg)) { _msg.Text = "كمية غير صالحة — اكتب أرقاماً فقط."; _msg.Foreground = Ui.F(Brushes.Firebrick); return; }
        var err = CementStock.Validate(_doc.Text, kg); if (err != null) { _msg.Text = err; _msg.Foreground = Ui.F(Brushes.Firebrick); return; }
        var date = (_date.SelectedDate ?? DateTime.Today).Date;
        try { _store.AddCementPurchase(date, _doc.Text, _sup.Text, _note.Text, kg); } catch (Exception ex) { _msg.Text = "تعذّر الحفظ: " + ex.Message; _msg.Foreground = Ui.F(Brushes.Firebrick); return; }
        string warn = ""; double cap = _settings.GetInt("silo.capacity_t");
        var bal = _store.GetCementBalances(); var over = bal.Where(b => (double)b.BalanceKg / 1000 > cap).Select(b => "سيلو " + b.Silo).ToList();
        if (over.Count > 0) warn = $" — تنبيه: رصيد {string.Join("، ", over)} صار أكبر من سعته ({cap:0} طن)؛ راجع التوزيع.";
        if (date < _store.GetCementLedgerStart()) warn += " — تنبيه: تاريخ الفاتورة قبل بداية الجرد فلن تُحسب في الرصيد.";
        _msg.Text = "تم حفظ الفاتورة." + warn; _msg.Foreground = Ui.F(warn == "" ? Brushes.DarkGreen : Brushes.DarkOrange);
        _doc.Text = ""; _note.Text = ""; foreach (var t in _t) t.Text = ""; Reload(); Changed?.Invoke();
    }
    private void Delete()
    {
        int i = _grid.SelectedIndex; if (i < 0 || i >= _list.Count) { _msg.Text = "اختر فاتورة من الجدول أولاً."; _msg.Foreground = Ui.F(Brushes.Gray); return; }
        var p = _list[i];
        if (MessageBox.Show($"حذف الفاتورة {p.DocNo} ({CementUi.T(p.TotalKg)} طن) بتاريخ {p.Date:yyyy-MM-dd}؟ سينقص رصيد السيلوهات.", "تأكيد الحذف", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        _store.DeleteCementPurchase(p.Id); _msg.Text = "حُذفت الفاتورة."; _msg.Foreground = Ui.F(Brushes.Gray); Reload(); Changed?.Invoke();
    }
}

/// <summary>Four silo drawings with their balance (positive or negative) = opening + purchases − cement poured (cement n = silo n).</summary>
public sealed class CementStockView : UserControl
{
    private readonly SqlitePlantStore _store; private readonly SettingsService _settings;
    private readonly Canvas _cv = new() { Width = 800, Height = 490, Background = Ui.Bg(Brushes.White) };
    private readonly DatePicker _start = new() { Width = 130 };
    private readonly TextBox[] _open = Enumerable.Range(0, 4).Select(_ => new TextBox { Width = 90 }).ToArray();
    private readonly TextBlock _msg = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
    private IReadOnlyList<SiloBalance> _bal = Array.Empty<SiloBalance>(); private IReadOnlyList<SiloForecast> _fc = Array.Empty<SiloForecast>();
    public Func<IReadOnlyList<SiloSensor>?>? Sensors { get; set; }
    private readonly System.Windows.Threading.DispatcherTimer _tick = new() { Interval = TimeSpan.FromSeconds(2) };
    private string _lastSensors = "";

    private readonly TextBlock _loose = new() { FontWeight = FontWeights.Bold, Foreground = Brushes.DarkOrange, TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
    public CementStockView(SqlitePlantStore store, SettingsService settings)
    {
        _store = store; _settings = settings; FlowDirection = FlowDirection.RightToLeft;
        var top = new StackPanel();
        top.Children.Add(new TextBlock { Text = "رصيد سيلوهات الإسمنت", FontSize = 26, FontWeight = FontWeights.Bold });
        top.Children.Add(new TextBlock { Text = "الرصيد = الجرد الافتتاحي + المشتريات − الإسمنت المصروف في الصبّات (إسمنت n = سيلو n، يُحسب تلقائياً من الصبّات المسجلة). يظهر بالموجب أو السالب.", Foreground = Ui.Tok("FgMuted"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 8) });
        var bar = new WrapPanel();
        bar.Children.Add(CementUi.Lbl("بداية الجرد ")); _start.Margin = new Thickness(6, 0, 14, 0); bar.Children.Add(_start);
        for (int i = 0; i < 4; i++)
        {   // a label never wraps away from its box
            var pair = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 2) };
            pair.Children.Add(CementUi.Lbl($"افتتاحي سيلو {i + 1} (طن) ")); _open[i].Margin = new Thickness(6, 0, 12, 0); pair.Children.Add(_open[i]); bar.Children.Add(pair);
        }
        var actions = new WrapPanel();
        Button B(string t, Action a) { var b = new Button { Content = t, Padding = new Thickness(14, 5, 14, 5), Margin = new Thickness(0, 4, 8, 0) }; b.Click += (_, _) => a(); actions.Children.Add(b); return b; }
        B("حفظ الجرد الافتتاحي", SaveOpening); B("تحديث", Reload); B("طباعة / HTML", () => ReportGrid.Print(AsTable(), _settings.Get("general.plant_name"), "رصيد السيلوهات")); B("تصدير CSV", () => ReportGrid.Export(AsTable(), _settings.Get("general.plant_name"), ""));
        top.Children.Add(bar); top.Children.Add(actions); top.Children.Add(_msg); top.Children.Add(_loose);
        var dock = new DockPanel { Margin = new Thickness(18) }; DockPanel.SetDock(top, Dock.Top); dock.Children.Add(top);
        dock.Children.Add(new ScrollViewer { Content = new Viewbox { Child = _cv, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly, HorizontalAlignment = HorizontalAlignment.Center }, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Content = dock; Reload();
        _tick.Tick += (_, _) => { var k = SensorKey(); if (k != _lastSensors) { _lastSensors = k; Draw(); } };
        Loaded += (_, _) => _tick.Start(); Unloaded += (_, _) => _tick.Stop();
    }
    private string SensorKey() => Sensors?.Invoke() is { } l ? string.Join(",", l.Select(x => $"{x.Max}/{x.Min}")) : "-";
    private ReportTable AsTable()
    {
        var rows = _bal.Select(b => new[] { "سيلو " + b.Silo, CementUi.T(b.OpeningKg), CementUi.T(b.PurchasedKg), CementUi.T(b.ConsumedKg), CementUi.Signed(b.BalanceKg) }).ToList();
        return new ReportTable("رصيد سيلوهات الإسمنت (طن) — من " + _store.GetCementLedgerStart().ToString("yyyy-MM-dd"), new[] { "السيلو", "افتتاحي", "مشتريات", "مصروف", "الرصيد" }, rows,
            new[] { "المجموع", CementUi.T(_bal.Sum(b => b.OpeningKg)), CementUi.T(_bal.Sum(b => b.PurchasedKg)), CementUi.T(_bal.Sum(b => b.ConsumedKg)), CementUi.Signed(_bal.Sum(b => b.BalanceKg)) });
    }
    private void SaveOpening()
    {
        var kg = new decimal[4];
        for (int i = 0; i < 4; i++) if (!CementUi.TryTons(_open[i].Text, out kg[i])) { _msg.Text = "كمية غير صالحة."; _msg.Foreground = Ui.F(Brushes.Firebrick); return; }
        var d = (_start.SelectedDate ?? DateTime.Today).Date;
        if (MessageBox.Show("تغيير بداية الجرد/الأرصدة الافتتاحية يعيد حساب الرصيد من التاريخ " + d.ToString("yyyy-MM-dd") + " (مشتريات وصبّات ما قبله لا تُحسب). متابعة؟", "تأكيد", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        _store.SetCementLedgerStart(d); _store.SetCementOpening(kg); _msg.Text = "تم حفظ الجرد الافتتاحي."; _msg.Foreground = Ui.F(Brushes.DarkGreen); Reload(false);
    }
    public void Reload() => Reload(true);
    private void Reload(bool fillInputs)
    {
        if (fillInputs) { _start.SelectedDate = _store.GetCementLedgerStart(); var o = _store.GetCementOpening(); for (int i = 0; i < 4; i++) _open[i].Text = (o[i] / 1000m).ToString("0.###", CementUi.Inv); }
        _bal = _store.GetCementBalances(); try { _fc = _store.GetCementForecast(); } catch { _fc = Array.Empty<SiloForecast>(); } Draw();
    }
    private void Draw()
    {
        _cv.Children.Clear();
        var from = _store.GetCementLedgerStart();
        decimal loose = _store.LoadConsumption(new DateTimeOffset(from), DateTimeOffset.Now.AddDays(1)).SelectMany(r => r.Items).Where(i => i.Material == Propeton.Domain.ConsumptionItem.UnallocatedCement).Sum(i => i.ActualKg);
        _loose.Visibility = loose > 0 ? Visibility.Visible : Visibility.Collapsed;
        _loose.Text = $"⚠ {CementUi.T(loose)} طن إسمنت مصروف لم يُعرف من أي سايلو (تحويل دون قراءة وزن): غير مخصوم من أي رصيد.";
        double cap = Math.Max(1, _settings.GetInt("silo.capacity_t")), lowPct = _settings.GetInt("silo.low_pct");
        const double bodyW = 120, bodyH = 230, y0 = 50; var sens = Sensors?.Invoke();
        for (int i = 0; i < 4; i++)
        {
            var b = _bal[i]; double x = 30 + i * 190, tons = (double)b.BalanceKg / 1000, frac = Math.Clamp(tons / cap, 0, 1);
            bool neg = b.BalanceKg < 0, over = tons > cap, low = !neg && tons / cap * 100 < lowPct;
            string fill = neg ? "#E57373" : over ? "#F2A900" : low ? "#F4A261" : "#4A90D9";
            Add(new Rectangle { Width = bodyW, Height = bodyH, Fill = Ui.Bg(neg ? Brush("#FDECEA") : Brush("#EEF2F5")), Stroke = Ui.Bd(Brush(neg ? "#C62828" : over ? "#C77700" : "#51606E")), StrokeThickness = 2.5, RadiusX = 4, RadiusY = 4 }, x, y0);
            if (frac > 0) Add(new Rectangle { Width = bodyW - 5, Height = (bodyH - 5) * frac, Fill = Ui.Bg(Brush(fill)) }, x + 2.5, y0 + bodyH - 2.5 - (bodyH - 5) * frac);
            if (neg) Add(new Rectangle { Width = bodyW - 5, Height = (bodyH - 5) * Math.Clamp(-tons / cap, 0, 1), Fill = Ui.Bg(Brush("#C62828")), Opacity = .35 }, x + 2.5, y0 + 2.5);
            Add(new Polygon { Points = new PointCollection { new(x, y0 + bodyH), new(x + bodyW, y0 + bodyH), new(x + bodyW / 2 + 14, y0 + bodyH + 40), new(x + bodyW / 2 - 14, y0 + bodyH + 40) }, Fill = Ui.Bg(Brush("#8A97A3")), Stroke = Ui.Bd(Brush("#51606E")), StrokeThickness = 2 }, 0, 0);
            Add(Txt("سيلو " + (i + 1), 17, true, "#1D2B3A", bodyW), x, 14);
            // one column inside the silo: a long warning wraps and pushes what follows instead of running over it
            var body = new StackPanel { Width = bodyW - 8 };
            string amount = (neg ? "−" : "") + Math.Abs(tons).ToString("#,0.00", CementUi.Inv);
            body.Children.Add(Txt(amount + " طن", amount.Length > 8 ? 16 : 20, true, neg ? "#B71C1C" : "#10253F", bodyW - 8));   // a large figure stays whole
            body.Children.Add(Txt("رصيد دفتري (ليس قياساً)", 10, false, "#51606E", bodyW - 8));
            string status = neg ? "⚠ عجز: خرج أكثر من المسجّل" : over ? "⚠ فوق السعة" : low ? "⚠ منخفض" : "";
            if (status != "") body.Children.Add(Txt(status, 12, true, neg ? "#B71C1C" : "#9A5B00", bodyW - 8));
            body.Children.Add(Txt(StockForecastText.Line(_fc.FirstOrDefault(f => f.Silo == i + 1)), 11, false, "#10253F", bodyW - 8));
            Add(new Border { Width = bodyW - 8, Padding = new Thickness(0, 2, 0, 2), Background = Ui.Bg(Brush("#E6FFFFFF")), CornerRadius = new CornerRadius(4), Child = body }, x + 4, y0 + 56);
            var below = new StackPanel { Width = 178 };
            below.Children.Add(Txt($"افتتاحي {Tons(b.OpeningKg)}\nمشتريات +{Tons(b.PurchasedKg)}\nمصروف −{Tons(b.ConsumedKg)}", 12, false, "#33424F", 178));
            Add(below, x - 29, y0 + bodyH + 46);
            var sn = sens is not null && i < sens.Count ? sens[i] : null;
            string St(bool? v, string on) => v is null ? "—" : v == true ? on : "عادي";
            string conflict = sn?.Max == true && tons / cap < 0.5 ? "\n⚠ حساس الامتلاء فعّال والرصيد المسجّل منخفض" : sn?.Min == true && tons / cap > 0.3 ? "\n⚠ حساس الحد الأدنى فعّال والرصيد المسجّل مرتفع" : "";
            Add(new Ellipse { Width = 13, Height = 13, Fill = Ui.Bg(Brush(sn?.Max == true ? "#1E8F5A" : "#B0B8BF")), Stroke = Ui.Bd(Brushes.White), StrokeThickness = 1.5 }, x + bodyW - 8, y0 - 6);
            Add(new Ellipse { Width = 13, Height = 13, Fill = Ui.Bg(Brush(sn?.Min == true ? "#D9534F" : "#B0B8BF")), Stroke = Ui.Bd(Brushes.White), StrokeThickness = 1.5 }, x + bodyW - 8, y0 + bodyH - 8);
            below.Children.Add(Txt(sens is null ? "حساسات المستوى: لا قراءة حية" : $"حساس أعلى: {St(sn?.Max, "ممتلئ")}  |  أدنى: {St(sn?.Min, "منخفض")}{conflict}", 11, true, conflict != "" ? "#9A5B00" : "#51606E", 178));
        }
        var total = _bal.Sum(b => b.BalanceKg);
        Add(new Border { Width = 740, Height = 44, CornerRadius = new CornerRadius(4), Background = Ui.Bg(Brush(total < 0 ? "#B71C1C" : "#0F6F73")), Child = new TextBlock { Text = "إجمالي الإسمنت الموجود: " + (total < 0 ? "−" : "") + Math.Abs(total / 1000m).ToString("#,0.00", CementUi.Inv) + " طن   (سعة السيلو الواحد " + cap.ToString("0") + " طن)", Foreground = Ui.F(Brushes.White), FontSize = 19, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } }, 30, 438);
    }
    private static string Tons(decimal kg) => (kg / 1000m).ToString("#,0.00", CementUi.Inv);
    private static Brush Brush(string hex) => (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
    private TextBlock Txt(string t, double size, bool bold, string color, double width) => new() { Text = t, FontSize = size, FontWeight = bold ? FontWeights.Bold : FontWeights.Normal, Foreground = Ui.F(Brush(color)), Width = width, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, FlowDirection = FlowDirection.RightToLeft };
    private void Add(UIElement e, double x, double y) { Canvas.SetLeft(e, x); Canvas.SetTop(e, y); _cv.Children.Add(e); }
}
