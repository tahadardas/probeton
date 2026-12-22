using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Propeton.Domain;

namespace Propeton.Desktop.Views;

/// <summary>What the operator typed in the in-panel start form (legacy Probeton «بدء الانتاج» page). Kept on disk so the next start reuses it.</summary>
public sealed record StartFormState(string Qty, int RecipeNumber, string Customer, string Site, string Truck, string Driver,
    string Service1, string Service2, string ExtraWater, string OrderNo)
{
    public static StartFormState Empty => new("", 0, "", "", "", "", "", "", "0", "");
}

public static class StartFormStore
{
    public static StartFormState Load(string path)
    {
        try { return File.Exists(path) ? JsonSerializer.Deserialize<StartFormState>(File.ReadAllText(path)) ?? StartFormState.Empty : StartFormState.Empty; }
        catch { return StartFormState.Empty; }
    }
    public static void Save(string path, StartFormState s)
    {
        try { var tmp = path + ".tmp"; File.WriteAllText(tmp, JsonSerializer.Serialize(s)); File.Move(tmp, path, true); } catch { /* remembering the form is a convenience only */ }
    }
}

public partial class ProductionView
{
    /// <summary>Raised on every edit so the host can persist the form.</summary>
    public event Action<StartFormState>? StartFormChanged;
    /// <summary>«تفعيل البدء» pressed with a selected recipe.</summary>
    public event Action<StartFormState, RecipeForm>? StartFormSubmitted;
    /// <summary>Host validation: summary line, or the reason the order cannot start.</summary>
    public Func<StartFormState, RecipeForm?, (string Summary, string? Error)>? StartPreview { get; set; }
    /// <summary>Current recipes; re-read whenever the start page is shown.</summary>
    public Func<IReadOnlyList<RecipeForm>>? RecipeSource { get; set; }

    private readonly TextBox _fQty = new(), _fCustomer = new(), _fSite = new(), _fTruck = new(), _fDriver = new(), _fService1 = new(), _fService2 = new(), _fExtraWater = new(), _fOrderNo = new();
    /// <summary>The recipe field is a button: it opens the recipe picker window (list + details), never a drop-down.</summary>
    private readonly Button _fRecipe = new() { HorizontalContentAlignment = HorizontalAlignment.Center, Cursor = System.Windows.Input.Cursors.Hand, ToolTip = "اضغط لاختيار الخلطة من القائمة" };
    private IReadOnlyList<RecipeForm> _forms = Array.Empty<RecipeForm>();
    private RecipeForm? _selRecipe;
    private readonly TextBlock _fDone = new();
    private bool _formLoading, _formLoaded, _tabStart, _formValid, _runSeen, _wasIdle = true;
    private int _wantedRecipe;
    internal static string RecipeLabel(RecipeForm f) => string.IsNullOrWhiteSpace(f.Code) ? f.Name : string.IsNullOrWhiteSpace(f.Name) || f.Name == f.Code ? f.Code : f.Code + " — " + f.Name;

    private void BuildStartForm()
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new() { Width = new GridLength(140) }); g.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        void Row(string label, FrameworkElement c)
        {
            int r = g.RowDefinitions.Count; g.RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star), MaxHeight = 90 });   // rows share the panel height: no scrolling on any screen
            var lb = new Border { Style = (Style)FindResource("Box"), Child = new TextBlock { Text = label, Style = (Style)FindResource("Lbl"), FontSize = 17, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center } };
            c.Margin = new Thickness(1); c.MinHeight = 0; c.FlowDirection = FlowDirection.RightToLeft;
            NumberSubstitution.SetSubstitution(c, NumberSubstitutionMethod.European);   // 300 stays 300, never ٣٠٠
            if (c is Control k) { k.Padding = new Thickness(6, 0, 6, 0); k.FontSize = 19; k.FontWeight = FontWeights.SemiBold; k.VerticalContentAlignment = VerticalAlignment.Center; }
            Grid.SetRow(lb, r); Grid.SetRow(c, r); Grid.SetColumn(c, 1); g.Children.Add(lb); g.Children.Add(c);
        }
        _fQty.FlowDirection = FlowDirection.LeftToRight; _fQty.ToolTip = "المقدار بالمتر المكعب؛ يُقسَّم تلقائياً على خلطات حسب سعة الخلاطة في الإعدادات";
        // quantity with −/+ steps (0.5 m³) for mouse/touch operators
        var qg = new Grid(); qg.ColumnDefinitions.Add(new() { Width = new GridLength(52) }); qg.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) }); qg.ColumnDefinitions.Add(new() { Width = new GridLength(52) });
        Button Step(string t, decimal d, int col)
        {
            var b = new Button { Content = t, FontSize = 24, FontWeight = FontWeights.Bold, Padding = new Thickness(0), MinHeight = 0, MinWidth = 0, Focusable = false, ToolTip = d > 0 ? "زيادة نصف متر" : "إنقاص نصف متر" };
            b.Click += (_, _) => { decimal.TryParse(_fQty.Text.Trim().Replace(',', '.'), System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var cur); _fQty.Text = OrderPlanner.Fmt(Math.Max(0, cur + d)); };
            Grid.SetColumn(b, col); qg.Children.Add(b); return b;
        }
        Step("−", -0.5m, 0); Step("+", 0.5m, 2); Grid.SetColumn(_fQty, 1); qg.Children.Add(_fQty);
        _fQty.MinHeight = 0; _fQty.Padding = new Thickness(6, 0, 6, 0); _fQty.FontWeight = FontWeights.Bold; _fQty.VerticalContentAlignment = VerticalAlignment.Center; _fQty.Margin = new Thickness(1, 0, 1, 0);
        Row("المقدار (م³)", qg); qg.FlowDirection = FlowDirection.LeftToRight; _fQty.TextAlignment = TextAlignment.Center;
        Row("الخلطة", _fRecipe); _fRecipe.FontSize = 21; _fRecipe.FontWeight = FontWeights.Bold; Row("المشتري", _fCustomer); // site / truck / driver / services were removed from the panel on request (they squeezed quantity and recipe); their saved values stay empty
        Row("إضافة الماء (لتر)", _fExtraWater); _fExtraWater.ToolTip = "لترات ماء إضافية للطلبية كلها، تُوزَّع بالتساوي على خلطاتها";
        _fDone.Style = (Style)FindResource("Num"); _fDone.Text = "0.00"; Row("المقدار الحاضر", new Border { Style = (Style)FindResource("Box"), Child = _fDone });
        Row("طلبية", _fOrderNo);
        _fQty.FontSize = 22; _fQty.FlowDirection = _fExtraWater.FlowDirection = _fOrderNo.FlowDirection = FlowDirection.LeftToRight; _fExtraWater.TextAlignment = _fOrderNo.TextAlignment = TextAlignment.Right; _fQty.TextAlignment = TextAlignment.Center;
        NumberSubstitution.SetSubstitution(_fDone, NumberSubstitutionMethod.European);
        StartHost.Children.Add(g);
        foreach (var t in new[] { _fQty, _fCustomer, _fSite, _fTruck, _fDriver, _fService1, _fService2, _fExtraWater, _fOrderNo }) t.TextChanged += (_, _) => FormEdited();
        _fRecipe.Click += (_, _) => PickRecipe();
        IsVisibleChanged += (_, _) => { if (IsVisible) ReloadRecipes(); };
    }

    private StartFormState FormState => new(_fQty.Text.Trim(), _wantedRecipe, _fCustomer.Text.Trim(), _fSite.Text.Trim(), _fTruck.Text.Trim(), _fDriver.Text.Trim(),
        _fService1.Text.Trim(), _fService2.Text.Trim(), _fExtraWater.Text.Trim(), _fOrderNo.Text.Trim());

    private void FormEdited()
    {
        if (_formLoading) return;
        if (_formLoaded) StartFormChanged?.Invoke(FormState);
        RefreshPreview();
    }

    private void RefreshPreview()
    {
        var (sum, err) = StartPreview?.Invoke(FormState, _selRecipe) ?? ("", "غير جاهز");
        _formValid = err is null;
        StartSummary.Text = err is null ? sum : "⛔ " + err;
        StartSummary.Foreground = (TryFindResource(err is null ? "Ok" : "Warn") as Brush) ?? Brushes.Gray;
        ApplyControlState();
    }

    /// <summary>Restores the saved form once (values typed later are never overwritten) and fills the recipe list.</summary>
    public void LoadStartForm(StartFormState saved)
    {
        _formLoading = true;
        try
        {
            _fQty.Text = saved.Qty; _fCustomer.Text = saved.Customer; _fSite.Text = _fTruck.Text = _fDriver.Text = "";
            _fService1.Text = _fService2.Text = ""; _fExtraWater.Text = string.IsNullOrWhiteSpace(saved.ExtraWater) ? "0" : saved.ExtraWater; _fOrderNo.Text = saved.OrderNo;
            _wantedRecipe = saved.RecipeNumber;
        }
        finally { _formLoading = false; }
        _formLoaded = true; ReloadRecipes();
    }

    private void ReloadRecipes()
    {
        try { _forms = RecipeSource?.Invoke() ?? Array.Empty<RecipeForm>(); } catch { return; }
        _selRecipe = _forms.FirstOrDefault(f => f.Number == _wantedRecipe) ?? _forms.FirstOrDefault();
        if (_selRecipe is not null) _wantedRecipe = _selRecipe.Number;
        _fRecipe.Content = _selRecipe is null ? "اضغط لاختيار الخلطة ☰" : RecipeLabel(_selRecipe) + "   ☰";
        RefreshPreview();
    }

    private void PickRecipe()
    {
        ReloadRecipes();
        var w = new RecipePickerWindow(_forms, _wantedRecipe) { Owner = Window.GetWindow(this) };
        if (w.ShowDialog() != true || w.Selected is null) return;
        _wantedRecipe = w.Selected.Number; ReloadRecipes();
        if (_formLoaded) StartFormChanged?.Invoke(FormState);
    }

    private void ShowTab(bool start)
    {
        _tabStart = start;
        StartPane.Visibility = start ? Visibility.Visible : Visibility.Collapsed; InfoPane.Visibility = start ? Visibility.Collapsed : Visibility.Visible;
        TotalsRow.Visibility = InfoPane.Visibility;
        void Tab(Button b, bool on) { b.Background = Ui.Bg(Hex(on ? "#2F6DB5" : "#46525E")); b.Foreground = Ui.F(Hex(on ? "#FFFFFF" : "#D5DCE3")); b.BorderBrush = Ui.Bd(Hex(on ? "#2F6DB5" : "#5A6672")); }
        Tab(BtnStart, start); Tab(BtnInfo, !start);
        if (start) ReloadRecipes();
    }
    /// <summary>Called by the host after a successful start: the operator watches the weights table.</summary>
    public void ShowInfoTab() => ShowTab(false);
}

/// <summary>Recipe picker: every recipe in one list; the quantities of the highlighted recipe are shown underneath before it is chosen.</summary>
public sealed class RecipePickerWindow : Window
{
    public RecipeForm? Selected { get; private set; }
    public RecipePickerWindow(IReadOnlyList<RecipeForm> forms, int currentNumber)
    {
        Title = "اختيار الخلطة"; Width = 780; Height = 660; MinWidth = 560; MinHeight = 480; WindowStartupLocation = WindowStartupLocation.CenterOwner; FlowDirection = FlowDirection.RightToLeft; FontSize = 15;
        SetResourceReference(BackgroundProperty, "PageBg"); SetResourceReference(ForegroundProperty, "FgMain"); NumberSubstitution.SetSubstitution(this, NumberSubstitutionMethod.European);
        var list = new ListBox { FontSize = 22, FontWeight = FontWeights.SemiBold, Margin = new Thickness(12, 12, 12, 6) };
        NumberSubstitution.SetSubstitution(list, NumberSubstitutionMethod.European);
        foreach (var f in forms) list.Items.Add(new ListBoxItem { Content = ProductionView.RecipeLabel(f), Tag = f, Padding = new Thickness(14, 9, 14, 9) });
        var title = new TextBlock { FontSize = 18, FontWeight = FontWeights.Bold, Margin = new Thickness(4, 0, 4, 6) }; title.SetResourceReference(TextBlock.ForegroundProperty, "AccentText");
        var tiles = new System.Windows.Controls.Primitives.UniformGrid { Columns = 4 };
        var info = new StackPanel { Margin = new Thickness(12, 0, 12, 6) }; info.Children.Add(title); info.Children.Add(tiles);
        var ok = new Button { Content = "✔  اختيار", IsDefault = true, FontSize = 18, FontWeight = FontWeights.Bold, Padding = new Thickness(34, 9, 34, 9), Margin = new Thickness(0, 0, 10, 0), Background = Ui.Bg(Brushes.SeaGreen), Foreground = Ui.F(Brushes.White) };
        var cancel = new Button { Content = "إلغاء", IsCancel = true, FontSize = 16, Padding = new Thickness(24, 9, 24, 9) };
        var foot = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(12, 4, 12, 12) }; foot.Children.Add(ok); foot.Children.Add(cancel);
        void Tile(string name, decimal v, bool total = false)
        {
            var n = new TextBlock { Text = name, FontSize = 13, HorizontalAlignment = HorizontalAlignment.Center }; n.SetResourceReference(TextBlock.ForegroundProperty, "AccentText");
            var val = new TextBlock { Text = v.ToString("#,0.##", System.Globalization.CultureInfo.InvariantCulture), FontSize = 22, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center, FlowDirection = FlowDirection.LeftToRight, Opacity = v == 0 && !total ? 0.4 : 1 };
            var sp = new StackPanel(); sp.Children.Add(n); sp.Children.Add(val);
            var b = new Border { Margin = new Thickness(3), Padding = new Thickness(6, 5, 6, 5), BorderThickness = new Thickness(total ? 2 : 1), CornerRadius = new CornerRadius(4), Child = sp };
            b.SetResourceReference(Border.BackgroundProperty, "PanelBg"); b.SetResourceReference(Border.BorderBrushProperty, total ? "Ok" : "PanelBorder"); tiles.Children.Add(b);
        }
        void Show()
        {
            tiles.Children.Clear(); ok.IsEnabled = list.SelectedItem is ListBoxItem;
            if ((list.SelectedItem as ListBoxItem)?.Tag is not RecipeForm f) { title.Text = forms.Count == 0 ? "لا توجد خلطات محفوظة — أنشئ خلطة من «الضبط» أولاً" : "اختر خلطة لعرض معلوماتها"; return; }
            title.Text = $"الخلطة {ProductionView.RecipeLabel(f)} — الكميات المحفوظة (كغ)";
            for (int i = 0; i < 4; i++) Tile(ViewModels.ProductionTable.Names[i], i < f.AggregatesKg.Length ? f.AggregatesKg[i] : 0);
            for (int i = 0; i < 4; i++) Tile("سمنت " + (i + 1), i < f.CementKg.Length ? f.CementKg[i] : 0);
            Tile("ماء", f.WaterKg); Tile("مضاف", f.AdditiveKg); Tile("الوزن الكلي", f.TotalKg, true);
        }
        void Accept() { if ((list.SelectedItem as ListBoxItem)?.Tag is RecipeForm f) { Selected = f; DialogResult = true; } }
        list.SelectionChanged += (_, _) => Show(); list.MouseDoubleClick += (_, _) => Accept(); ok.Click += (_, _) => Accept();
        var root = new DockPanel(); DockPanel.SetDock(foot, Dock.Bottom); DockPanel.SetDock(info, Dock.Bottom); root.Children.Add(foot); root.Children.Add(info); root.Children.Add(list);
        Content = root;
        for (int i = 0; i < forms.Count; i++) if (forms[i].Number == currentNumber) list.SelectedIndex = i;
        if (list.SelectedIndex < 0 && forms.Count > 0) list.SelectedIndex = 0;
        Show();
        Loaded += (_, _) => { (list.SelectedItem as ListBoxItem)?.Focus(); list.ScrollIntoView(list.SelectedItem); };
    }
}
