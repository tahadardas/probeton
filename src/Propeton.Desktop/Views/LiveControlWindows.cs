using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Propeton.Desktop.ViewModels;
using Propeton.Domain;
using Propeton.Infrastructure.Database;
using Propeton.Infrastructure.Plc;

namespace Propeton.Desktop.Views;

/// <summary>One-time (revocable) record that a site engineer takes responsibility for live control of this controller.</summary>
public sealed class EngineerAuthorizationWindow : Window
{
    public string Engineer => _name.Text.Trim(); public string Sha => _sha.Text.Trim(); public string Reference => _ref.Text.Trim();
    private readonly TextBox _name = new() { Text = Environment.UserName }, _sha = new(), _ref = new() { Text = "اعتماد مهندس الموقع للتحكم الفعلي — " + DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) };
    private readonly CheckBox _ok = new() { Content = new TextBlock { Text = "أنا مهندس الموقع، وأتحمّل مسؤولية التحكم الفعلي بالمعدات عبر أوامر السجل المسمّاة فقط.", TextWrapping = TextWrapping.Wrap } };
    private readonly TextBlock _msg = new() { Foreground = Ui.F(Brushes.OrangeRed), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };

    public EngineerAuthorizationWindow(string suggestedSha)
    {
        Title = "اعتماد التحكم الفعلي"; Width = 640; SizeToContent = SizeToContent.Height; WindowStartupLocation = WindowStartupLocation.CenterOwner; FlowDirection = FlowDirection.RightToLeft;
        _sha.Text = suggestedSha;
        var p = new StackPanel { Margin = new Thickness(18) };
        p.Children.Add(new TextBlock { Text = "اعتماد المهندس", FontSize = 22, FontWeight = FontWeights.Bold });
        p.Children.Add(new TextBlock { Text = "يسمح هذا الاعتماد للبرنامج بإرسال أوامر السجل المسمّاة (بدء، إعادة ضبط، انتظار…) إلى الـPLC. لا يفتح كتابة عناوين حرة، ولا يعطّل الـE-Stop أو التشابكات. يُسجَّل الاسم والبصمة والمرجع ويمكن سحبه.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 12) });
        void Row(string l, TextBox t) { p.Children.Add(new TextBlock { Text = l, Margin = new Thickness(0, 6, 0, 2) }); t.FlowDirection = FlowDirection.LeftToRight; p.Children.Add(t); }
        Row("اسم المهندس", _name); Row("SHA-256 للبرنامج المحمّل في الـCPU (إن عُرف)", _sha); Row("مرجع الاعتماد", _ref);
        _ok.Margin = new Thickness(0, 12, 0, 0); p.Children.Add(_ok); p.Children.Add(_msg);
        var ok = new Button { Content = "اعتماد", IsDefault = true, Margin = new Thickness(0, 12, 8, 0), Padding = new Thickness(18, 6, 18, 6) };
        ok.Click += (_, _) =>
        {
            if (Engineer.Length < 2) { _msg.Text = "اسم المهندس مطلوب"; return; }
            if (Sha.Length > 0 && (Sha.Length != 64 || !Sha.All(Uri.IsHexDigit))) { _msg.Text = "SHA-256 يجب أن يكون 64 خانة Hex أو يُترك فارغًا"; return; }
            if (Reference.Length < 3) { _msg.Text = "المرجع مطلوب"; return; }
            if (_ok.IsChecked != true) { _msg.Text = "يلزم تأكيد المسؤولية"; return; }
            DialogResult = true;
        };
        var cancel = new Button { Content = "إلغاء", IsCancel = true, Margin = new Thickness(0, 12, 0, 0), Padding = new Thickness(18, 6, 18, 6) };
        var row = new StackPanel { Orientation = Orientation.Horizontal }; row.Children.Add(ok); row.Children.Add(cancel); p.Children.Add(row);
        Content = p;
    }
}

/// <summary>Choose the recipe (الخلطة) and number of batches, review it, then request START (D576=1) once.</summary>
public sealed class ProductionStartWindow : Window
{
    public RecipeForm? Recipe => (_combo.SelectedItem as Item)?.Form;
    public ProductionOrder? Order { get; private set; }
    private readonly MonitorViewModel _vm;
    private readonly SqlitePlantStore _store;
    private readonly ComboBox _combo = new() { MinWidth = 360 };
    private readonly TextBox _cap = new() { MinWidth = 90, FontSize = 18, FontWeight = FontWeights.Bold, Text = "2" };
    private readonly TextBox _qty = new() { MinWidth = 120, FontSize = 18, FontWeight = FontWeights.Bold };
    private readonly TextBox _customer = new(), _site = new(), _truck = new(), _driver = new(), _service1 = new(), _service2 = new(), _extraWater = new() { Text = "0" }, _orderNo = new();
    private readonly TextBox _mat = new() { IsReadOnly = true, FontFamily = new FontFamily("Consolas"), Height = 110, FlowDirection = FlowDirection.LeftToRight, Margin = new Thickness(0, 8, 0, 0) };
    private readonly TextBlock _summary = new() { FontSize = 15, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) };
    private readonly TextBox _plan = new() { IsReadOnly = true, FontFamily = new FontFamily("Consolas"), Height = 190, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, FlowDirection = FlowDirection.LeftToRight, Margin = new Thickness(0, 8, 0, 0) };
    private readonly TextBlock _msg = new() { Foreground = Ui.F(Brushes.OrangeRed), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
    private readonly TextBlock[] _tv = new TextBlock[5]; private readonly TextBlock _siloText = new();
    private sealed record Item(RecipeForm Form) { public override string ToString() => $"{Form.Number} — {Form.Code} — {Form.Name}"; }

    public ProductionStartWindow(SqlitePlantStore store, MonitorViewModel vm, string plcStateText, bool linkAnswering)
    {
        _vm = vm; _store = store;
        Title = "بدء الإنتاج"; Width = 940; SizeToContent = SizeToContent.Height; MaxHeight = Math.Max(560, SystemParameters.WorkArea.Height * 0.94); WindowStartupLocation = WindowStartupLocation.CenterOwner; FlowDirection = FlowDirection.RightToLeft; FontSize = 14;
        Background = Ui.Bg(new SolidColorBrush(Color.FromRgb(0xF1, 0xF5, 0xF9)));
        static SolidColorBrush H(string hex) => (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
        // ---- header band ----
        var head = new Border { Background = Ui.Bg(new LinearGradientBrush(Color.FromRgb(0x0F, 0x6F, 0x73), Color.FromRgb(0x1B, 0x3F, 0xA0), 0)), Padding = new Thickness(20, 12, 20, 12) };
        var hg = new Grid(); hg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); hg.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var ht = new StackPanel(); ht.Children.Add(new TextBlock { Text = "▶ بدء الإنتاج", FontSize = 28, FontWeight = FontWeights.Black, Foreground = Ui.F(Brushes.White) }); ht.Children.Add(new TextBlock { Text = "اختر الكمية والخلطة — يحسب البرنامج الخلطات والأوزان تلقائياً", Foreground = Ui.F(H("#D5EEF0")), FontSize = 14 });
        var chip = new Border { CornerRadius = new CornerRadius(14), Padding = new Thickness(12, 4, 12, 4), VerticalAlignment = VerticalAlignment.Center, Background = Ui.Bg(linkAnswering ? H("#1E8F5A") : H("#D9534F")), Child = new TextBlock { Text = "PLC: " + plcStateText + (linkAnswering ? "" : "  ⚠ لا يردّ"), Foreground = Ui.F(Brushes.White), FontWeight = FontWeights.Bold } };
        Grid.SetColumn(chip, 1); hg.Children.Add(ht); hg.Children.Add(chip); head.Child = hg;
        var root = new DockPanel(); DockPanel.SetDock(head, Dock.Top); root.Children.Add(head);

        // ---- footer buttons ----
        var ok = new Button { Content = "▶  تفعيل البدء", IsDefault = true, Margin = new Thickness(0, 0, 10, 0), Padding = new Thickness(34, 11, 34, 11), FontSize = 20, Background = Ui.Bg(H("#1E8F5A")), Foreground = Ui.F(Brushes.White), FontWeight = FontWeights.Bold, BorderThickness = new Thickness(0) };
        ok.Click += (_, _) =>
        {
            if (Recalc() is not { } r) return;
            decimal.TryParse(_extraWater.Text.Trim().Replace(',', '.'), System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var ew);
            Order = new ProductionOrder(r, _customer.Text.Trim(), _site.Text.Trim(), _truck.Text.Trim(), _driver.Text.Trim(), _service1.Text.Trim(), _service2.Text.Trim(), Math.Max(0, ew), _orderNo.Text.Trim(), Capacity()); _vm.RememberCapacity(Capacity()); DialogResult = true;
        };
        var cancel = new Button { Content = "إلغاء", IsCancel = true, Padding = new Thickness(24, 11, 24, 11), FontSize = 16 };
        var foot = new Border { Background = Ui.Bg(Brushes.White), BorderBrush = Ui.Bd(H("#C9D5E2")), BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(20, 12, 20, 12) };
        var fr = new StackPanel { Orientation = Orientation.Horizontal }; fr.Children.Add(ok); fr.Children.Add(cancel); fr.Children.Add(new Border { Width = 18 }); fr.Children.Add(_msg); _msg.VerticalAlignment = VerticalAlignment.Center; _msg.Margin = new Thickness(0); _msg.FontSize = 14; _msg.FontWeight = FontWeights.SemiBold; _msg.MaxWidth = 520; foot.Child = fr;
        DockPanel.SetDock(foot, Dock.Bottom); root.Children.Add(foot);

        // ---- body: input card (right) + summary card (left) ----
        Border Card(UIElement c, string? title = null, string accent = "#1B3FA0") { var sp = new StackPanel(); if (title != null) sp.Children.Add(new TextBlock { Text = title, FontSize = 18, FontWeight = FontWeights.Bold, Foreground = Ui.F(H(accent)), Margin = new Thickness(0, 0, 0, 6) }); sp.Children.Add(c); return new Border { Background = Ui.Bg(Brushes.White), CornerRadius = new CornerRadius(10), BorderBrush = Ui.Bd(H("#C9D5E2")), BorderThickness = new Thickness(1), Padding = new Thickness(16, 12, 16, 14), Margin = new Thickness(6), Child = sp, Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 8, ShadowDepth = 1, Opacity = .12 } }; }
        _qty.FontSize = 40; _qty.Width = 170; _qty.Height = 66; _qty.TextAlignment = TextAlignment.Center; _qty.VerticalContentAlignment = VerticalAlignment.Center; _qty.BorderBrush = Ui.Bd(H("#1B3FA0")); _qty.BorderThickness = new Thickness(2.5); _qty.ToolTip = "عدد الأمتار المكعبة المطلوب صبّها (يُقسَّم تلقائياً على خلطات حسب سعة الخلاط)";
        Button Step(string t, decimal d) { var b = new Button { Content = t, FontSize = 28, FontWeight = FontWeights.Bold, Width = 56, Height = 66, Margin = new Thickness(4, 0, 4, 0), Background = Ui.Bg(H("#E3ECF7")), Foreground = Ui.F(Brushes.Black) }; b.Click += (_, _) => { decimal.TryParse(_qty.Text.Trim().Replace(',', '.'), System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var cur); _qty.Text = OrderPlanner.Fmt(Math.Max(0, cur + d)); }; return b; }
        var qrow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 8) };
        qrow.Children.Add(Step("−", -0.5m)); qrow.Children.Add(_qty); qrow.Children.Add(Step("+", 0.5m)); qrow.Children.Add(new TextBlock { Text = "  م³", FontSize = 26, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center });
        var quick = new WrapPanel { Margin = new Thickness(0, 0, 0, 4) };
        foreach (var qv in new[] { 1m, 2m, 3m, 4m, 5m, 6m, 8m, 10m }) { var b = new Button { Content = OrderPlanner.Fmt(qv), MinWidth = 44, Margin = new Thickness(0, 0, 6, 4), Padding = new Thickness(8, 4, 8, 4), FontSize = 16, FontWeight = FontWeights.SemiBold }; b.Click += (_, _) => _qty.Text = OrderPlanner.Fmt(qv); quick.Children.Add(b); }
        var s1 = new StackPanel(); s1.Children.Add(qrow); s1.Children.Add(quick);
        _cap.Text = OrderPlanner.Fmt(vm.DefaultCapacityM3); _cap.FontSize = 20; _cap.Width = 80; _cap.TextAlignment = TextAlignment.Center; _cap.Padding = new Thickness(6, 3, 6, 3); _cap.ToolTip = "سعة الخلاطة لهذه الطلبية؛ تقسَّم الكمية إلى خلطات متساوية لا تتجاوزها. لا تزيد عن أقصى حجم للخلطة في الإعدادات.";
        var crow = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        crow.Children.Add(new TextBlock { Text = "سعة الخلاطة (م³): ", FontSize = 15, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center }); crow.Children.Add(_cap);
        foreach (var c in new[] { 1m, 1.5m, 2m, 2.5m, 3m }.Where(c => c <= vm.MaxBatchM3))
        { var b = new Button { Content = OrderPlanner.Fmt(c), Margin = new Thickness(6, 0, 0, 0), Padding = new Thickness(10, 3, 10, 3), MinWidth = 40 }; b.Click += (_, _) => _cap.Text = OrderPlanner.Fmt(c); crow.Children.Add(b); }
        crow.Children.Add(new TextBlock { Text = $"  (الحد الأقصى {OrderPlanner.Fmt(vm.MaxBatchM3)})", Foreground = Ui.F(Brushes.Gray), VerticalAlignment = VerticalAlignment.Center });
        s1.Children.Add(crow);
        _combo.FontSize = 20; _combo.MinWidth = 380; _combo.Height = 46; _combo.HorizontalAlignment = HorizontalAlignment.Stretch; _combo.VerticalContentAlignment = VerticalAlignment.Center;
        var inputs = new StackPanel(); inputs.Children.Add(Card(s1, "١) كم متراً مكعباً تريد؟")); inputs.Children.Add(Card(_combo, "٢) ما الخلطة (الوصفة)؟"));
        var g = new Grid { Margin = new Thickness(0, 4, 0, 0) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        void Row(string label, Control c) { int r = g.RowDefinitions.Count; g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); var t = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 3, 14, 3), MinWidth = 100 }; c.Margin = new Thickness(0, 3, 0, 3); Grid.SetRow(t, r); Grid.SetRow(c, r); Grid.SetColumn(c, 1); g.Children.Add(t); g.Children.Add(c); }
        Row("المشتري", _customer); Row("موقع العمل", _site); Row("الشاحنة", _truck); Row("السائق", _driver); Row("خدمة 1", _service1); Row("خدمة 2", _service2); Row("إضافة الماء (كغ)", _extraWater); Row("رقم الطلبية", _orderNo);
        inputs.Children.Add(new Expander { Header = "بيانات الطلبية (اختيارية): المشتري، الموقع، الشاحنة، السائق، الخدمات", IsExpanded = false, Margin = new Thickness(10, 2, 10, 4), Content = g });

        // summary: batches + total weight tiles
        _summary.FontSize = 20; _summary.Margin = new Thickness(0, 0, 0, 8); _summary.Foreground = Ui.F(H("#10253F"));
        var tiles = new UniformGrid { Columns = 2, Margin = new Thickness(-3, 0, -3, 0) };
        (string T, string C)[] tdef = { ("ركام (حصويات)", "#8A5A1E"), ("إسمنت", "#51606E"), ("ماء", "#1E88E5"), ("مضاف", "#8E44AD"), ("الوزن الكلي للطلبية", "#0F6F73") };
        for (int i = 0; i < tdef.Length; i++)
        {
            var v = new TextBlock { Text = "—", FontSize = 26, FontWeight = FontWeights.Black, Foreground = Ui.F(Brushes.White), HorizontalAlignment = HorizontalAlignment.Center }; _tv[i] = v;
            var sp = new StackPanel(); sp.Children.Add(new TextBlock { Text = tdef[i].T, Foreground = Ui.F(Brushes.White), Opacity = .92, FontSize = 14, HorizontalAlignment = HorizontalAlignment.Center }); sp.Children.Add(v); sp.Children.Add(new TextBlock { Text = "كغ", Foreground = Ui.F(Brushes.White), Opacity = .85, FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center });
            tiles.Children.Add(new Border { Background = Ui.Bg(H(tdef[i].C)), CornerRadius = new CornerRadius(8), Margin = new Thickness(3), Padding = new Thickness(8, 8, 8, 6), Child = sp });
        }
        _siloText.FontSize = 14; _siloText.TextWrapping = TextWrapping.Wrap; _siloText.Margin = new Thickness(0, 8, 0, 0); _siloText.Foreground = Ui.F(H("#33424F"));
        var sm = new StackPanel(); sm.Children.Add(_summary); sm.Children.Add(tiles); sm.Children.Add(_siloText);
        var tech = new StackPanel();
        tech.Children.Add(new TextBlock { Text = "المواد (لكل وحدة / الكمية):", Foreground = Ui.F(Brushes.Gray) }); tech.Children.Add(_mat);
        tech.Children.Add(new TextBlock { Text = "كلمات الـPLC لأول خلطة (تُكتب كلمةً كلمة مع قراءة تحقق قبل إرسال طلب البدء):", Margin = new Thickness(0, 10, 0, 0), Foreground = Ui.F(Brushes.Gray) }); tech.Children.Add(_plan);
        var right = new StackPanel(); right.Children.Add(Card(sm, "ملخّص الطلبية", "#0F6F73")); right.Children.Add(new Expander { Header = "تفاصيل فنية (للمهندس)", IsExpanded = false, Margin = new Thickness(10, 2, 10, 4), Content = tech });
        var body = new Grid(); body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(right, 1); body.Children.Add(inputs); body.Children.Add(right);
        root.Children.Add(new ScrollViewer { Content = new Border { Padding = new Thickness(10), Child = body }, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        var forms = store.GetRecipeForms(); foreach (var f in forms) _combo.Items.Add(new Item(f));
        _qty.TextChanged += (_, _) => Recalc(); _cap.TextChanged += (_, _) => Recalc(); _combo.SelectionChanged += (_, _) => Recalc();
        _mat.Height = 100; _plan.Height = 150;
        if (forms.Count == 0) _msg.Text = "لا توجد خلطات محفوظة. أنشئ خلطة من «الخلطات» أولًا."; else _combo.SelectedIndex = 0;
        Content = root;
        Loaded += (_, _) => { _qty.Focus(); _qty.SelectAll(); };
    }

    private decimal Capacity() => decimal.TryParse(_cap.Text.Trim().Replace(',', '.'), System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var c) ? c : 0m;

    /// <summary>Returns the quantity when everything is valid; otherwise shows the reason.</summary>
    private decimal? Recalc()
    {
        _msg.Text = ""; _plan.Text = ""; _summary.Text = ""; _mat.Text = ""; _siloText.Text = ""; foreach (var tv in _tv) if (tv != null) tv.Text = "—";
        if (Recipe is null) { _msg.Text = "اختر خلطة"; return null; }
        var selectedSilos = _store.GetSiloSlots().Where(s => s.Selected).Select(s => s.Silo).ToHashSet();
        var recipeSilos = CementSiloPolicy.RequiredBy(CementSiloRouting.Route(Recipe, selectedSilos).Batch ?? Recipe).ToArray();
        if (CementSiloRouting.Route(Recipe, selectedSilos).Error is { } siloError)
        {
            _msg.Text = "⛔ " + siloError + ". حدده من شاشة اختيار سيلوهات الإسمنت أولاً.";
            return null;
        }
        if (!decimal.TryParse(_qty.Text.Trim().Replace(',', '.'), System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var q)) { _msg.Text = "أدخل المقدار بالمتر المكعب"; return null; }
        var cap = Capacity();
        if (cap <= 0) { _msg.Text = "أدخل سعة الخلاطة بالمتر المكعب"; return null; }
        if (cap > _vm.MaxBatchM3) { _msg.Text = $"سعة الخلاطة {OrderPlanner.Fmt(cap)} م³ أكبر من الحد الأقصى المضبوط ({OrderPlanner.Fmt(_vm.MaxBatchM3)} م³) في الإعدادات › الإنتاج."; return null; }
        var (split, err) = OrderPlanner.Split(q, cap);
        if (split is null) { _msg.Text = err!; return null; }
        var (batch, words, perr) = _vm.PlanFor(Recipe, split.VolumeM3, 1);
        _summary.Text = $"{OrderPlanner.Fmt(q)} م³  =  {split.Count} خلطة × {OrderPlanner.Fmt(split.VolumeM3)} م³";
        { decimal kk = split.Count; string D(decimal v) => OrderPlanner.Fmt(Math.Round(v)); _tv[0].Text = D(batch.AggregatesKg.Sum() * kk); _tv[1].Text = D(batch.CementKg.Sum() * kk); _tv[2].Text = D(batch.WaterKg * kk); _tv[3].Text = D(batch.AdditiveKg * kk); _tv[4].Text = D(batch.TotalKg * kk); }
        _siloText.Text = $"الخلطة الواحدة: ركام {OrderPlanner.Fmt(batch.AggregatesKg.Sum())} + إسمنت {OrderPlanner.Fmt(batch.CementKg.Sum())} + ماء {OrderPlanner.Fmt(batch.WaterKg)} + مضاف {OrderPlanner.Fmt(batch.AdditiveKg)} = {OrderPlanner.Fmt(batch.TotalKg)} كغ\nسيلو الإسمنت المُرسَل للـPLC: " + (recipeSilos.Length == 0 ? "لا يوجد" : string.Join("، ", recipeSilos.Select(x => "سايلو " + x)));
        string L(string n, decimal perUnit, decimal total) => $"{n,-10} {OrderPlanner.Fmt(perUnit),10} {OrderPlanner.Fmt(total),10}";
        decimal k = split.Count;
        _mat.Text = $"{"المادة",-10} {"لكل وحدة",10} {"الكمية",10}\n" + L("ركام", batch.AggregatesKg.Sum() / split.VolumeM3, batch.AggregatesKg.Sum() * k) + "\n" + L("إسمنت", batch.CementKg.Sum() / split.VolumeM3, batch.CementKg.Sum() * k)
            + "\n" + L("ماء", batch.WaterKg / split.VolumeM3, batch.WaterKg * k) + "\n" + L("مضاف", batch.AdditiveKg / split.VolumeM3, batch.AdditiveKg * k);
        if (words is null) { _msg.Text = "⛔ " + perr; return null; }
        _plan.Text = string.Join("\n", words.Select(x => $"D{x.Word,-4} {x.Tag,-8} = {x.Value,-6} {x.Meaning}"));
        return q;
    }
}

/// <summary>Small loading window: spinner while the PLC is being contacted, big green check on success, red cross + retry on failure.</summary>
public sealed class ConnectionProgressWindow : Window
{
    private readonly TextBlock _icon = new() { FontSize = 64, HorizontalAlignment = HorizontalAlignment.Center, Foreground = Ui.F(Brushes.Gray), Text = "⌛" };
    private readonly TextBlock _text = new() { FontSize = 18, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 8, 0, 0) };
    private readonly TextBlock _detail = new() { FontSize = 12, Foreground = Ui.F(Brushes.Gray), HorizontalAlignment = HorizontalAlignment.Center, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 6, 0, 0) };
    private readonly ProgressBar _bar = new() { IsIndeterminate = true, Height = 8, Width = 280, Margin = new Thickness(0, 14, 0, 0) };
    private readonly StackPanel _buttons = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 14, 0, 0), Visibility = Visibility.Collapsed };
    private TaskCompletionSource<bool>? _retry;

    private ConnectionProgressWindow()
    {
        Title = "الاتصال بالـPLC"; Width = 400; SizeToContent = SizeToContent.Height; WindowStartupLocation = WindowStartupLocation.CenterOwner; ResizeMode = ResizeMode.NoResize; ShowInTaskbar = false; FlowDirection = FlowDirection.RightToLeft;
        var again = new Button { Content = "إعادة المحاولة", Padding = new Thickness(18, 6, 18, 6), Margin = new Thickness(0, 0, 8, 0) }; again.Click += (_, _) => _retry?.TrySetResult(true);
        var close = new Button { Content = "إغلاق", Padding = new Thickness(18, 6, 18, 6), IsCancel = true }; close.Click += (_, _) => _retry?.TrySetResult(false);
        _buttons.Children.Add(again); _buttons.Children.Add(close);
        var p = new StackPanel { Margin = new Thickness(24) }; foreach (UIElement e in new UIElement[] { _icon, _text, _bar, _detail, _buttons }) p.Children.Add(e);
        Content = p;
    }

    /// <summary>Shows the window, connects, verifies. Returns true when the PLC answered.</summary>
    public static async Task<bool> RunAsync(Window? owner, MonitorViewModel vm)
    {
        var w = new ConnectionProgressWindow { Owner = owner is { IsVisible: true } ? owner : null };
        w.Show();
        try
        {
            while (true)
            {
                w._icon.Text = "⌛"; w._icon.Foreground = Ui.F(Brushes.Gray); w._text.Text = "جارٍ الاتصال بالـPLC …"; w._detail.Text = vm.ConnectionText; w._bar.Visibility = Visibility.Visible; w._buttons.Visibility = Visibility.Collapsed;
                var r = await vm.ConnectAndVerifyAsync();
                w._bar.Visibility = Visibility.Collapsed;
                if (r.Ok)
                {
                    w._icon.Text = "✔"; w._icon.Foreground = Ui.F(new SolidColorBrush(Color.FromRgb(0x1E, 0x9E, 0x4F))); w._text.Text = "تم الاتصال بالـPLC"; w._detail.Text = r.Detail;
                    await Task.Delay(1400); return true;
                }
                w._icon.Text = "✘"; w._icon.Foreground = Ui.F(Brushes.OrangeRed); w._text.Text = "تعذر الاتصال بالـPLC"; w._detail.Text = r.Detail; w._buttons.Visibility = Visibility.Visible;
                w._retry = new TaskCompletionSource<bool>(); w.Closed += (_, _) => w._retry?.TrySetResult(false);
                if (!await w._retry.Task) return false;
            }
        }
        finally { if (w.IsVisible) w.Close(); }
    }
}
