using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using Propeton.Domain;
using Propeton.Infrastructure.Database;
using Propeton.Infrastructure.Reports;

namespace Propeton.Desktop.Views;

public static class ReportGrid
{
    public static void Fill(DataGrid g, ReportTable t)
    {
        g.Columns.Clear(); g.AutoGenerateColumns = false; g.IsReadOnly = true;
        for (int i = 0; i < t.Headers.Length; i++) g.Columns.Add(new DataGridTextColumn { Header = t.Headers[i], Binding = new Binding($"[{i}]") { Mode = BindingMode.OneWay }, SortMemberPath = $"[{i}]", Width = new DataGridLength(1, DataGridLengthUnitType.Auto) });
        var rows = t.Rows.ToList(); if (t.Totals is not null) rows.Add(t.Totals);
        g.Tag = t; g.LoadingRow -= MarkTotals; g.LoadingRow += MarkTotals; g.Sorting -= OnSorting; g.Sorting += OnSorting; g.ItemsSource = rows;
    }
    // rows are recycled, so each one is set either way
    private static void MarkTotals(object? sender, DataGridRowEventArgs e) =>
        e.Row.FontWeight = sender is DataGrid { Tag: ReportTable { Totals: { } totals } } && ReferenceEquals(e.Row.Item, totals) ? FontWeights.Bold : FontWeights.Normal;
    private static void OnSorting(object sender, DataGridSortingEventArgs e)
    {
        var g = (DataGrid)sender;
        if (g.Tag is not ReportTable { Kinds.Length: > 0 }) return;   // a table that does not say what its columns hold sorts as before
        e.Handled = true;
        Sort(g, g.Columns.IndexOf(e.Column), e.Column.SortDirection == ListSortDirection.Ascending ? ListSortDirection.Descending : ListSortDirection.Ascending);
    }
    /// <summary>Orders by what a column holds (numbers, durations, times or text), rows without a value after the others and the totals row
    /// last, in both directions. Equal values keep the report's own order. The rows themselves are not changed.</summary>
    public static void Sort(DataGrid g, int column, ListSortDirection direction)
    {
        if (g.Tag is not ReportTable t || column < 0 || System.Windows.Data.CollectionViewSource.GetDefaultView(g.ItemsSource) is not ListCollectionView view) return;
        var order = new Dictionary<object, int>(ReferenceEqualityComparer.Instance);
        for (int i = 0; i < t.Rows.Count; i++) order[t.Rows[i]] = i;
        view.CustomSort = new RowOrder(column, column < t.Kinds.Length ? t.Kinds[column] : 'T', direction == ListSortDirection.Descending ? -1 : 1, t.Totals, order);
        foreach (var c in g.Columns) c.SortDirection = null;
        g.Columns[column].SortDirection = direction;
    }
    private sealed class RowOrder(int column, char kind, int sign, string[]? totals, Dictionary<object, int> order) : System.Collections.IComparer
    {
        public int Compare(object? a, object? b)
        {
            if (ReferenceEquals(a, b)) return 0;
            if (ReferenceEquals(a, totals)) return 1;
            if (ReferenceEquals(b, totals)) return -1;
            string x = ((string[])a!)[column], y = ((string[])b!)[column];
            int by = 0;
            if (kind is 'N' or 'R')
            {
                decimal? m = Value(x), n = Value(y);
                if (m is null != n is null) return m is null ? 1 : -1;
                if (m is not null) by = m.Value.CompareTo(n!.Value);
            }
            else
            {
                bool p = x is "" or "—", q = y is "" or "—";
                if (p != q) return p ? 1 : -1;
                by = kind == 'D' ? string.CompareOrdinal(x, y) : string.Compare(x, y, CultureInfo.GetCultureInfo("ar"), CompareOptions.None);
            }
            return by != 0 ? sign * by : order.GetValueOrDefault(a!).CompareTo(order.GetValueOrDefault(b!));
        }
        // the report writes its figures in the invariant culture, whatever the language of Windows
        private decimal? Value(string s)
        {
            if (kind == 'R')
            {
                decimal seconds = 0;
                foreach (var part in s.Split(':')) { if (!int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var n)) return null; seconds = seconds * 60 + n; }
                return seconds;
            }
            return decimal.TryParse(s.Split(' ')[0].TrimEnd('%'), NumberStyles.Number, CultureInfo.InvariantCulture, out var v) ? v : null;
        }
    }
    public static void Export(ReportTable t, string plant, string period)
    {
        var dlg = new Microsoft.Win32.SaveFileDialog { Filter = "CSV (Excel)|*.csv", FileName = $"{t.Title.Split('—')[0].Trim()}_{DateTime.Now:yyyyMMdd_HHmm}.csv" };
        if (dlg.ShowDialog() == true) File.WriteAllText(dlg.FileName, ReportService.ToCsv(t), new UTF8Encoding(true));
    }
    public static void Print(ReportTable t, string plant, string period)
    {
        string path = Path.Combine(Path.GetTempPath(), "propeton-report-" + Guid.NewGuid().ToString("N") + ".html");
        File.WriteAllText(path, ReportService.ToHtml(t, plant, period), new UTF8Encoding(true));
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }
}

/// <summary>Reports over recorded batch consumption: period filter, grid, CSV export, printable HTML.</summary>
public sealed class ReportsView : UserControl
{
    private readonly SqlitePlantStore _store; private readonly SettingsService _settings;
    private readonly TextBlock _title = new() { FontSize = 26, FontWeight = FontWeights.Bold };
    private readonly DatePicker _from = new() { SelectedDate = DateTime.Today }, _to = new() { SelectedDate = DateTime.Today };
    private readonly ComboBox _by = new() { MinWidth = 110 };
    private readonly DataGrid _grid = new() { Margin = new Thickness(0, 10, 0, 0), IsReadOnly = true, CanUserAddRows = false };
    private readonly TextBlock _msg = new() { Margin = new Thickness(0, 8, 0, 0), Foreground = Ui.F(Brushes.Gray), TextWrapping = TextWrapping.Wrap };
    private bool _m3; private string _id = "production";

    public ReportsView(SqlitePlantStore store, SettingsService settings)
    {
        _store = store; _settings = settings; FlowDirection = FlowDirection.RightToLeft;
        foreach (var (k, v) in new[] { (GroupBy.Day, "اليوم (يومي)"), (GroupBy.Month, "الشهر (شهري)"), (GroupBy.Year, "السنة (سنوي)"), (GroupBy.Recipe, "الوصفة"), (GroupBy.Customer, "المشتري"), (GroupBy.Site, "الموقع"), (GroupBy.Truck, "الشاحنة"), (GroupBy.Driver, "السائق") }) _by.Items.Add(new ComboBoxItem { Content = v, Tag = k });
        _by.SelectedIndex = 0;
        var bar = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };   // buttons wrap on a narrow screen instead of leaving it
        void Add(string label, UIElement e) { bar.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) }); bar.Children.Add(e); ((FrameworkElement)e).Margin = new Thickness(0, 0, 14, 0); }
        Add("من", _from); Add("إلى", _to); Add("التجميع حسب", _by);
        Button B(string t, Action a) { var b = new Button { Content = t, Padding = new Thickness(14, 5, 14, 5), Margin = new Thickness(0, 0, 8, 0) }; b.Click += (_, _) => a(); bar.Children.Add(b); return b; }
        B("تحديث", Refresh); B("تصدير CSV", () => { if (ForOutput() is { } r) ReportGrid.Export(r.Table, Plant, r.Period); }); B("طباعة / HTML", () => { if (ForOutput() is { } r) ReportGrid.Print(r.Table, Plant, r.Period); });
        _compensations = B("التعويضات", ShowCompensations); _compensations.Visibility = Visibility.Collapsed;   // only when the period has any
        _grid.MouseDoubleClick += (_, e) => OpenSlip(e.OriginalSource);
        var dock = new DockPanel { Margin = new Thickness(18) };
        var top = new StackPanel(); top.Children.Add(_title); top.Children.Add(bar); top.Children.Add(_msg); DockPanel.SetDock(top, Dock.Top); dock.Children.Add(top); dock.Children.Add(_grid);
        Content = dock;
    }
    private readonly Button _compensations;
    /// <summary>Batches made but not stored yet: a report over the database is short of them and must say so (also on paper).</summary>
    public Func<int>? PendingRecords { get; set; }
    private ReportTable Marked(ReportTable t) => PendingRecords?.Invoke() is > 0 and var n ? t with { Title = $"{t.Title} — غير مكتمل: {n} سجل خلطة لم يُحفظ بعد" } : t;
    private string Plant => _settings.Get("general.plant_name");

    /// <summary>A report as it was loaded, with the period it was loaded for. What is printed or exported comes from one of these only.</summary>
    public sealed record Snapshot(string Key, ReportTable Table, string Period, IReadOnlyList<ConsumptionRecord> Records);
    private Snapshot? _shown; private bool _compensationsShown;

    private (DateTime From, DateTime To, GroupBy By) Filters() =>
        ((_from.SelectedDate ?? DateTime.Today).Date, (_to.SelectedDate ?? DateTime.Today).Date, (_by.SelectedItem as ComboBoxItem)?.Tag is GroupBy g ? g : GroupBy.Day);
    private string Key() => string.Join("|", Filters(), _id, _m3, _compensationsShown, PendingRecords?.Invoke() ?? 0);

    /// <summary>The report for the filters as they stand now: reloaded first when they changed since it was loaded. Null when it cannot be.</summary>
    public Snapshot? ForOutput()
    {
        if (_shown is null || _shown.Key != Key()) Refresh();
        return _shown;
    }

    private void ShowCompensations() { _compensationsShown = true; Refresh(); }

    public void Show(string id)
    {
        // m3day / m3month / m3year = poured cubic metres per day / month / year (same engine as ptotals with a fixed grouping and a sensible period).
        var today = DateTime.Today;
        switch (id)
        {
            case "m3day": _from.SelectedDate = today.AddDays(-29); _to.SelectedDate = today; SelectBy(GroupBy.Day); break;
            case "m3month": _from.SelectedDate = new DateTime(today.Year, 1, 1); _to.SelectedDate = today; SelectBy(GroupBy.Month); break;
            case "m3year": _from.SelectedDate = new DateTime(today.Year - 4, 1, 1); _to.SelectedDate = today; SelectBy(GroupBy.Year); break;
        }
        _compensationsShown = false;
        _m3 = id.StartsWith("m3", StringComparison.Ordinal); _id = _m3 ? "ptotals" : id; _by.Visibility = id == "ptotals" ? Visibility.Visible : Visibility.Collapsed; Refresh();
    }
    private void SelectBy(GroupBy g) { foreach (ComboBoxItem i in _by.Items) if (i.Tag is GroupBy x && x == g) _by.SelectedItem = i; }

    /// <summary>Loads everything first and shows it only when all of it loaded; otherwise nothing of an earlier report stays.</summary>
    public void Refresh()
    {
        var (fromDay, toDay, by) = Filters(); string key = Key();
        if (fromDay > toDay) { Clear("تاريخ البداية بعد تاريخ النهاية: صحّح الفترة ثم اضغط «تحديث»."); return; }
        try
        {
            var f = new DateTimeOffset(fromDay); var t = new DateTimeOffset(toDay.AddDays(1));
            var compensations = _store.Compensations(f.ToUniversalTime(), t.ToUniversalTime());
            IReadOnlyList<ConsumptionRecord> records = _compensationsShown ? Array.Empty<ConsumptionRecord>() : Records(_store, _id, _m3, by, f, t);   // no batch slip from compensation rows
            var table = _compensationsShown
                ? ReportService.Compensations(compensations, _store.LoadConsumption(f, t.AddDays(1)), _store.CompensationReviews())
                : _id switch
                {
                    "ptotals" when _m3 => ReportService.PouredVolume(records, by), "dispensed" => ReportService.Dispensed(records), "reqgiven" => ReportService.RequiredVsGiven(records), "ptotals" => ReportService.ProductionTotals(records, by),
                    "mtotals" => ReportService.MaterialTotals(records), _ => ReportService.Production(records)
                };
            table = Marked(table);
            var slips = new Dictionary<object, ConsumptionRecord>(ReferenceEqualityComparer.Instance);
            if (!_compensationsShown && _id is "production" or "dispensed" && table.Rows.Count == records.Count)
                for (int i = 0; i < records.Count; i++) slips[table.Rows[i]] = records[i];
            _title.Text = table.Title; ReportGrid.Fill(_grid, table); _slips = slips;
            _compensations.Visibility = compensations.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            _msg.Text = _compensationsShown ? "" : Summary(records, OverTime(_id, _m3, by));
            _shown = new Snapshot(key, table, $"من {fromDay:yyyy-MM-dd} إلى {toDay:yyyy-MM-dd}", records);
        }
        catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException or IOException or InvalidOperationException or FormatException)
        {
            Propeton.Infrastructure.Diagnostics.ApplicationFailureLog.Write("REPORT", ex);
            Clear("تعذّر إنشاء التقرير: " + ex.Message);
        }
    }
    private void Clear(string why)
    {
        _shown = null; _slips = new(ReferenceEqualityComparer.Instance); _grid.ItemsSource = null; _grid.Columns.Clear(); _msg.Text = why;
    }

    /// <summary>Totals by day, month or year count each batch on its own date; everything else keeps one row per pour (the whole order).</summary>
    public static IReadOnlyList<ConsumptionRecord> Records(SqlitePlantStore store, string id, bool m3, GroupBy by, DateTimeOffset from, DateTimeOffset to)
    {
        if (!OverTime(id, m3, by))
            return ReportService.MergeByPour(store.LoadConsumption(from, to));
        // a batch belongs to the date it started even when it was completed much later: its other segments are fetched with it
        return ReportService.MergeByBatch(store.LoadConsumptionForPeriodWithRelatedSegments(from, to), from, to);
    }
    private static bool OverTime(string id, bool m3, GroupBy by) => id == "ptotals" && (m3 || by is GroupBy.Day or GroupBy.Month or GroupBy.Year);

    /// <summary>The line above the table: batches for a report over time, whole orders (and their batches) otherwise.</summary>
    public static string Summary(IReadOnlyList<ConsumptionRecord> records, bool overTime)
    {
        if (records.Count == 0)
            return (overTime ? "لا توجد جبلات مسجلة في هذه الفترة." : "لا توجد صبّات مسجلة في هذه الفترة.") + " تُسجَّل تلقائيًا عند اكتمال الخلطات بقراءة أوزان الـPLC.";
        var (batches, finished, m3) = ReportService.Counts(records);
        string counts = $"المكتملة: {finished} | المتوقفة: {batches - finished} | الكمية المنتجة: {m3.ToString("N2", CultureInfo.InvariantCulture)} م³";
        return overTime ? $"إجمالي الجبلات: {batches} | {counts}" : $"الصبّات (كل صبّة = الطلبية كاملة): {records.Count} | الجبلات: {batches} | {counts}";
    }

    /// <summary>Which record each row of a slip-bearing table stands for, by the row object itself: sorting moves rows, not this.</summary>
    private Dictionary<object, ConsumptionRecord> _slips = new(ReferenceEqualityComparer.Instance);
    /// <summary>The record behind a row; null for the totals row and for reports without slips.</summary>
    public ConsumptionRecord? SlipFor(object? row) => row is not null && _slips.TryGetValue(row, out var record) ? record : null;
    private void OpenSlip(object? source)
    {
        // only a double click inside a row: not a column title, not the empty space under the rows
        if (source is not DependencyObject d || ItemsControl.ContainerFromElement(_grid, d) is not DataGridRow row || SlipFor(row.Item) is not { } record) return;
        new BatchSummaryWindow(record, Plant) { Owner = Window.GetWindow(this) }.Show();
    }
}

/// <summary>Shown after every batch: how much of each material the PLC weighed versus what was required.</summary>
public sealed class BatchSummaryWindow : Window
{
    public BatchSummaryWindow(ConsumptionRecord rec, string plant, string? warning = null)
    {
        Title = "ملخص استهلاك الصبّة"; Width = 760; Height = 480; WindowStartupLocation = WindowStartupLocation.CenterOwner; FlowDirection = FlowDirection.RightToLeft;
        var slip = ReportService.BatchSlip(rec);
        var g = new DataGrid { Margin = new Thickness(0, 10, 0, 0), FontSize = 15 }; ReportGrid.Fill(g, slip);
        var head = new TextBlock { Text = slip.Title, FontSize = 16, FontWeight = FontWeights.Bold, TextWrapping = TextWrapping.Wrap };
        var note = new TextBlock { Text = "المعطى = أعلى وزن قرأه البرنامج لكل ميزان أثناء الصبّة (من كلمات الـPLC AG/CM/SU/KT*IST). الوحدة غير متحققة ميدانيًا.", Foreground = Ui.F(Brushes.Gray), FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
        var print = new Button { Content = "طباعة / HTML", Padding = new Thickness(16, 6, 16, 6), Margin = new Thickness(0, 10, 8, 0) }; print.Click += (_, _) => ReportGrid.Print(slip, plant, "إيصال صبّة");
        var csv = new Button { Content = "CSV", Padding = new Thickness(16, 6, 16, 6), Margin = new Thickness(0, 10, 8, 0) }; csv.Click += (_, _) => ReportGrid.Export(slip, plant, "إيصال صبّة");
        var close = new Button { Content = "إغلاق", IsCancel = true, Padding = new Thickness(16, 6, 16, 6), Margin = new Thickness(0, 10, 0, 0) }; close.Click += (_, _) => Close();
        var row = new StackPanel { Orientation = Orientation.Horizontal }; row.Children.Add(print); row.Children.Add(csv); row.Children.Add(close);
        var d = new DockPanel { Margin = new Thickness(16) }; var top = new StackPanel(); top.Children.Add(head); DockPanel.SetDock(top, Dock.Top);
        if (warning is not null) { Title = "ملخص جزئي — ليس إجمالي التشغيل"; top.Children.Add(new TextBlock { Text = "⚠ " + warning, FontSize = 15, FontWeight = FontWeights.Bold, Foreground = Brushes.DarkOrange, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) }); }
        var bot = new StackPanel(); bot.Children.Add(note); bot.Children.Add(row); DockPanel.SetDock(bot, Dock.Bottom);
        d.Children.Add(top); d.Children.Add(bot); d.Children.Add(g); Content = d;
    }
}
