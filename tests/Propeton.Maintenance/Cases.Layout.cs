using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Propeton.Desktop.Theming;
using Propeton.Desktop.Views;
using Propeton.Domain;

static partial class Cases
{
    // ---------- 0.10.59: measured layout ----------
    static bool _styled;
    static void Styled()
    {
        var app = App(); ThemeManager.Apply("light", "theme", false);
        if (_styled) return;
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/Propeton.Next;component/Theming/Controls.xaml", UriKind.Relative) });
        _styled = true;
    }
    static void Lay(FrameworkElement v, double w, double h)
    {
        for (int i = 0; i < 2; i++) { v.Measure(new Size(w, h)); v.Arrange(new Rect(0, 0, w, h)); v.UpdateLayout(); }
    }
    static F Field<F>(object on, string name) => (F)(on.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)?.GetValue(on) ?? throw new MissingFieldException(name));
    static Rect In(FrameworkElement e, Visual root) => e.TransformToAncestor(root).TransformBounds(new Rect(e.RenderSize));
    static void Inside(FrameworkElement e, FrameworkElement root, string what)
    {
        var b = In(e, root);
        T.True(e.ActualWidth > 0 && e.ActualHeight > 0 && b.Left >= -0.5 && b.Top >= -0.5 && b.Right <= root.ActualWidth + 0.5 && b.Bottom <= root.ActualHeight + 0.5,
            $"{what} is cut: {b.Left:0},{b.Top:0}-{b.Right:0},{b.Bottom:0} in {root.ActualWidth:0}x{root.ActualHeight:0}");
    }
    static IEnumerable<V> All<V>(DependencyObject d) where V : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
        {
            var c = VisualTreeHelper.GetChild(d, i);
            if (c is V v) yield return v;
            foreach (var x in All<V>(c)) yield return x;
        }
    }

    public static void T33()
    {
        Styled();
        var view = new ProductionView(); T.Call(view, "ShowTab", false); Lay(view, 910, 500);   // the table's tab, 1366x768 at 150 %
        foreach (var name in new[] { "BtnStart", "BtnInfo", "BtnGo", "PerAgg", "PerCem", "PerWat", "TotReq", "TotMeas", "ControlHint" })
        {   // an empty number has no width of its own: its cell is what must fit
            var e = Field<FrameworkElement>(view, name);
            Inside(e is TextBlock { Text.Length: 0, Parent: FrameworkElement cell } ? cell : e, view, name);
        }
        var table = Field<Grid>(view, "Table"); var pane = Field<Border>(view, "InfoPane");
        double wanted = table.ColumnDefinitions.Sum(c => c.Width.Value);
        T.True(wanted <= pane.ActualWidth + 0.5, $"the material names are cut: the table needs {wanted:0}, its pane has {pane.ActualWidth:0}");
        var fit = Field<FitBox>(view, "PanelFit");
        T.Equal(640.0, fit.DesignHeight, "compact level on a short screen");
        T.True(In(Field<FrameworkElement>(view, "BtnGo"), view).Height >= 26, "the start button stays usable");
        Lay(view, 1600, 850);
        T.Equal(700.0, fit.DesignHeight, "normal level again");
    }

    public static void T34()
    {
        Styled();
        var view = new ProductionView(); Lay(view, 1230, 620);
        var bar = Field<Border>(view, "StaleBar"); var table = Field<Grid>(view, "Table");
        var (r, live, bits) = Connected(); using var _ = r;
        var config = new ProductionConfig(2, 1900, 350, 180, 3, new decimal[] { 25, 25, 25, 25 }, 0, new HashSet<int> { 1 }, 4, "", "");
        T.Call(view, "ShowTab", false); Lay(view, 1230, 620);   // the table's tab
        var before = In(table, view).Top;
        live.Remove(bits[0]); T.Call(r.Vm, "ApplyWeights", live);
        view.Render(r.Vm.Snapshot!, config, "x", r.Vm.Table); Lay(view, 1230, 620);
        T.Equal(Visibility.Visible, bar.Visibility, "shown while stale");
        Inside(bar, view, "warning");
        T.True(In(bar, view).Bottom <= In(table, view).Top + 0.5, "above the column titles, not over them");
        T.True(Math.Abs(In(table, view).Top - before) < 0.5, "the table does not move");
        var words = All<TextBlock>(bar).Single(); T.True(words.ActualWidth <= bar.ActualWidth && words.Text.Contains("جدول المواد غير محدثة"), "whole text");
        view.Render(r.Vm.Snapshot!, config, "x", null); Lay(view, 1230, 620);
        T.Equal(Visibility.Hidden, bar.Visibility, "gone when fresh");
    }

    public static void T35()
    {
        Styled();
        using var r = new Rig();
        r.Store.SetCementOpening(new decimal[] { 123_456_000, -98_765_000, 100, 0 });
        var view = new CementStockView(r.Store, new Propeton.Infrastructure.Database.SettingsService(r.Store));
        view.Sensors = () => new[] { new SiloSensor(1, false, false), new SiloSensor(2, true, false), new SiloSensor(3, null, null), new SiloSensor(4, false, true) };
        view.Reload(); Lay(view, 1024, 700);
        var canvas = Field<Canvas>(view, "_cv");
        var texts = All<TextBlock>(canvas).ToList();
        T.True(texts.Any(x => x.Text.Contains("123,456.00")) && texts.Any(x => x.Text.Contains("−98,765.00")) && texts.Any(x => x.Text.Contains("عجز")), "large, negative and deficit shown");
        foreach (var x in texts.Where(x => x.TextWrapping == TextWrapping.NoWrap && !double.IsNaN(x.Width)))
        {
            var free = new TextBlock { Text = x.Text, FontSize = x.FontSize, FontWeight = x.FontWeight, FontFamily = x.FontFamily };
            free.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            T.True(free.DesiredSize.Width <= x.Width + 0.5, $"text is cut ({free.DesiredSize.Width:0} in {x.Width:0}): {x.Text}");
        }
        var boxes = canvas.Children.OfType<FrameworkElement>().Where(e => e is StackPanel or Border).Select(e => (E: e, B: In(e, canvas))).ToList();
        foreach (var (e, b) in boxes) T.True(b.Left >= 0 && b.Right <= canvas.Width && b.Bottom <= canvas.Height, $"outside the drawing: {b}");
        for (int i = 0; i < boxes.Count; i++)
            for (int j = i + 1; j < boxes.Count; j++)
            {
                var x = Rect.Intersect(boxes[i].B, boxes[j].B);
                T.True(x.IsEmpty || x.Width < 1 || x.Height < 1, $"two text blocks overlap: {boxes[i].B} / {boxes[j].B}");
            }
        foreach (var (e, b) in boxes.Where(x => x.E.Width == 112)) T.True(b.Bottom <= 280, $"warning leaves the silo: {b}");
    }

    public static void T36()
    {
        Styled();
        using var r = new Rig();
        var view = new EquipmentDiagnosticsView(r.Catalog, r.Store, r.Vm); Lay(view, 1024, 600);
        foreach (var b in All<Button>(view).Where(b => b.Content is string)) Inside(b, view, (string)b.Content);
        var grid = Field<DataGrid>(view, "_grid"); Inside(grid, view, "equipment table");
        T.True(grid.Columns[1].ActualWidth >= 180, "room for equipment names: " + grid.Columns[1].ActualWidth);
        T.True(grid.ActualHeight >= 200, "table height " + grid.ActualHeight);
        Field<TextBlock>(view, "_details").Text = "Average 12 ms · P50 9 ms · P95 40 ms\nP99 120 ms · Maximum 98765 ms · Samples 512"; Lay(view, 1024, 600);
        Inside(Field<TextBlock>(view, "_status"), view, "status line");
    }

    // ---------- 0.10.59: choosing cases ----------
    static readonly string[] Known = Enumerable.Range(1, 47).Select(n => $"T{n:00}").ToArray();
    public static void T37()
    {
        var picked = Selection.Resolve("maintenance-0.10.59", Known, out _)!;
        T.True(picked.SequenceEqual(Known.Skip(22).Take(17)), "T23 to T39 only: " + string.Join(",", picked));
        T.Equal(picked.Count, Selection.Resolve("maintenance-0.10.59,T23,T38", Known, out _)!.Count, "each once");
    }
    public static void T38()
    {
        foreach (var bad in new[] { "T99", "T23,T99", "", " ", "T23,", "maintenance-9" })
            T.True(Selection.Resolve(bad, Known, out var why) is null && why.Length > 0, $"«{bad}» refuses the whole selection");
    }
}
