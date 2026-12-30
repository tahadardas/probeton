using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using Propeton.Infrastructure.Plc;
using Propeton.Domain;
using Propeton.Desktop.ViewModels;
using static Propeton.Desktop.Views.PlantGeom;

namespace Propeton.Desktop.Views;

public sealed record ProductionConfig(decimal M3, decimal PerM3Agg, decimal PerM3Cem, decimal PerM3Wat, decimal PerM3Add,
    decimal[] Split, int Decimals, IReadOnlySet<int> SelectedSilos, int SiloCount, string Customer, string Plant);

public sealed record ProductionControlAvailability(bool CanStart, bool CanPause, bool CanResume, bool CanReset)
{
    public bool CanUsePauseButton => CanPause || CanResume;
}

/// <summary>One source of truth for production-control availability. A stale link can never leave a coloured, clickable control behind.</summary>
public static class ProductionControlPolicy
{
    public static ProductionControlAvailability Resolve(PlantSnapshot snapshot, bool held)
    {
        if (!snapshot.Connected) return new(false, false, false, false);
        bool active = snapshot.Phase is ProductionPhase.Preparing or ProductionPhase.Weighing or ProductionPhase.Mixing or ProductionPhase.Paused;
        return new(
            CanStart: !held && snapshot.Phase == ProductionPhase.Idle,
            CanPause: !held && active,
            CanResume: held && active,
            CanReset: !held && snapshot.Phase == ProductionPhase.Completed);
    }
}

public partial class ProductionView : UserControl
{
    public event Action? PauseRequested, ResetRequested, RecoverRequested, FullResetRequested, DischargeRequested;
    /// <summary>The operator confirmed «close this material's gate» (table row key).</summary>
    public event Action<string>? CutRequested;
    private IReadOnlyCollection<string> _cuttable = Array.Empty<string>(); private string? _armed; private DateTime _armedAt;
    private readonly Border[] _nameBoxes = new Border[10];
    private readonly (TextBlock Req, TextBlock Meas, TextBlock Diff)[] _rows = new (TextBlock, TextBlock, TextBlock)[10];
    private readonly string[] _names = ProductionTable.Names;
    private readonly TextBlock[] _binLbl = new TextBlock[4];
    private TextBlock _info = null!, _status = null!, _bottom = null!;
    private readonly TextBlock _totBatch = new();
    public ProductionView()
    {
        InitializeComponent();
        BuildTable(); BuildStartForm(); BuildComp(); BuildPlant();
        ShowTab(true);
        ThemeManager.Changed += () => Dispatcher.BeginInvoke(new Action(RebuildPlant));
    }
    /// <summary>Gradients of the plant picture are baked per theme: redraw the picture when the theme changes (the next 120 ms render repaints the live state).</summary>
    private void RebuildPlant()
    {
        Plant.Children.Clear(); _units.Clear(); _siloUi.Clear(); _scaleRows.Clear(); _anim = null; _mixerFull = false; BuildPlant();
    }
    /// <summary>Layout only: the weights panel takes all the width the plant drawing (760x520) cannot use, so no empty strip is left beside it.</summary>
    private void Root_SizeChanged(object s, SizeChangedEventArgs e)
    {
        double w = Root.ActualWidth, h = Root.ActualHeight;
        if (w <= 0 || h <= 0) return;
        double drawing = Math.Max(0, h - 56) * 760 / 520;                                  // 56 ≈ the timing strip above the drawing
        double panel = Math.Clamp(w - drawing, Math.Min(440, w * 0.357), w * 0.357);   // the drawing gets the rest
        ApplyLayoutLevel(h);
        // never narrower than the table (its columns are fixed): the material names must not be cut
        PanelGrid.Width = Math.Max(NameColumn + 4 * ValueColumn + 20, panel / Math.Clamp(h / PanelFit.DesignHeight, PanelFit.MinScale, PanelFit.MaxScale));
    }
    /// <summary>On a short screen the margins and secondary rows give up height first, so the weights, warnings and buttons are scaled
    /// down less. Nothing is hidden or moved.</summary>
    private void ApplyLayoutLevel(double height)
    {
        bool compact = height < CompactBelow;
        if (_compact == compact) return;
        _compact = compact;
        PanelFit.DesignHeight = compact ? 640 : 700; PanelFit.InvalidateMeasure();
        foreach (var row in WeightRows.RowDefinitions) row.Height = new GridLength(compact ? 28 : 32);
        foreach (var row in Table.RowDefinitions) row.MinHeight = compact ? 21 : 23;
        BtnGo.Padding = new Thickness(8, compact ? 3 : 10, 8, compact ? 3 : 10);
        BtnPause.Padding = BtnFullReset.Padding = new Thickness(8, compact ? 3 : 8, 8, compact ? 3 : 8);
        ControlHint.FontSize = compact ? 13 : 16;
        StartSummary.Margin = compact ? new Thickness(2, 0, 2, 1) : new Thickness(2, 2, 2, 4);
    }
    private const double CompactBelow = 600;
    private bool? _compact;
    private static Brush Hex(string h) => (Brush)new BrushConverter().ConvertFromString(h)!;

    private readonly TextBlock[,] _comp = new TextBlock[4, 4];
    // ---- compensation window: a small always-on-top tool window the operator can drag anywhere; its place is remembered ----
    private readonly Grid CompGrid = new();
    private readonly TextBlock CompParams = new() { FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0), FlowDirection = FlowDirection.RightToLeft, TextAlignment = TextAlignment.Center };
    private Window? _compWin;
    private static string CompPosFile => System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PropetonNext", "comp_window.txt");
    private void Comp_Click(object s, RoutedEventArgs e)
    {
        if (_compWin is null)
        {
            var sp = new StackPanel { Margin = new Thickness(10, 8, 10, 10), FlowDirection = FlowDirection.LeftToRight };
            sp.Children.Add(CompGrid); sp.Children.Add(CompParams);
            _compWin = new Window
            {
                Title = "التعويض بين الخلطات (من الـPLC)", Content = sp, Width = 380, SizeToContent = SizeToContent.Height, WindowStyle = WindowStyle.ToolWindow, ResizeMode = ResizeMode.NoResize,
                Topmost = true, ShowInTaskbar = false, ShowActivated = false, Owner = Window.GetWindow(this), FlowDirection = FlowDirection.RightToLeft, WindowStartupLocation = WindowStartupLocation.Manual
            };
            CompParams.SetResourceReference(TextBlock.ForegroundProperty, "FgMuted");
            var o = _compWin.Owner; double left = (o?.Left ?? 100) + 380, top = (o?.Top ?? 100) + 160;
            try
            {
                var p = System.IO.File.Exists(CompPosFile) ? System.IO.File.ReadAllText(CompPosFile).Split(';') : Array.Empty<string>();
                if (p.Length == 2 && double.TryParse(p[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var l) && double.TryParse(p[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var t)
                    && l > SystemParameters.VirtualScreenLeft - 300 && l < SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - 60 && t > SystemParameters.VirtualScreenTop - 10 && t < SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 60) { left = l; top = t; }
            }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException) { }
            _compWin.Left = left; _compWin.Top = top;
            _compWin.LocationChanged += (_, _) => { try { System.IO.File.WriteAllText(CompPosFile, FormattableString.Invariant($"{_compWin.Left};{_compWin.Top}")); } catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException) { } };
            _compWin.Closing += (_, a) => { if (_compWin.Owner is { IsLoaded: true }) { a.Cancel = true; _compWin.Hide(); } };   // ✕ hides it; the button shows it again
        }
        if (_compWin.IsVisible) _compWin.Hide(); else _compWin.Show();
    }
    private void BuildComp()
    {
        for (int c = 0; c < 4; c++) CompGrid.ColumnDefinitions.Add(new() { Width = new GridLength(c == 0 ? 0.8 : 1, GridUnitType.Star) });
        string[] head = { "المادة", "فرق آخر خلطة", "تصحيح تراكمي", "الهدف المعدّل" };
        for (int r = 0; r < 5; r++)
        {
            CompGrid.RowDefinitions.Add(new() { Height = GridLength.Auto });
            for (int c = 0; c < 4; c++)
            {
                var t = new TextBlock { Style = (Style)FindResource(r == 0 ? "Lbl" : c == 0 ? "Name" : "Num"), Text = r == 0 ? head[c] : "", FontSize = r == 0 ? 10 : 12, Margin = new Thickness(1, 2, 1, 2), TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center };
                Grid.SetRow(t, r); Grid.SetColumn(t, c); CompGrid.Children.Add(t); if (r > 0) _comp[r - 1, c] = t;
            }
        }
    }
    private static string Mmss(double sec) { var t = TimeSpan.FromSeconds(Math.Max(0, sec)); return $"{(int)t.TotalMinutes:00}:{t.Seconds:00}"; }
    private void UpdateTimes(ProductionTable t)
    {
        var ti = t.Times;
        if (ti is null || (!ti.Running && ti.Done.Count == 0)) { TimeCard.Visibility = Visibility.Collapsed; return; }
        TimeCard.Visibility = Visibility.Visible;
        double cur = ti.Running && ti.CurrentStart is { } s ? (DateTimeOffset.UtcNow - s).TotalSeconds : 0;
        if (ti.Running)
        {
            TimeCap.Text = t.HasOrder ? $"زمن الخلطة {t.BatchNo}/{t.BatchCount}" : "زمن الخلطة الجارية"; TimeBig.Text = Mmss(cur);
        }
        else { TimeCap.Text = ti.Done.Count > 1 ? "آخر صبّة (متوسط الخلطة)" : "زمن آخر خلطة"; TimeBig.Text = Mmss(ti.Done.Average()); }
        var parts = ti.Done.Select((d, i) => $"{i + 1}: {Mmss(d)}").ToList();
        // all batches together: the order's wall-clock time (with the pauses between batches); a panel run has only its own batches
        double total = ti.OrderStart is { } os ? ((ti.Running ? DateTimeOffset.UtcNow : ti.OrderEnd ?? DateTimeOffset.UtcNow) - os).TotalSeconds : ti.Done.Sum() + cur;
        int batches = t.HasOrder ? t.BatchCount : ti.Done.Count + (ti.Running ? 1 : 0);
        TotalCap.Text = batches > 1 ? $"زمن الخلطات مجتمعة ({batches} خلطات)" : "زمن الطلبية"; TotalBig.Text = Mmss(total);
        TimeList.Text = parts.Count == 0 ? "" : string.Join("   ", parts) + (ti.Done.Count > 1 ? $"\nالمتوسط {Mmss(ti.Done.Average())}" : "");
    }
    private void UpdateComp(CompInfo? ci)
    {
        BtnComp.Visibility = ci is null ? Visibility.Collapsed : Visibility.Visible;
        if (ci is null) return;
        string S(decimal v) => (v > 0 ? "+" : "") + v.ToString("N1", CultureInfo.InvariantCulture);
        void Sign(TextBlock t, decimal v) { t.Text = S(v); t.Foreground = v > 0.05m ? Ui.F(Hex("#E53935")) : v < -0.05m ? Ui.F(Hex("#42A5F5")) : Ui.Tok("FgMuted"); }
        for (int i = 0; i < 4 && i < ci.Rows.Count; i++)
        {
            var r = ci.Rows[i]; _comp[i, 0].Text = r.Name; Sign(_comp[i, 1], r.LastErr); Sign(_comp[i, 2], r.Carry); _comp[i, 3].Text = r.Target.ToString("N1", CultureInfo.InvariantCulture);
        }
        CompParams.Text = ci.Params;
    }
    private const double NameColumn = 82, ValueColumn = 90;
    /// <summary>Which materials can be cut now (from the monitor). Their names become buttons.</summary>
    public void SetCuttable(IReadOnlyCollection<string> rows) { _cuttable = rows; if (_armed is not null && !rows.Contains(_armed)) _armed = null; PaintNames(); }

    /// <summary>First press arms (red), a second press within three seconds sends. A double tap faster than a third of a second does not count.</summary>
    public void PressName(string key, DateTime? at = null)
    {
        if (!_cuttable.Contains(key)) return;
        var now = at ?? DateTime.UtcNow;
        if (_armed == key && now - _armedAt <= TimeSpan.FromSeconds(3))
        {
            if (now - _armedAt < TimeSpan.FromMilliseconds(300)) return;
            _armed = null; PaintNames(); CutRequested?.Invoke(key); return;
        }
        _armed = key; _armedAt = now; PaintNames();
    }

    private void PaintNames()
    {
        if (_armed is not null && DateTime.UtcNow - _armedAt > TimeSpan.FromSeconds(3)) _armed = null;
        for (int i = 0; i < 10; i++)
        {
            if (_nameCells[i] is not { } name || _nameBoxes[i] is not { } box) continue;
            var key = ViewModels.ProductionTable.Keys[i]; bool can = _cuttable.Contains(key), armed = can && _armed == key;
            name.Text = armed ? "تأكيد ✋" : can ? "⏹ " + _names[i] : _names[i];
            box.Background = can ? Ui.Bg(Hex(armed ? "#C62828" : "#FFB74D")) : Brushes.Transparent;
            box.Cursor = can ? System.Windows.Input.Cursors.Hand : null;
            if (can) name.Foreground = Ui.F(Hex(armed ? "#FFFFFF" : "#3E2000")); else name.SetResourceReference(TextBlock.ForegroundProperty, "Warn");
        }
    }

    private void BuildTable()
    {
        // Legacy Probeton columns: name | المطلوب | مقاس | المجموع | فرق, drawn as a compact spreadsheet; the totals are the last row of the same grid.
        Table.HorizontalAlignment = HorizontalAlignment.Center; Table.VerticalAlignment = VerticalAlignment.Top; Table.MaxHeight = 12 * 30;
        Table.ColumnDefinitions.Add(new() { Width = new GridLength(NameColumn) });
        for (int c = 0; c < 4; c++) Table.ColumnDefinitions.Add(new() { Width = new GridLength(ValueColumn) });
        for (int k = 0; k < 12; k++) Table.RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star), MinHeight = 23 });   // header, 10 materials, totals
        Border Box(int row, int col, UIElement? child, bool head)
        {
            var box = new Border { BorderThickness = new Thickness(col == 0 ? 1 : 0, row == 0 ? 1 : 0, 1, 1), Child = child };
            box.SetResourceReference(Border.BorderBrushProperty, "PanelBorder");
            if (head) box.SetResourceReference(Border.BackgroundProperty, "PanelAlt");
            Grid.SetRow(box, row); Grid.SetColumn(box, col); Table.Children.Add(box); return box;
        }
        string[] head = { "المطلوب", "مقاس", "المجموع", "فرق" };
        Box(0, 0, new TextBlock { Text = "المادة", Style = (Style)FindResource("Lbl"), VerticalAlignment = VerticalAlignment.Center }, true);
        for (int c = 0; c < 4; c++) Box(0, c + 1, new TextBlock { Text = head[c], Style = (Style)FindResource("Lbl"), VerticalAlignment = VerticalAlignment.Center }, true);
        for (int r = 0; r < 10; r++)
        {
            int gr = r + 1;
            var n = new TextBlock { Text = _names[r], Style = (Style)FindResource("Name"), FontSize = 18, FontWeight = FontWeights.SemiBold, Tag = r };
            var nameBox = Box(gr, 0, n, false); _nameCells[r] = n; _nameBoxes[r] = nameBox;
            int row = r; nameBox.Background = Brushes.Transparent; nameBox.MouseLeftButtonDown += (_, e) => { PressName(ViewModels.ProductionTable.Keys[row]); e.Handled = true; };
            (TextBlock, Border) Cell(int col, string brush) { var t = new TextBlock { Style = (Style)FindResource("Num"), Foreground = Ui.F(Hex(brush)), FontSize = 21, FontWeight = FontWeights.Bold }; return (t, Box(gr, col, t, false)); }
            var req = Cell(1, "#14283C"); var meas = Cell(2, "#0B5CAD"); var total = Cell(3, "#14283C"); var diff = Cell(4, "#A84F00");
            _rows[r] = (req.Item1, meas.Item1, diff.Item1); _total[r] = total.Item1; _unit[r] = new TextBlock(); _overCells[r] = new[] { meas.Item2, diff.Item2 };
        }
        TotalsRow.Children.Clear();
        Box(11, 0, new TextBlock { Text = "المجموع", Style = (Style)FindResource("Name"), FontSize = 18, FontWeight = FontWeights.Bold }, true);
        var sums = new[] { TotReq, TotMeas, TotDiff }; int[] at = { 1, 3, 4 };
        for (int i = 0; i < 3; i++) { sums[i].FontSize = 21; sums[i].VerticalAlignment = VerticalAlignment.Center; Box(11, at[i], sums[i], true); }
        _totBatch.Style = TotMeas.Style; _totBatch.SetBinding(TextBlock.ForegroundProperty, new System.Windows.Data.Binding(nameof(Foreground)) { Source = TotMeas }); _totBatch.FontWeight = FontWeights.Bold; _totBatch.FontSize = 21; _totBatch.VerticalAlignment = VerticalAlignment.Center;
        Box(11, 2, _totBatch, true);
    }

    /// <summary>More than required: light red behind «مقاس» and «فرق» so the technician sees it at once.</summary>
    private void MarkOver(int i, bool over)
    {
        if (_overCells[i] is not { } boxes) return;
        foreach (var box in boxes)
        {
            var text = (TextBlock)box.Child;
            if (over) { box.Background = OverBack; _normalFg.TryAdd(text, text.Foreground); text.Foreground = OverText; }
            else { box.ClearValue(Border.BackgroundProperty); if (_normalFg.TryGetValue(text, out var fg)) text.Foreground = fg; }
        }
    }
    private static readonly Brush OverBack = Hex("#FFC9CC"), OverText = Hex("#8E0000");
    private readonly Border[]?[] _overCells = new Border[]?[10]; private readonly Dictionary<TextBlock, Brush> _normalFg = new();
    private readonly TextBlock[] _nameCells = new TextBlock[10], _total = new TextBlock[10], _unit = new TextBlock[10];

    // ---- live stage lamps (driven by real PLC output bits) and the stage bar ----
    private readonly Dictionary<string, (Border Box, TextBlock Text, string Name)> _chips = new();
    private readonly HashSet<Ellipse> _pulsing = new();

    private void BuildStageBar()
    {
        double x = 14;
        foreach (var st in StageMap.All)
        {
            var t = new TextBlock { FontSize = 12, FontWeight = FontWeights.Bold, Foreground = Ui.F(Hex("#55636F")), FlowDirection = FlowDirection.RightToLeft, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
            var b = new Border { Width = 76, Height = 26, CornerRadius = new CornerRadius(13), Background = Ui.Bg(Hex("#DDE3E8")), BorderBrush = Ui.Bd(Hex("#9AA8B3")), BorderThickness = new Thickness(1), Child = t };
            Canvas.SetLeft(b, x); Canvas.SetTop(b, 58); Panel.SetZIndex(b, 20); Plant.Children.Add(b); _chips[st.Id] = (b, t, st.NameAr); x += 82;
            t.Text = "○ " + st.NameAr;
        }
    }
    // Down arrow shown under a gate/door while its PLC output is ON (the gate is being opened).
    // Rotating amber beacon on the truck cab, visible only while the mixer door is discharging (loading the truck).
    private Canvas _beacon = null!;
    private void BuildBeacon()
    {
        _beacon = new Canvas { Width = 44, Height = 44, Visibility = Visibility.Hidden, IsHitTestVisible = false };
        var beam = new Polygon { Points = new PointCollection { new(22, 22), new(44, 8), new(44, 36) }, Fill = Ui.Bg(new LinearGradientBrush(Col("#FFC107"), Col("#00FFC107"), 0)), Opacity = 0.9, RenderTransformOrigin = new Point(0.5, 0.5) };
        var rot = new RotateTransform(0); beam.RenderTransform = rot;
        rot.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(0, 360, TimeSpan.FromMilliseconds(900)) { RepeatBehavior = RepeatBehavior.Forever });
        var beam2 = new Polygon { Points = new PointCollection { new(22, 22), new(0, 8), new(0, 36) }, Fill = Ui.Bg(new LinearGradientBrush(Col("#FFC107"), Col("#00FFC107"), 180)), Opacity = 0.9, RenderTransformOrigin = new Point(0.5, 0.5) };
        var rot2 = new RotateTransform(0); beam2.RenderTransform = rot2;
        rot2.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(0, 360, TimeSpan.FromMilliseconds(900)) { RepeatBehavior = RepeatBehavior.Forever });
        var bulb = new Ellipse { Width = 10, Height = 10, Fill = Ui.Bg(Hex("#FF9800")), Stroke = Ui.Bd(Hex("#FFF3C4")), StrokeThickness = 1.5, Effect = new DropShadowEffect { Color = Colors.Orange, BlurRadius = 12, ShadowDepth = 0, Opacity = 1 } };
        Canvas.SetLeft(bulb, 17); Canvas.SetTop(bulb, 17);
        _beacon.Children.Add(beam); _beacon.Children.Add(beam2); _beacon.Children.Add(bulb);
        Canvas.SetLeft(_beacon, Truck.X + 3); Canvas.SetTop(_beacon, Truck.Y - 12); Panel.SetZIndex(_beacon, 24); Plant.Children.Add(_beacon);
    }

    private static Color Col(string hex) => (Color)ColorConverter.ConvertFromString(hex);
    private static bool Any(PlantSnapshot p, params string[] bits) => p.Connected && p.LitOutputs is not null && bits.Any(p.LitOutputs.Contains);
    private static string ArabicPhase(PlantSnapshot p) => !p.Connected && p.Phase == ProductionPhase.UnknownUntilReconciled ? "غير معروف — لا اتصال" : p.Phase switch
    {
        ProductionPhase.Idle => "خامل — جاهز", ProductionPhase.Preparing => "تحضير / بدء", ProductionPhase.Weighing => "قيد الوزن والإنتاج", ProductionPhase.Mixing => "خلط",
        ProductionPhase.Discharging => "تفريغ", ProductionPhase.Completed => "اكتملت", ProductionPhase.Paused => "انتظار", ProductionPhase.Faulted => "عطل", _ => "غير معروف — مصالحة"
    };

    private System.Windows.Controls.Image _mixerImg = null!;
    private static readonly System.Windows.Media.Imaging.BitmapImage MixerIdle = Load("mixer"), MixerFull = Load("mixer_full");
    private static System.Windows.Media.Imaging.BitmapImage Load(string n) => new(new Uri("pack://application:,,,/Propeton.Next;component/Assets/" + n + ".png", UriKind.Absolute));


    private readonly CounterActivityTracker _activity = new();
    /// <summary>Counter colour cue: green = filling now, red = stopped, blue = requested quantity reached, grey = no live link.</summary>
    private readonly CounterState[] _states = new CounterState[4];
    private void Cue(int id, TextBlock big, decimal value, bool connected, decimal required)
    {
        var st = _activity.Update(id, value, DateTimeOffset.UtcNow, connected, required); _states[id] = st;
        var (fg, bg, tip) = st switch
        {
            CounterState.Running => ("#14803C", "#DDF3E4", "يعمل — الكمية تزداد"),
            CounterState.Done => ("#1565C0", "#DCE9F8", "اكتمل — بلغت الكمية المطلوبة"),
            CounterState.Stopped => ("#C62828", "#FBE3E3", "متوقف"),
            _ => ("#7A8793", "#ECEFF2", "غير معروف — لا اتصال حي بالـPLC"),
        };
        big.Foreground = Ui.F(Hex(fg)); big.ToolTip = tip; if (big.Parent is Border b) b.Background = Ui.Bg(Hex(bg));
    }
    private static string F(decimal v, int d) => v.ToString("N" + d, CultureInfo.InvariantCulture);
    private PlantAnimator? _anim; private bool _mixerFull, _held;
    private PlantSnapshot _lastSnapshot = new(DateTimeOffset.UtcNow, false, "LIVE", ProductionPhase.UnknownUntilReconciled, 0, 0, 0, 0, 0, 0, "غير متصل بالـPLC");
    public void Render(PlantSnapshot p, ProductionConfig c, string phaseText, ProductionTable? t = null)
    {
        _lastSnapshot = p;
        StaleBar.Visibility = t is { Stale: true } ? Visibility.Visible : Visibility.Hidden;
        int d = c.Decimals;
        decimal agg = p.AggregateKg, cem = p.CementKg, wat = p.WaterKg, add = p.AdditiveGrams / 1000m;
        // No live link => show a dash, never a misleading 0.
        bool Has(int k) => p.Connected && (p.Unavailable & (1 << k)) == 0;
        BigAgg.Text = Has(0) ? F(agg, d) : "—"; BigCem.Text = Has(1) ? F(cem, d) : "—"; BigWat.Text = Has(2) ? F(wat, d) : "—"; BigAdd.Text = Has(3) ? F(add, 1) : "—";
        decimal Req(params int[] ix) => t is null ? 0 : ix.Sum(i => t.Rows[i].Required);
        Cue(0, BigAgg, agg, Has(0), Req(0, 1, 2, 3)); Cue(1, BigCem, cem, Has(1), Req(4, 5, 6, 7)); Cue(2, BigWat, wat, Has(2), Req(8)); Cue(3, BigAdd, add, Has(3), Req(9));
        var bigs = new[] { BigAgg, BigCem, BigWat, BigAdd };
        for (int i = 0; i < 4; i++)
        {   // an old reading never looks like a live one
            bool held = (p.Held & (1 << i)) != 0; bigs[i].Opacity = held ? .45 : 1; if (held) bigs[i].ToolTip = "قراءة سابقة — ليست حية";
        }
        if (t is not null)
        {
            t = t.Shown(d);
            // legacy «لكل وحدة»: the batch number each scale is on now (a scale that weighs ahead shows the next number)
            string Cy(int i) => p.Connected && t.ScaleCycles is { } sc && i < sc.Count && sc[i] > 0 ? sc[i].ToString(CultureInfo.InvariantCulture) : "";
            PerAgg.Text = Cy(0); PerCem.Text = Cy(1); PerWat.Text = Cy(2); PerAdd.Text = Cy(3);
            for (int i = 0; i < 10; i++)
            {
                var r = t.Rows[i]; bool hide = i is >= 4 and <= 7 && i - 4 >= c.SiloCount;
                if (hide) { ClearRow(i); _total[i].Text = _unit[i].Text = ""; continue; }
                Set(i, r.Required, r.Measured, d); if (t.Unavailable.Contains(r.Key)) { _rows[i].Meas.Text = "—"; _rows[i].Diff.Text = ""; } if (t.BatchRequired == 0) _rows[i].Diff.Text = ""; _total[i].Text = F(r.Total, i == 9 ? Math.Max(d, 1) : d); _unit[i].Text = F(r.PerUnit, i == 9 ? 1 : 0);
                if (r.Total == 0 && t.Unavailable.Contains(r.Key)) _total[i].Text = "—";
            }
            TotReq.Text = F(t.BatchRequired, d); _totBatch.Text = F(t.BatchMeasured, d); TotMeas.Text = F(t.TotalMeasured, d); TotDiff.Text = t.BatchRequired > 0 ? F(t.BatchDiff, d) : "";
            if (t.Unavailable.Count > 0) { _totBatch.Text = TotMeas.Text = TotDiff.Text = "—"; }   // a sum short of a scale is not a total
            UpdateComp(t.Comp); UpdateTimes(t);
            OrderLine.Text = t.HasOrder ? $"الخلطة {t.BatchNo}/{t.BatchCount} — {F(t.BatchM3, 2)} م³ من {F(t.OrderM3, 2)} م³" + (t.M3PerHour > 0 ? $" — {F(t.M3PerHour, 2)} م³/ساعة" : "") : "لا طلبية جارية";
        }
        if (t is { MaybeStale: true }) OrderLine.Text += Propeton.Infrastructure.Security.SecurityText.StaleNote;
        ApplyControlState();
        for (int i = 0; i < 4; i++) { bool used = t is null || t.Rows[i].Required > 0; _binLbl[i].Text = t is null ? "" : $"{(t.Unavailable.Contains(t.Rows[i].Key) ? "—" : F(t.Rows[i].Measured, 0))} كغ\nمن {F(t.Rows[i].Required, 0)}"; _binLbl[i].Opacity = (p.Held & 1) != 0 ? .45 : 1; _binBody[i].Opacity = used ? 1 : .55; }
        // Mixer picture: "has material" from the stage sequence (aggregates/cement/water dropped, door not yet finished). Never shown as a running motor.
        bool st(string id, StageState s) => p.Stages is not null && p.Stages.TryGetValue(id, out var v) && v == s;
        bool full = p.Connected && (st(StageMap.Aggregates, StageState.Done) || st(StageMap.Cement, StageState.Done) || st(StageMap.Water, StageState.Done)) && !st(StageMap.Discharge, StageState.Done);
        if (full != _mixerFull) { _mixerFull = full; _mixerImg.Source = full ? MixerFull : MixerIdle; }
        _anim ??= new PlantAnimator(Plant); _anim.Apply(p.LitOutputs, p.Connected); UpdateMixerSpin(p);
        ApplyLive(p); ApplySilos(p, c);
        if (p.Phase is ProductionPhase.Preparing or ProductionPhase.Weighing or ProductionPhase.Mixing or ProductionPhase.Discharging or ProductionPhase.Idle)
            CompletionNotice.Visibility = Visibility.Collapsed;   // Idle = the PLC was reset after the order: the success banner must not stay on screen
        _info.Text = $"الخلطة: {ArabicPhase(p)}\nالحجم: {(t?.BatchM3 ?? 0):0.00} م³\nالتقدم: {p.ProgressPercent:0}%\nالمصدر: " + (p.Connected ? "PLC حي" : "غير متصل") + "\nأوامر الخلاط من اللوحة فقط";
        _bottom.Text = string.IsNullOrWhiteSpace(c.Customer) ? c.Plant : c.Customer + " — " + c.Plant;
        _status.Text = "المقدار: " + (t?.OrderM3 ?? 0).ToString("0.00", CultureInfo.InvariantCulture) + " م³";
        ShowProduced(t);
        _fDone.Text = (t is { HasOrder: true } ? t.ProducedM3 : 0m).ToString("0.00", CultureInfo.InvariantCulture);
    }
    public void ShowCompletion(ConsumptionRecord record, string? what = null)
    {
        CompletionText.Text = $"✓ {what ?? "اكتملت الصبّة " + record.BatchNo} بنجاح وحُفظت نتائج الوزن — يمكن للفني متابعة التفريغ أو الدفعة التالية.";
        CompletionNotice.Visibility = Visibility.Visible;
    }
    private void Set(int i, decimal req, decimal meas, int d) { var r = _rows[i]; if (i == 9) d = Math.Max(d, 1); r.Req.Text = F(req, d); r.Meas.Text = F(meas, d); r.Diff.Text = meas > 0 ? F(meas - req, d) : ""; MarkOver(i, Math.Round(meas, d) > Math.Round(req, d)); }
    private void ClearRow(int i) { var r = _rows[i]; if (r.Req == null) return; r.Req.Text = r.Meas.Text = r.Diff.Text = ""; MarkOver(i, false); }
    /// <summary>The PLC says it is held: the red pause button becomes the resume button.</summary>
    private string _startBlock = "";
    private bool _hardBlock;
    public void SetStartBlock(string reason, bool hard = false) { if (reason == _startBlock && hard == _hardBlock) return; _startBlock = reason; _hardBlock = hard; ApplyControlState(); }
    public void SetHeld(bool held)
    {
        _held = held;
        BtnPause.Content = held ? "▶ الاستمرار" : "⏸ انتظار";
        ApplyControlState();
    }
    private DateTime _portsAt; private string _portsHint = "";
    /// <summary>When the PC has no serial port at all, say so: the weights cannot be read without the USB/RS-232 adapter.</summary>
    private string NoPortHint()
    {
        if ((DateTime.UtcNow - _portsAt).TotalSeconds > 5)
        {
            _portsAt = DateTime.UtcNow;
            try { var ports = System.IO.Ports.SerialPort.GetPortNames(); _portsHint = ports.Length == 0 ? "\n⚠ لا يوجد أي منفذ COM على هذا الجهاز — وصّل كابل/محوّل الـPLC (USB-Serial) ثم اضغط «اتصال بالـPLC»." : "\nالمنافذ المتاحة: " + string.Join("، ", ports.OrderBy(x => x)) + " — اضغط «اتصال بالـPLC» إن لم يتصل تلقائياً."; } catch { _portsHint = ""; }
        }
        return _portsHint;
    }
    /// <summary>A run is on screen (the pause button is shown), and whether it can be held or resumed now.</summary>
    public bool RunActive => RunButtons.Visibility == Visibility.Visible;
    public bool CanToggleHold => RunActive && BtnPause.IsEnabled;

    private void ApplyControlState()
    {
        var state = ProductionControlPolicy.Resolve(_lastSnapshot, _held);
        SetControl(BtnGo, state.CanStart && !_hardBlock && _formValid, "#1E8F5A");
        bool idleNow = !_lastSnapshot.Connected || _lastSnapshot.Phase == ProductionPhase.Idle;
        BtnGo.Visibility = StartSummary.Visibility = idleNow ? Visibility.Visible : Visibility.Collapsed; RunButtons.Visibility = idleNow ? Visibility.Collapsed : Visibility.Visible;
        if (_wasIdle && !idleNow) { _wasIdle = idleNow; ShowTab(false); } else _wasIdle = idleNow;   // a run started: show the weights table like the legacy screen
        // the run is over and the PLC is back at «بدء»: show the start page again. A lost link is not "over".
        if (!idleNow) _runSeen = true;
        else if (_runSeen && _lastSnapshot.Connected) { _runSeen = false; ShowTab(true); }
        // the same button: the normal next step after a finished cycle, otherwise it cancels what is running (the host still asks first)
        BtnFullReset.Content = state.CanReset || _lastSnapshot.Phase == ProductionPhase.Idle ? "اعادة تشغيل" : "إعادة بدء — إلغاء";
        SetControl(BtnFullReset, _lastSnapshot.Connected && _lastSnapshot.Phase != ProductionPhase.Idle, "#B03A3F");
        SetControl(BtnPause, state.CanUsePauseButton, _held ? "#1E8F5A" : "#EF6C00");
        ControlHint.Text = !_lastSnapshot.Connected
            ? "الأوامر معطلة — لا يوجد اتصال حي بالـPLC" + NoPortHint()
            : _held
                ? "متوقف مؤقتاً — الاستئناف يتابع نفس الخلطة من موضع الـLadder الحالي"
                : state.CanPause
                    ? "الدورة نشطة — يمكن إيقاف التحميل مؤقتاً (زر المسافة)"
                    : state.CanReset
                        ? "اكتملت الدورة — إعادة الضبط متاحة"
                        : "متصل — الأوامر المتاحة فقط ظاهرة بألوانها";
        if (_lastSnapshot.Connected && (!state.CanStart || _hardBlock) && _startBlock.Length > 0) ControlHint.Text += "\n" + _startBlock + (_hardBlock ? "" : " — جرّب «إعادة البدء»");
        ControlHint.Foreground = Ui.F(Hex(!_lastSnapshot.Connected ? "#7A1F1F" : _held ? "#9A5B00" : "#59636E"));
    }
    private static void SetControl(Button button, bool enabled, string activeColor)
    {
        button.IsEnabled = enabled;
        button.Background = Ui.Bg(Hex(enabled ? activeColor : "#9AA3AD"));
        button.Foreground = Ui.F(Hex(enabled ? "#FFFFFF" : "#F1F3F5"));
        button.BorderBrush = Ui.Bd(Hex(enabled ? activeColor : "#7D8791"));
        button.Cursor = enabled ? System.Windows.Input.Cursors.Hand : System.Windows.Input.Cursors.Arrow;
        button.Opacity = 1;
    }
    private void Start_Click(object s, RoutedEventArgs e) => ShowTab(true);
    private void Discharge_Click(object s, RoutedEventArgs e) => DischargeRequested?.Invoke();
    public void SetDischargeReady(bool ready) => BtnDischarge.Visibility = ready ? Visibility.Visible : Visibility.Collapsed;
    private void Pause_Click(object s, RoutedEventArgs e) => PauseRequested?.Invoke();
    private void Recover_Click(object s, RoutedEventArgs e) => RecoverRequested?.Invoke();
    public void SetRecoveryPending(bool pending) => BtnRecover.Visibility = pending ? Visibility.Visible : Visibility.Collapsed;
    /// <summary>«اعادة تشغيل»: after a finished cycle it is the normal reset/next request; otherwise the full PLC reset (the host asks for confirmation).</summary>
    private void Restart_Click(object s, RoutedEventArgs e) { if (ProductionControlPolicy.Resolve(_lastSnapshot, _held).CanReset) ResetRequested?.Invoke(); else FullResetRequested?.Invoke(); }
    /// <summary>«بدء»: starts on the saved form from either tab; an incomplete form opens the form page instead.</summary>
    private void Go_Click(object s, RoutedEventArgs e) { if (_formValid && _selRecipe is { } rcp) StartFormSubmitted?.Invoke(FormState, rcp); else ShowTab(true); }
    private void Info_Click(object s, RoutedEventArgs e) => ShowTab(false);
}

