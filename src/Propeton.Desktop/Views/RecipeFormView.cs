using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Propeton.Domain;
using Propeton.Infrastructure.Database;

namespace Propeton.Desktop.Views;

/// <summary>Legacy "الخلطة" screen (matches the two XP photos): blue title bar, tabs, mint recipe list on the right (رقم/اسم/كود),
/// name/code/yield/calculated w/c in the middle, materials on the left (aggregates white, cement teal, water blue, additive pink).
/// Technical analysis (EN 206 / ACI 211.1 / ASTM C138) is advisory and on its own tab. Local database only.</summary>
public sealed class RecipeFormView : UserControl
{
    private static readonly string[] AggNames = { "رمل", "مازار", "فولي", "عدسي" };
    private static readonly Brush Teal = Frozen("#2BB5B8"), Blue = Frozen("#9DB5E8"), Mint = Frozen("#A5EBD0"), Title = Frozen("#1F5FBF"), Deep = Frozen("#1B3FA0"), Box = Frozen("#F4F4F4");
    private static Brush Frozen(string hex) { var b = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!; b.Freeze(); return b; }

    private const double DesignHeight = 660, MinDesignWidth = 1080;
    private readonly SqlitePlantStore _store; private readonly SettingsService? _settings;
    private readonly ListView _list = new();
    private readonly TextBox _num = Tb(Box), _name = Tb(Box, 200), _code = Tb(Box, 200), _water = Tb(Blue), _addKg = Tb(Mint), _addPct = Tb(Mint), _yield = Tb(Box);
    private readonly TextBox[] _agg = { Tb(Box), Tb(Box), Tb(Box), Tb(Box) }, _cem = { Tb(Teal), Tb(Teal), Tb(Teal), Tb(Teal) };
    private readonly TextBlock[] _aggPct = { new(), new(), new(), new() }, _cemMode = { new(), new(), new(), new() };
    private readonly TextBlock _aggTotal = new() { FontSize = 22, FontWeight = FontWeights.Bold, Foreground = Ui.F(Brushes.White) }, _total = new() { FontSize = 22, FontWeight = FontWeights.Bold, Foreground = Ui.F(Brushes.White) }, _msg = new(), _wcCalc = new() { FontSize = 18, FontWeight = FontWeights.Bold };
    private readonly ComboBox _exp = new() { Width = 120 }, _slump = new() { Width = 120 }, _maxAgg = new() { Width = 120 };
    private readonly StackPanel _analysis = new();
    private int _currentId; private bool _loading;

    private readonly TextBlock _basisTitle = new(), _basisNote = new() { Foreground = Ui.F(Brushes.DimGray), Margin = new Thickness(0, 8, 0, 2) };
    public RecipeFormView(SqlitePlantStore store, SettingsService? settings = null)
    {
        _store = store; _settings = settings; FlowDirection = FlowDirection.RightToLeft;
        var root = new DockPanel();
        var bar = new Border { Background = Ui.Bg(Title), Padding = new Thickness(10, 4, 10, 4), CornerRadius = new CornerRadius(4, 4, 0, 0) };
        bar.Padding = new Thickness(14, 8, 14, 8); bar.Child = _basisTitle; _basisTitle.Foreground = Ui.F(Brushes.White); _basisTitle.FontWeight = FontWeights.Bold; _basisTitle.FontSize = 20;
        DockPanel.SetDock(bar, Dock.Top); root.Children.Add(bar);

        var tabs = new TabControl(); var t1 = new TabItem { Header = "المحددات" }; var t2 = new TabItem { Header = "التحليل الفني" };
        tabs.Items.Add(t1); tabs.Items.Add(t2); root.Children.Add(tabs);

        // ---- tab 1: list | middle | materials (RTL: first column is rightmost) ----
        var g = new Grid(); g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(270) }); g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _list.Background = Ui.Bg(Mint); _list.Foreground = Ui.F(Brushes.Black); var gv = new GridView();
        gv.Columns.Add(new GridViewColumn { Header = "رقم الخلطة", DisplayMemberBinding = new System.Windows.Data.Binding(nameof(Item.Number)), Width = 70 });
        gv.Columns.Add(new GridViewColumn { Header = "اسم الخلطة", DisplayMemberBinding = new System.Windows.Data.Binding(nameof(Item.Name)), Width = 90 });
        gv.Columns.Add(new GridViewColumn { Header = "كود الخلطة", DisplayMemberBinding = new System.Windows.Data.Binding(nameof(Item.Code)), Width = 90 });
        _list.View = gv; _list.SelectionChanged += (_, _) => { if (!_loading && _list.SelectedItem is Item it) Load(it.Recipe); };
        Grid.SetColumn(_list, 0); g.Children.Add(_list);

        var mid = new StackPanel { Margin = new Thickness(10, 6, 10, 0) };
        mid.Children.Add(Row("اسم الخلطة", _name, 90)); mid.Children.Add(Row("كود الخلطة", _code, 90));
        mid.Children.Add(new TextBlock { Text = "المعايير", FontSize = 20, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 14, 0, 4) });
        for (int i = 0; i < 4; i++) { var t = new TextBlock { Margin = new Thickness(0, 2, 0, 2), Padding = new Thickness(6, 3, 6, 3), Background = Ui.Bg(Box), Width = 200, Foreground = Ui.F(Brushes.DimGray) }; _cemMode[i] = t; mid.Children.Add(RowFE("سايلو الإسمنت " + (i + 1), t, 110)); }
        mid.Children.Add(Row("حجم الخلطة م³", _yield, 110)); // METREKUP
        var wr = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 2) }; wr.Children.Add(new TextBlock { Text = "ماء المحتسب", Width = 110, VerticalAlignment = VerticalAlignment.Center }); wr.Children.Add(new Border { Background = Ui.Bg(Box), Padding = new Thickness(10, 3, 10, 3), Child = _wcCalc }); mid.Children.Add(wr);
        var midCard = new Border { Background = Ui.Bg(Brushes.White), CornerRadius = new CornerRadius(8), BorderBrush = Ui.Bd(Frozen("#C9D5E2")), BorderThickness = new Thickness(1), Margin = new Thickness(4), Padding = new Thickness(8, 4, 8, 10), Child = mid }; Grid.SetColumn(midCard, 1); g.Children.Add(midCard);

        var left = new StackPanel { Margin = new Thickness(6, 6, 6, 0) };
        left.Children.Add(Row("رقم الخلطة", _num, 80));
        left.Children.Add(_basisNote);
        for (int i = 0; i < 4; i++) { var r = Row(AggNames[i], _agg[i], 80); _aggPct[i].Margin = new Thickness(8, 0, 0, 0); _aggPct[i].VerticalAlignment = VerticalAlignment.Center; _aggPct[i].Foreground = Ui.F(Brushes.DimGray); r.Children.Add(_aggPct[i]); left.Children.Add(r); }
        left.Children.Add(new Border { Height = 14 });
        left.Children.Add(new TextBlock { Text = "الإسمنت (كغ) — إسمنت n = سيلو n", Foreground = Ui.F(Brushes.DimGray), Margin = new Thickness(0, 4, 0, 2) });
        for (int i = 0; i < 4; i++) left.Children.Add(Row("إسمنت " + (i + 1), _cem[i], 80));
        var splitBtn = Btn("⚖ وزّع الإسمنت بالتساوي على السيلوهات المحددة", SplitCement, "#2BB5B8"); splitBtn.FontSize = 13; splitBtn.Padding = new Thickness(10, 4, 10, 4); splitBtn.ToolTip = "يجمع الإسمنت المكتوب ويقسمه بالتساوي على السيلوهات المختارة في «اختيار سايلو السمنت». الـPLC يسحب من كل سيلو كميته بالتتالي (سيلو 1 ثم 2 ...).";
        left.Children.Add(splitBtn);
        left.Children.Add(Row("ماء", _water, 80));
        var add = Row("مضاف", _addKg, 80); add.Children.Add(new TextBlock { Text = " % ", VerticalAlignment = VerticalAlignment.Center }); add.Children.Add(_addPct); _addPct.Width = 60; left.Children.Add(add);
        var tot = new Border { Background = Ui.Bg(Deep), Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 8, 0, 6), HorizontalAlignment = HorizontalAlignment.Left };
        var ts = new StackPanel { Orientation = Orientation.Horizontal }; ts.Children.Add(new TextBlock { Text = "الوزن الإجمالي للخلطة  ", Foreground = Ui.F(Brushes.White), FontSize = 16, VerticalAlignment = VerticalAlignment.Center }); ts.Children.Add(_total); ts.Children.Add(new TextBlock { Text = " كغ", Foreground = Ui.F(Brushes.White), FontSize = 16, VerticalAlignment = VerticalAlignment.Center }); tot.Child = ts;
        var aggBox = new Border { Background = Ui.Bg(new SolidColorBrush(Color.FromRgb(0x8A, 0x5A, 0x1E))), Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 8, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
        var asp = new StackPanel { Orientation = Orientation.Horizontal }; asp.Children.Add(new TextBlock { Text = "وزن الحصويات (ركام)  ", Foreground = Ui.F(Brushes.White), FontSize = 16, VerticalAlignment = VerticalAlignment.Center }); asp.Children.Add(_aggTotal); asp.Children.Add(new TextBlock { Text = " كغ", Foreground = Ui.F(Brushes.White), FontSize = 16, VerticalAlignment = VerticalAlignment.Center }); aggBox.Child = asp;
        tot.Margin = new Thickness(0, 4, 0, 6); tot.Child = ts; mid.Children.Add(aggBox); mid.Children.Add(tot);
        var btns = new WrapPanel(); btns.Children.Add(Btn("💾 حفظ (Ctrl+S)", Save, "#1E8F5A", true)); btns.Children.Add(Btn("＋ جديد", New, "#2F6DB5", true)); btns.Children.Add(Btn("🗑 حذف", Delete, "#C0392B", true)); mid.Children.Add(btns);
        _msg.TextWrapping = TextWrapping.Wrap; _msg.Margin = new Thickness(0, 6, 0, 0); mid.Children.Add(_msg);
        var leftCard = new Border { Background = Ui.Bg(Brushes.White), CornerRadius = new CornerRadius(8), BorderBrush = Ui.Bd(Frozen("#C9D5E2")), BorderThickness = new Thickness(1), Margin = new Thickness(4), Padding = new Thickness(8, 4, 8, 10), Child = left }; Grid.SetColumn(leftCard, 2); g.Children.Add(leftCard);
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.S && System.Windows.Input.Keyboard.Modifiers == System.Windows.Input.ModifierKeys.Control) { Save(); e.Handled = true; }
            else if (e.Key == System.Windows.Input.Key.Enter && e.OriginalSource is TextBox tb && !tb.AcceptsReturn) { tb.MoveFocus(new System.Windows.Input.TraversalRequest(System.Windows.Input.FocusNavigationDirection.Next)); e.Handled = true; }
        };
        // no scrolling: the whole form is scaled to the window (never clipped), and the columns are widened to use all of its width
        g.Height = DesignHeight; g.Width = MinDesignWidth;
        var fit = new Viewbox { Child = g, Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Top };
        var host = new Grid(); host.Children.Add(fit);
        host.SizeChanged += (_, e) => { if (e.NewSize.Height > 0) g.Width = Math.Max(MinDesignWidth, e.NewSize.Width * DesignHeight / e.NewSize.Height); };
        t1.Content = host;

        // ---- tab 2: technical analysis ----
        var ap = new StackPanel { Margin = new Thickness(12) };
        ap.Children.Add(new TextBlock { Text = "تحليل استرشادي مبني على EN 206 (جدول F.1، فئات الهبوط) وACI 211.1 (ماء الخلط) وASTM C138 (الكثافة). لا يمنع الحفظ ولا يُرسل للـPLC.", TextWrapping = TextWrapping.Wrap, Foreground = Ui.F(Brushes.DimGray) });
        foreach (var e in ConcreteReference.Exposures) _exp.Items.Add(e.Code); foreach (var k in ConcreteReference.SlumpClasses.Keys) _slump.Items.Add(k); foreach (var z in new[] { "10", "12", "19", "25", "38", "50", "75" }) _maxAgg.Items.Add(z);
        _exp.SelectedItem = "XC1"; _slump.SelectedItem = "S4"; _maxAgg.SelectedItem = "25";
        ap.Children.Add(RowFE("فئة التعرض", _exp, 110)); ap.Children.Add(RowFE("فئة الهبوط", _slump, 110)); ap.Children.Add(RowFE("أكبر ركام (مم)", _maxAgg, 110)); ap.Children.Add(_analysis);
        t2.Content = new ScrollViewer { Content = ap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Content = root;

        foreach (var t in _agg.Concat(_cem).Append(_water).Append(_addKg).Append(_yield)) t.TextChanged += (_, _) => UpdateTotal();
        _exp.SelectionChanged += (_, _) => UpdateTotal(); _slump.SelectionChanged += (_, _) => UpdateTotal(); _maxAgg.SelectionChanged += (_, _) => UpdateTotal();
        Reload(); New();
    }

    private sealed record Item(RecipeForm Recipe) { public int Number => Recipe.Number; public string Name => Recipe.Name; public string Code => Recipe.Code; }
    private static TextBox Tb(Brush bg, double w = 110) => new() { Width = w, MinHeight = 34, FontSize = 17, FontWeight = FontWeights.SemiBold, Background = Ui.Bg(bg), Foreground = Ui.F(Brushes.Black), BorderBrush = Ui.Bd(Frozen("#7F95AD")), BorderThickness = new Thickness(1.5), VerticalContentAlignment = VerticalAlignment.Center, FlowDirection = FlowDirection.LeftToRight, TextAlignment = TextAlignment.Right, Padding = new Thickness(6, 2, 6, 2) };
    private static StackPanel Row(string label, TextBox t, double lw) => RowFE(label, t, lw);
    private static StackPanel RowFE(string label, FrameworkElement t, double lw) { var p = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 2) }; p.Children.Add(new TextBlock { Text = label, Width = lw, FontSize = 15, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center }); p.Children.Add(t); return p; }
    private static Button Btn(string t, Action a, string color = "#E3ECF7", bool light = false) { var b = new Button { Content = t, Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(22, 7, 22, 7), FontSize = 16, FontWeight = FontWeights.Bold, Background = Ui.Bg(Frozen(color)), Foreground = Ui.F(light ? Brushes.White : Brushes.Black), BorderThickness = new Thickness(0) }; b.Click += (_, _) => a(); return b; }

    // Recipe values are kg per 1 m3 (PerM3, the engineer-confirmed basis): the analysis always uses 1 m3. Only under PerBatch is the batch size meaningful.
    private bool PerM3 => _settings is null || _settings.Get("recipe.weights_basis") != "PerBatch";
    private decimal DefaultYield => PerM3 ? 1m : (_settings?.GetDecimal("production.max_batch_m3") ?? 3m);
    /// <summary>Reload list and silo mode labels (called when the page is shown).</summary>
    public void Reload()
    {
        // the meaning of the typed numbers follows the same setting the download uses (recipe.weights_basis)
        var basis = _settings?.Get("recipe.weights_basis") == "PerBatch" ? "لخلطة كاملة" : "لكل 1 م³";
        _basisTitle.Text = $"الخلطة — إدخال وتعديل الوصفات (الكمية بالكيلوغرام {basis})"; _basisNote.Text = $"الكمية بالكيلوغرام ({basis})";
        _loading = true; _list.ItemsSource = _store.GetRecipeForms().Select(r => new Item(r)).ToList(); _loading = false;
        var slots = _store.GetSiloSlots(); for (int i = 0; i < 4; i++) _cemMode[i].Text = i < slots.Count ? slots[i].Mode : "";
    }
    private static string F(decimal v) => v.ToString("0.##", CultureInfo.InvariantCulture);
    private void Load(RecipeForm r)
    {
        _loading = true; _currentId = r.Id; _num.Text = r.Number.ToString(CultureInfo.InvariantCulture); _name.Text = r.Name; _code.Text = r.Code;
        for (int i = 0; i < 4; i++) { _agg[i].Text = F(r.AggregatesKg[i]); _cem[i].Text = F(r.CementKg[i]); }
        _water.Text = F(r.WaterKg); _addKg.Text = F(r.AdditiveKg); _addPct.Text = F(r.AdditivePct); _yield.Text = F(PerM3 ? 1m : (r.YieldM3 > 0 ? r.YieldM3 : DefaultYield)); _yield.IsEnabled = !PerM3; _loading = false; UpdateTotal(); _msg.Text = "";
    }
    private void SplitCement()
    {
        decimal total = 0; foreach (var t in _cem) { if (!P(t.Text, out var v)) { _msg.Text = "قيمة غير رقمية في الإسمنت"; return; } total += v; }
        var sel = _store.GetSiloSlots().Where(x => x.Selected).Select(x => x.Silo).OrderBy(x => x).ToList();
        if (sel.Count == 0) { _msg.Text = "لا يوجد سيلو محدد — حدده من «اختيار سايلو السمنت» أولاً."; return; }
        if (total <= 0) { _msg.Text = "اكتب كمية الإسمنت الكلية أولاً (في أي حقل)."; return; }
        decimal each = Math.Round(total / sel.Count, 2), first = total - each * (sel.Count - 1);
        for (int i = 0; i < 4; i++) _cem[i].Text = sel.Contains(i + 1) ? F(sel[0] == i + 1 ? first : each) : "0";
        _msg.Text = $"وُزّع {F(total)} كغ على {sel.Count} سيلو: " + string.Join("، ", sel.Select(x => $"سيلو {x} = {_cem[x - 1].Text}")) + " — اضغط حفظ.";
    }
    private void New() { _list.SelectedItem = null; Load(RecipeForm.Empty(_store.NextRecipeNumber())); _currentId = 0; }
    private static bool P(string s, out decimal v) { if (string.IsNullOrWhiteSpace(s)) { v = 0; return true; } return decimal.TryParse(s.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out v); }
    private RecipeForm? Read(out string? err)
    {
        err = null; var a = new decimal[4]; var c = new decimal[4];
        for (int i = 0; i < 4; i++) if (!P(_agg[i].Text, out a[i]) || !P(_cem[i].Text, out c[i])) { err = "قيمة غير رقمية في الكميات"; return null; }
        if (!P(_water.Text, out var w) || !P(_addKg.Text, out var ak) || !P(_addPct.Text, out var ap)) { err = "قيمة غير رقمية في الماء/المضاف"; return null; }
        if (!P(_yield.Text, out var y)) { err = "حجم الخلطة غير رقمي"; return null; }
        if (!int.TryParse(_num.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n)) { err = "رقم الخلطة غير صحيح"; return null; }
        return new RecipeForm(_currentId, n, _name.Text, _code.Text, a, c, w, ak, ap, y);
    }
    private void UpdateTotal()
    {
        if (_loading) return; var r = Read(out _); _analysis.Children.Clear(); _wcCalc.Text = "—";
        if (r == null) { _total.Text = "—"; _aggTotal.Text = "—"; return; }
        _aggTotal.Text = r.AggregatesKg.Sum().ToString("0.00", CultureInfo.InvariantCulture);
        _total.Text = r.TotalKg.ToString("0.00", CultureInfo.InvariantCulture);
        var agg = r.AggregatesKg.Sum(); for (int i = 0; i < 4; i++) _aggPct[i].Text = agg > 0 ? (r.AggregatesKg[i] / agg * 100).ToString("0.0", CultureInfo.InvariantCulture) + "%" : "";
        var cem = r.CementKg.Sum(); if (cem > 0) _wcCalc.Text = (r.WaterKg / cem).ToString("0.00", CultureInfo.InvariantCulture);
        int.TryParse(_maxAgg.SelectedItem as string, out var mx);
        var res = ConcreteMixAnalysis.Analyze(new MixInput(cem, r.WaterKg, r.AggregatesKg[0], r.AggregatesKg.Skip(1).Sum(), r.AdditiveKg, PerM3 ? 1m : (r.YieldM3 > 0 ? r.YieldM3 : DefaultYield), _exp.SelectedItem as string ?? "", _slump.SelectedItem as string ?? "", mx));
        foreach (var m in res)
        {
            var col = m.Status switch { MixStatus.Ok => Brushes.ForestGreen, MixStatus.Warn => Brushes.DarkOrange, MixStatus.Bad => Brushes.Firebrick, _ => Brushes.Gray };
            _analysis.Children.Add(new TextBlock { Foreground = Ui.F(col), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 2), Text = $"{m.Name}: {m.Value}" + (m.Reference.Length > 0 ? $"   [المرجع: {m.Reference}]" : "") + (m.Note.Length > 0 ? $" — {m.Note}" : "") });
        }
    }
    private void Save()
    {
        var r = Read(out var e); if (r == null) { _msg.Text = e; return; }
        var err = _store.SaveRecipeForm(r); if (err != null) { _msg.Text = err; return; }
        var num = r.Number; Reload(); _loading = true; _list.SelectedItem = (_list.ItemsSource as List<Item>)?.FirstOrDefault(i => i.Recipe.Number == num); _loading = false; _currentId = (_list.SelectedItem as Item)?.Recipe.Id ?? 0; _msg.Text = "تم الحفظ";
    }
    private void Delete()
    {
        if (_currentId == 0) { _msg.Text = "اختر خلطة محفوظة أولاً"; return; }
        if (MessageBox.Show("حذف الخلطة نهائياً؟", "تأكيد الحذف", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        var derr = _store.DeleteRecipeForm(_currentId); if (derr != null) { _msg.Text = derr; return; }
        Reload(); New(); _msg.Text = "تم الحذف";
    }
}
