using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Propeton.Domain;
using Propeton.Infrastructure.Database;

namespace Propeton.Desktop.Views;

/// <summary>Generic legacy data-entry screen built from <see cref="MasterCatalog"/>: list + search on the right, form on the left, جديد/حفظ/حذف. Local database only.</summary>
public sealed class MasterDataView : UserControl
{
    private readonly SqlitePlantStore _store; private readonly EntityDefinition _def;
    private readonly Dictionary<string, Control> _inputs = new(); private readonly ListBox _list = new(); private readonly TextBox _search = new() { Background = Ui.Bg(Brushes.White), Foreground = Ui.F(Brushes.Black) };
    private readonly TextBlock _msg = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
    private string? _currentCode; private List<MasterRecord> _all = new();

    public MasterDataView(SqlitePlantStore store, EntityDefinition def)
    {
        _store = store; _def = def; FlowDirection = FlowDirection.RightToLeft;
        var root = new Grid(); root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) }); root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(300) });
        var form = new StackPanel { Margin = new Thickness(0, 0, 12, 0) };
        form.Children.Add(new TextBlock { Text = def.Title, FontSize = 27, FontWeight = FontWeights.Bold });
        form.Children.Add(new TextBlock { Text = "الحقول من دليل المستخدم (" + def.ManualRef + "). تُحفظ محلياً في قاعدة البيانات.", Foreground = (Brush)Application.Current.FindResource("FgMuted"), Margin = new Thickness(0, 0, 0, 8) });
        foreach (var f in def.Fields)
        {
            if (f.Key == "code" && def.AutoCode) continue;
            Control input = f.Kind switch
            {
                FieldKind.Bool => new CheckBox { VerticalAlignment = VerticalAlignment.Center },
                FieldKind.Date => new DatePicker { Width = 200 },
                FieldKind.Ref => new ComboBox { Width = 280, DisplayMemberPath = "Label", SelectedValuePath = "Code" },
                _ => new TextBox { Width = 280, Background = Ui.Bg(Brushes.White), Foreground = Ui.F(Brushes.Black), IsReadOnly = f.ReadOnly, FlowDirection = f.Kind is FieldKind.Decimal or FieldKind.Int ? FlowDirection.LeftToRight : FlowDirection.RightToLeft },
            };
            _inputs[f.Key] = input;
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 2) };
            row.Children.Add(new TextBlock { Text = f.Label + (f.Required ? " *" : ""), Width = 200, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap }); row.Children.Add(input); form.Children.Add(row);
        }
        var bar = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) }; bar.Children.Add(Btn("جديد", New)); bar.Children.Add(Btn("حفظ", Save)); bar.Children.Add(Btn("حذف", Delete)); form.Children.Add(bar); form.Children.Add(_msg);
        root.Children.Add(new ScrollViewer { Content = form, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        var right = new DockPanel(); _search.TextChanged += (_, _) => Filter(); DockPanel.SetDock(_search, Dock.Top); right.Children.Add(_search);
        _list.DisplayMemberPath = "Label"; _list.SelectionChanged += (_, _) => { if (_list.SelectedItem is Row r) Load(r.Rec); }; right.Children.Add(_list); Grid.SetColumn(right, 1); root.Children.Add(right); Content = root;
        Reload();
    }

    private sealed record Row(MasterRecord Rec, string Label);
    private static Button Btn(string t, Action a) { var b = new Button { Content = t, Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(18, 4, 18, 4) }; b.Click += (_, _) => a(); return b; }
    private string Val(MasterRecord m, string k) => m.Values.TryGetValue(k, out var v) ? v : "";

    /// <summary>Reload list and reference choices (called whenever the page is shown).</summary>
    public void Reload()
    {
        foreach (var f in _def.Fields.Where(f => f.Kind == FieldKind.Ref)) { var cb = (ComboBox)_inputs[f.Key]; var keep = cb.SelectedValue as string; cb.ItemsSource = new[] { new LookupItem("", "—") }.Concat(_store.Lookup(f.RefEntity!).Select(x => new LookupItem(x.Code, x.Label))).ToList(); cb.SelectedValue = keep ?? ""; }
        _all = _store.ListMaster(_def.Key).ToList(); Filter();
    }
    private sealed record LookupItem(string Code, string Label);
    private void Filter()
    {
        var q = _search.Text.Trim();
        _list.ItemsSource = _all.Where(m => q.Length == 0 || m.Values.Values.Any(v => v.Contains(q, StringComparison.OrdinalIgnoreCase))).Select(m => new Row(m, $"{m.Code}   {Val(m, _def.NameKey)}")).ToList();
    }
    private void Load(MasterRecord m)
    {
        _currentCode = m.Code; _msg.Text = "";
        foreach (var f in _def.Fields) { if (!_inputs.TryGetValue(f.Key, out var c)) continue; var v = Val(m, f.Key); Set(c, f, v); }
    }
    private static void Set(Control c, EntityField f, string v)
    {
        switch (c) { case CheckBox cb: cb.IsChecked = v == "1"; break; case DatePicker dp: dp.SelectedDate = DateTime.TryParseExact(v, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null; break; case ComboBox co: co.SelectedValue = v; break; case TextBox tb: tb.Text = v; break; }
    }
    private void New()
    {
        _list.SelectedItem = null; _currentCode = null; _msg.Text = "";
        foreach (var f in _def.Fields) if (_inputs.TryGetValue(f.Key, out var c)) Set(c, f, f.Kind == FieldKind.Bool ? "1" : f.Kind == FieldKind.Date ? DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : "");
    }
    private Dictionary<string, string> Read()
    {
        var d = new Dictionary<string, string>();
        foreach (var (k, c) in _inputs) d[k] = c switch { CheckBox cb => cb.IsChecked == true ? "1" : "0", DatePicker dp => dp.SelectedDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "", ComboBox co => co.SelectedValue as string ?? "", TextBox tb => tb.Text, _ => "" };
        return d;
    }
    private void Save()
    {
        var code = _store.SaveMaster(_def.Key, _currentCode, Read(), out var err);
        if (code == null) { _msg.Text = err; return; }
        Reload(); _list.SelectedItem = (_list.ItemsSource as List<Row>)?.FirstOrDefault(r => r.Rec.Code == code); _msg.Text = "تم الحفظ (الكود " + code + ")";
    }
    private void Delete()
    {
        if (_currentCode == null) { _msg.Text = "اختر سجلاً محفوظاً أولاً"; return; }
        if (MessageBox.Show("حذف السجل نهائياً؟", "تأكيد الحذف", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        var err = _store.DeleteMaster(_def.Key, _currentCode); if (err != null) { _msg.Text = err; return; }
        Reload(); New(); _msg.Text = "تم الحذف";
    }
}
