using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using Propeton.Domain;
using Propeton.Infrastructure.Database;

namespace Propeton.Desktop.Views;

/// <summary>Data-driven settings editor: one row per SettingDefinition, grouped by category. Built in code so a new setting needs only a catalog entry.</summary>
public sealed class SettingsView : UserControl
{
    private sealed class Row
    {
        public SettingDefinition Def = null!; public FrameworkElement Editor = null!; public TextBlock Error = null!; public Button Reset = null!;
        public string Current() => Editor switch { CheckBox c => c.IsChecked == true ? "true" : "false", ComboBox b => b.SelectedItem as string ?? "", TextBox t => t.Text, _ => "" };
        public void Show(string v) { switch (Editor) { case CheckBox c: c.IsChecked = v == "true"; break; case ComboBox b: b.SelectedItem = v; break; case TextBox t: t.Text = v; break; } }
    }
    private readonly SettingsService _s; private readonly SqlitePlantStore _store;
    private readonly List<Row> _rows = new(); private readonly StackPanel _list = new(); private readonly ListBox _cats = new();
    private readonly TextBlock _status = new(); private readonly DataGrid _audit = new();
    private readonly TabControl _tabs = new();
    private readonly TextBox _search = new();
    /// <summary>What a card in the list belongs to: its section, its group, and the text the search looks at. Headers are the group titles.</summary>
    private sealed record CardTag(int Sec, int Grp, bool Header, string Text);
    private readonly HashSet<(int, int)> _collapsed = new();
    public event Action? Applied;
    /// <summary>Wired by MainWindow: read D208..D282 from the PLC (seconds per word).</summary>
    public Func<Task<(string Message, Dictionary<int, decimal?>? Values)>>? PlcTimesRead { get; set; }
    /// <summary>Wired by MainWindow: send differing time settings to the PLC; the argument asks the user to confirm the change list.</summary>
    public Func<Func<IReadOnlyList<string>, bool>, Task<(bool Ok, string Message, IReadOnlyList<string> Lines)>>? PlcTimesSend { get; set; }
    /// <summary>Wired by MainWindow: read the ladder's weighing thresholds (D288..D295, D327..D329, D566..D569); read only.</summary>
    public Func<Task<string>>? PlcLimitsRead { get; set; }
    /// <summary>Wired by MainWindow: store the PLC's current values as the originals.</summary>
    public Func<Task<string>>? PlcBaselineSave { get; set; }
    private readonly TextBlock _plcLimitsOut = new() { TextWrapping = TextWrapping.Wrap, FontSize = 13, Margin = new Thickness(0, 6, 0, 0), FlowDirection = FlowDirection.RightToLeft };
    private readonly TextBlock _plcTimesOut = new() { TextWrapping = TextWrapping.Wrap, FontSize = 13, Margin = new Thickness(0, 6, 0, 0) };

    public SettingsView(SettingsService s, SqlitePlantStore store)
    {
        _s = s; _store = store; FlowDirection = FlowDirection.RightToLeft;
        var root = new Grid { Margin = new Thickness(0) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); root.RowDefinitions.Add(new RowDefinition());
        var head = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
        head.Children.Add(new TextBlock { Text = "الإعدادات", FontSize = 27, FontWeight = FontWeights.Bold });
        head.Children.Add(new TextBlock { Text = "كل قيمة قابلة للتعديل وتُحفظ في قاعدة البيانات مع سجل تدقيق. الإعدادات المقفلة (🔒) ثابتة لأسباب سلامة ولا يغيّرها البرنامج.", Foreground = (Brush)FindResource("FgMuted"), TextWrapping = TextWrapping.Wrap });
        var bar = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        bar.Children.Add(Btn("💾 حفظ الكل", Save, "#106B64")); bar.Children.Add(Btn("↺ تراجع عن التعديلات", () => Load(), null));
        bar.Children.Add(Btn("⭳ تصدير JSON", Export, null)); bar.Children.Add(Btn("⭱ استيراد JSON", Import, null));
        _status.Margin = new Thickness(12, 0, 0, 0); _status.VerticalAlignment = VerticalAlignment.Center; bar.Children.Add(_status);
        head.Children.Add(bar); root.Children.Add(head);

        var body = new Grid(); Grid.SetRow(body, 1);
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(190) }); body.ColumnDefinitions.Add(new ColumnDefinition());
        _cats.ItemsSource = SettingsLayout.Sections.Select(x => x.Icon + "  " + x.Title).ToList(); _cats.SelectionChanged += (_, _) => Filter(); _cats.Margin = new Thickness(0, 0, 0, 0);
        _cats.Background = (Brush)FindResource("PanelBg"); _cats.Foreground = (Brush)FindResource("FgMain"); _cats.FontSize = 15; _cats.BorderThickness = new Thickness(0);
        _search.Margin = new Thickness(0, 0, 0, 6); _search.FontSize = 14; _search.ToolTip = "🔍 ابحث في كل الإعدادات (الاسم أو الوصف أو D208 أو المفتاح)";
        _search.TextChanged += (_, _) => Filter();
        var side = new Grid(); side.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); side.RowDefinitions.Add(new RowDefinition());
        Grid.SetRow(_search, 0); Grid.SetRow(_cats, 1); side.Children.Add(_search); side.Children.Add(_cats);
        body.Children.Add(side);
        _audit.ItemsSource = null; _audit.AutoGenerateColumns = false;
        foreach (var (h, b, w) in new[] { ("الوقت", "At", 160), ("الإعداد", "Key", 190), ("القديم", "Old", 110), ("الجديد", "New", 110), ("الإجراء", "Action", 80) })
            _audit.Columns.Add(new DataGridTextColumn { Header = h, Binding = new System.Windows.Data.Binding(b) { Mode = System.Windows.Data.BindingMode.OneWay, StringFormat = b == "At" ? "yyyy-MM-dd HH:mm:ss" : null }, Width = w });
        _tabs.Margin = new Thickness(10, 0, 0, 0); Grid.SetColumn(_tabs, 1);
        _tabs.Items.Add(new TabItem { Header = "القيم", Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _list } });
        _tabs.Items.Add(new TabItem { Header = "سجل التغييرات", Content = _audit });
        _tabs.SelectionChanged += (_, e) => { if (e.Source == _tabs && _tabs.SelectedIndex == 1) _audit.ItemsSource = _store.GetSettingAudit(); };
        body.Children.Add(_tabs); root.Children.Add(body); Content = root;
        Build(); _cats.SelectedIndex = 0; Load();
    }

    public void ShowCategory(string category) { var i = SettingsLayout.SectionOfCategory(category); if (i >= 0) { _search.Text = ""; _cats.SelectedIndex = i; _tabs.SelectedIndex = 0; } }
    private Button Btn(string t, Action a, string? bg) { var b = new Button { Content = t }; if (bg != null) b.Background = Ui.Bg((Brush)new BrushConverter().ConvertFromString(bg)!); b.Click += (_, _) => a(); return b; }

    private void Build()
    {
        for (int si = 0; si < SettingsLayout.Sections.Count; si++)
        for (int gi = 0; gi < SettingsLayout.Sections[si].Groups.Count; gi++)
        {
            var grp = SettingsLayout.Sections[si].Groups[gi];
            var mine = SettingsCatalog.All.Where(x => SettingsLayout.Place(x) == (si, gi)).ToList();
            if (mine.Count == 0 && !(si == 0 && gi == 0)) continue;
            if (si == 0 && gi is >= 4 and <= 8) _collapsed.Add((si, gi));   // the long PLC word lists start folded; click the title to open
            AddGroupHeader(si, gi, grp, mine.Count);
            foreach (var d in mine)
        {
            var row = new Row { Def = d };
            FrameworkElement ed = d.Kind switch
            {
                SettingKind.Bool => new CheckBox { VerticalAlignment = VerticalAlignment.Center, Content = d.Title, Foreground = (Brush)FindResource("FgMain"), FontSize = 15 },
                SettingKind.Choice => new ComboBox { ItemsSource = d.Choices, MinWidth = 190, FontSize = 15, Padding = new Thickness(6) },
                _ => new TextBox { MinWidth = 190, FontSize = 15, FlowDirection = FlowDirection.LeftToRight }
            };
            if (d.Risk == SettingRisk.Locked) ed.IsEnabled = false;
            row.Editor = ed; row.Error = new TextBlock { Foreground = Ui.F(Brushes.Firebrick), FontSize = 12, TextWrapping = TextWrapping.Wrap };
            row.Reset = new Button { Content = "↺", ToolTip = d.Key.StartsWith("plc.time.d", StringComparison.Ordinal) || d.Key.StartsWith("plc.limit.", StringComparison.Ordinal) ? "الرجوع إلى القيمة الأصلية المحفوظة من الـPLC (أو الافتراضية إن لم تُحفظ)" : "القيمة الافتراضية", MinHeight = 32, Padding = new Thickness(8, 2, 8, 2), IsEnabled = d.Risk != SettingRisk.Locked };
            row.Reset.Click += (_, _) => { row.Show(Propeton.Infrastructure.Plc.PlcBaseline.OriginalText(_s, d.Key) ?? d.Default); row.Error.Text = ""; };
            var card = new Border { Background = (Brush)FindResource("PanelBg"), CornerRadius = new CornerRadius(8), Padding = new Thickness(12), Margin = new Thickness(0, 0, 0, 8), Tag = new CardTag(si, gi, false, (d.Title + " " + d.Description + " " + d.Key + " " + grp.Title).ToLowerInvariant()) };
            var g = new Grid(); g.ColumnDefinitions.Add(new ColumnDefinition()); g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var left = new StackPanel();
            string badge = d.Risk == SettingRisk.Locked ? "🔒 " : d.Risk == SettingRisk.Sensitive ? "⚠ " : "";
            if (d.Kind != SettingKind.Bool) left.Children.Add(new TextBlock { Text = badge + d.Title + (d.Unit != "" ? $"  ({d.Unit})" : ""), FontSize = 15, FontWeight = FontWeights.SemiBold });
            else if (badge != "") left.Children.Add(new TextBlock { Text = badge.Trim(), FontSize = 13 });
            if (d.Description != "") left.Children.Add(new TextBlock { Text = d.Description, Foreground = (Brush)FindResource("FgMuted"), FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 6) });
            if (d.Risk == SettingRisk.Locked) left.Children.Add(new TextBlock { Text = d.LockReason, Foreground = Ui.F((Brush)new BrushConverter().ConvertFromString("#9A5B00")!), FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6) });
            if (d.Min.HasValue && d.Kind is SettingKind.Int or SettingKind.Decimal) left.Children.Add(new TextBlock { Text = $"المدى: {d.Min} – {d.Max}   |   الافتراضي: {d.Default}", FontSize = 11, Foreground = (Brush)FindResource("FgMuted") });
            var ctl = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) }; ctl.Children.Add(ed); ctl.Children.Add(row.Reset);
            left.Children.Add(ctl); left.Children.Add(row.Error); g.Children.Add(left); card.Child = g; _list.Children.Add(card); _rows.Add(row);
        }
        }
        // PLC time tools: first card of the "أزمنة PLC" category.
        var tools = new StackPanel();
        tools.Children.Add(new TextBlock { Text = "أزمنة الـPLC — قراءة / مقارنة / إرسال", FontSize = 16, FontWeight = FontWeights.Bold });
        tools.Children.Add(new TextBlock { Text = "«قراءة من PLC» تعرض القيم الحالية في الحقول (دون حفظ). «إرسال إلى PLC» يحفظ الإعدادات ثم يرسل الكلمات المختلفة فقط، مع قراءة تحقق بعد كل كتابة، وفقط والـPLC خامل. اقرأ أولاً وقارن مع شاشة Probeton القديمة للتأكد من معامل الوحدة.", Foreground = (Brush)FindResource("FgMuted"), FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 6) });
        var tb = new WrapPanel();
        tb.Children.Add(Btn("⭳ قراءة من PLC", () => _ = ReadPlcTimesAsync(), null));
        tb.Children.Add(Btn("⭱ إرسال إلى PLC", () => _ = SendPlcTimesAsync(), "#6A3FA0"));
        tb.Children.Add(Btn("💾 حفظ قيم الـPLC الحالية كأصلية", () => _ = SaveBaselineAsync(), null));
        tb.Children.Add(Btn("↺ إرجاع كل الحقول إلى الأصلية", RestoreAllOriginal, null));
        tools.Children.Add(tb); tools.Children.Add(_plcTimesOut);
        tools.Children.Add(new Separator { Margin = new Thickness(0, 10, 0, 6) });
        tools.Children.Add(new TextBlock { Text = "حدود الوزن في الـPLC (شرح + قراءة)", FontSize = 16, FontWeight = FontWeights.Bold });
        tools.Children.Add(new TextBlock { Text = "حدود الإبطاء والاهتزاز والميزان الفارغ التي يقارن بها السلم (BASAG / SONAG / VKNAG). تُعرض للاطلاع فقط؛ وهي قابلة للتعديل كحقول في هذا القسم (مع زر ↺ للأصلية) وتُرسل بنفس زر «إرسال إلى PLC» بعد تأكيدك؛ عدّلها بمعرفة مهندس الموقع.", TextWrapping = TextWrapping.Wrap, Foreground = (Brush)FindResource("FgMuted"), Margin = new Thickness(0, 2, 0, 4) });
        var lb = new WrapPanel(); lb.Children.Add(Btn("⭳ شرح حدود الوزن وقيمها الحالية", () => _ = ReadPlcLimitsAsync(), null));
        tools.Children.Add(lb); tools.Children.Add(_plcLimitsOut);
        var toolCard = new Border { Background = (Brush)FindResource("PanelBg"), CornerRadius = new CornerRadius(8), Padding = new Thickness(12), Margin = new Thickness(0, 0, 0, 8), Tag = new CardTag(0, 0, false, "plc أزمنة حدود قراءة إرسال أصلية baseline"), Child = tools };
        int at = _list.Children.Cast<Border>().ToList().FindIndex(b => b.Tag is CardTag { Header: true, Sec: 0, Grp: 0 });
        _list.Children.Insert(at < 0 ? _list.Children.Count : at + 1, toolCard);
    }

    private async Task SaveBaselineAsync()
    {
        if (PlcBaselineSave is null) { _plcTimesOut.Text = "غير متاح."; return; }
        if (MessageBox.Show("سيحفظ البرنامج القيم الموجودة الآن في الـPLC (الأزمنة وحدود الوزن) كقيم «أصلية» تستبدل المحفوظة سابقاً. تأكد أنها القيم السليمة التي تريد الرجوع إليها. متابعة؟", "حفظ القيم الأصلية", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        _plcTimesOut.Text = "جارٍ القراءة والحفظ…"; _plcTimesOut.Text = await PlcBaselineSave();
    }

    /// <summary>Puts every time / limit field back to its saved original (fields only: nothing is saved or sent until you press «حفظ الكل» and «إرسال إلى PLC»).</summary>
    private void RestoreAllOriginal()
    {
        int n = 0;
        foreach (var r in _rows.Where(x => x.Def.Key.StartsWith("plc.time.d", StringComparison.Ordinal) || x.Def.Key.StartsWith("plc.limit.", StringComparison.Ordinal)))
            if (Propeton.Infrastructure.Plc.PlcBaseline.OriginalText(_s, r.Def.Key) is { } t) { r.Show(t); r.Error.Text = ""; n++; }
        _plcTimesOut.Text = n == 0 ? "لا توجد قيم أصلية محفوظة بعد: اضغط «قراءة من PLC» أو «حفظ قيم الـPLC الحالية كأصلية»." : $"أُرجع {n} حقل إلى القيم الأصلية في الشاشة فقط. اضغط «حفظ الكل» ثم «إرسال إلى PLC» لتطبيقها على الـPLC.";
    }

    private async Task ReadPlcLimitsAsync()
    {
        if (PlcLimitsRead is null) { _plcLimitsOut.Text = "غير متاح."; return; }
        _plcLimitsOut.Text = "جارٍ القراءة…"; _plcLimitsOut.Text = await PlcLimitsRead();
    }

    private async Task ReadPlcTimesAsync()
    {
        if (PlcTimesRead is null) { _plcTimesOut.Text = "غير متاح."; return; }
        _plcTimesOut.Text = "جارٍ القراءة…";
        var (msg, vals) = await PlcTimesRead();
        if (vals is not null)
        {
            int diff = 0;
            foreach (var (w, v) in vals)
            {
                var wkey = Propeton.Domain.PlcWeightLimits.ByWord(w)?.Key ?? "plc.time.d" + w;
                var row = _rows.FirstOrDefault(r => r.Def.Key == wkey); if (row is null || v is null) continue;
                var txt = Propeton.Domain.PlcWeightLimits.IsLimit(w) ? ((int)v.Value).ToString(CultureInfo.InvariantCulture) : v.Value.ToString("0.##", CultureInfo.InvariantCulture);
                if (row.Current() != txt && decimal.TryParse(row.Current(), NumberStyles.Number, CultureInfo.InvariantCulture, out var cur) && cur != v.Value) diff++;
                row.Show(txt);
            }
            msg += $" عُرضت قيم الـPLC في الحقول ({diff} منها تختلف عن المحفوظ) — اضغط «حفظ الكل» لتثبيتها كإعدادات.";
        }
        _plcTimesOut.Text = msg;
    }

    private async Task SendPlcTimesAsync()
    {
        if (PlcTimesSend is null) { _plcTimesOut.Text = "غير متاح."; return; }
        Save(); if (_rows.Any(r => r.Def.Key.StartsWith("plc.time") && r.Error.Text != "")) { _plcTimesOut.Text = "❌ توجد قيم مرفوضة؛ صحّحها أولاً."; return; }
        _plcTimesOut.Text = "جارٍ الإرسال…";
        var (ok, msg, lines) = await PlcTimesSend(list => MessageBox.Show("ستُكتب هذه الأزمنة في الـPLC:\n\n" + string.Join("\n", list.Take(25)) + (list.Count > 25 ? $"\n… و{list.Count - 25} أخرى" : "") + "\n\nمتابعة؟", "إرسال الأزمنة إلى PLC", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes);
        _plcTimesOut.Text = (ok ? "✔ " : "❌ ") + msg + (lines.Count > 0 ? "\n" + string.Join("\n", lines.Take(30)) : "");
    }
    private void AddGroupHeader(int si, int gi, SettingsGroup grp, int count)
    {
        var arrow = new TextBlock { Text = _collapsed.Contains((si, gi)) ? "◂" : "▾", FontSize = 15, Margin = new Thickness(0, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        var title = new TextBlock { Text = $"{grp.Title}  ({count})", FontSize = 17, FontWeight = FontWeights.Bold, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        var line = new StackPanel { Orientation = Orientation.Horizontal }; line.Children.Add(arrow); line.Children.Add(title);
        var body = new StackPanel(); body.Children.Add(line);
        if (grp.Note != "") body.Children.Add(new TextBlock { Text = grp.Note, FontSize = 12, Foreground = (Brush)FindResource("FgMuted"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(22, 2, 0, 0) });
        var hdr = new Border { Padding = new Thickness(10, 7, 10, 7), Margin = new Thickness(0, 8, 0, 6), CornerRadius = new CornerRadius(6), Cursor = System.Windows.Input.Cursors.Hand, Child = body,
            Background = (Brush)FindResource("HeaderBg"), Tag = new CardTag(si, gi, true, ""), ToolTip = "اضغط لطيّ المجموعة أو فتحها" };
        hdr.MouseLeftButtonUp += (_, _) => { if (!_collapsed.Remove((si, gi))) _collapsed.Add((si, gi)); arrow.Text = _collapsed.Contains((si, gi)) ? "◂" : "▾"; Filter(); };
        _list.Children.Add(hdr);
    }

    private void Filter()
    {
        int sec = Math.Max(0, _cats.SelectedIndex); string q = _search.Text.Trim().ToLowerInvariant();
        foreach (Border b in _list.Children)
        {
            if (b.Tag is not CardTag t) { b.Visibility = Visibility.Collapsed; continue; }
            bool show;
            if (q == "") show = t.Sec == sec && (t.Header || !_collapsed.Contains((t.Sec, t.Grp)));
            else show = !t.Header && t.Text.Contains(q);
            b.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        }
    }
    private void Load() { foreach (var r in _rows) { r.Show(_s.Get(r.Def.Key)); r.Error.Text = ""; } _status.Text = ""; }

    private void Save()
    {
        int saved = 0, bad = 0;
        foreach (var r in _rows.Where(x => x.Def.Risk != SettingRisk.Locked))
        {
            var v = r.Current(); if (v == _s.Get(r.Def.Key)) continue;
            var err = _s.Set(r.Def.Key, v); r.Error.Text = err ?? ""; if (err == null) saved++; else bad++;
        }
        var split = Enumerable.Range(1, 4).Sum(i => _s.GetDecimal("production.agg_split_" + i.ToString(CultureInfo.InvariantCulture)));
        _status.Text = (bad > 0 ? $"❌ {bad} قيمة مرفوضة (انظر الحمراء). " : "") + (saved > 0 ? $"✔ حُفظ {saved}. " : bad == 0 ? "لا تغييرات. " : "") + (Math.Abs(split - 100m) > 0.1m ? $"⚠ مجموع نسب الركام {split:0.##}%." : "");
        if (saved > 0) Applied?.Invoke();
    }
    private void Export()
    {
        var d = new SaveFileDialog { Filter = "JSON|*.json", FileName = "propeton-settings.json" };
        if (d.ShowDialog() == true) { System.IO.File.WriteAllText(d.FileName, _s.ExportJson()); _status.Text = "✔ صُدِّر: " + d.FileName; }
    }
    private void Import()
    {
        var d = new OpenFileDialog { Filter = "JSON|*.json" }; if (d.ShowDialog() != true) return;
        var errs = _s.ImportJson(System.IO.File.ReadAllText(d.FileName));
        if (errs.Count > 0) { MessageBox.Show("رُفض الملف كاملاً، لم يتغير شيء:\n" + string.Join("\n", errs.Take(12)), "استيراد الإعدادات", MessageBoxButton.OK, MessageBoxImage.Warning); return; }
        Load(); Applied?.Invoke(); _status.Text = "✔ تم الاستيراد";
    }
}
