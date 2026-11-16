using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Propeton.Domain;
using Propeton.Infrastructure.Database;

namespace Propeton.Desktop.Views;

/// <summary>Read-only page: compares "kg per batch" vs "kg per m³" for a chosen recipe and order quantity (pure calculation, no PLC access).</summary>
public sealed class RecipeBasisView : UserControl
{
    private readonly SqlitePlantStore _store; private readonly SettingsService _settings;
    private readonly ComboBox _recipe = new() { MinWidth = 280, Margin = new Thickness(0, 0, 10, 0) };
    private readonly TextBox _qty = new() { Width = 80, Text = "3", Margin = new Thickness(0, 0, 10, 0), FlowDirection = FlowDirection.LeftToRight };
    private readonly Grid _grid = new(); private readonly TextBlock _verdict = new() { TextWrapping = TextWrapping.Wrap, FontSize = 14, Margin = new Thickness(0, 12, 0, 0) };
    private readonly TextBlock _msg = new() { Foreground = Ui.F(Brushes.DarkRed), Margin = new Thickness(0, 6, 0, 0) };

    public RecipeBasisView(SqlitePlantStore store, SettingsService settings)
    {
        _store = store; _settings = settings; FlowDirection = FlowDirection.RightToLeft;
        var root = new StackPanel { Margin = new Thickness(8) };
        root.Children.Add(new TextBlock { Text = "مقارنة أساس الوصفة: لكل خلطة ↔ لكل م³", FontSize = 26, FontWeight = FontWeights.Bold });
        root.Children.Add(new TextBlock { Text = "حساب فقط — لا يتصل بالـPLC ولا يرسل شيئاً. الأساس المعتمد حالياً: " + (_settings.Get("recipe.weights_basis") == "PerBatch" ? "لكل خلطة" : "لكل م³") + ".",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 10) });
        var bar = new StackPanel { Orientation = Orientation.Horizontal };
        bar.Children.Add(new TextBlock { Text = "الوصفة: ", VerticalAlignment = VerticalAlignment.Center }); bar.Children.Add(_recipe);
        bar.Children.Add(new TextBlock { Text = "كمية الطلب (م³): ", VerticalAlignment = VerticalAlignment.Center }); bar.Children.Add(_qty);
        var go = new Button { Content = "قارن", Padding = new Thickness(18, 4, 18, 4) }; go.Click += (_, _) => Run(); bar.Children.Add(go);
        root.Children.Add(bar); root.Children.Add(_msg); root.Children.Add(_grid); root.Children.Add(_verdict);
        Content = new ScrollViewer { Content = root, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Loaded += (_, _) => Reload();
    }

    public void Reload()
    {
        var keep = (_recipe.SelectedItem as RecipeForm)?.Id;
        _recipe.ItemsSource = _store.GetRecipeForms().ToList();
        _recipe.DisplayMemberPath = "Name";
        _recipe.SelectedItem = _recipe.Items.OfType<RecipeForm>().FirstOrDefault(r => r.Id == keep) ?? _recipe.Items.OfType<RecipeForm>().FirstOrDefault();
    }

    private void Run()
    {
        _msg.Text = ""; _grid.Children.Clear(); _grid.RowDefinitions.Clear(); _grid.ColumnDefinitions.Clear(); _verdict.Text = "";
        if (_recipe.SelectedItem is not RecipeForm r) { _msg.Text = "اختر وصفة."; return; }
        if (!decimal.TryParse(_qty.Text.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var q)) { _msg.Text = "أدخل كمية صحيحة بالمتر المكعب (مثال 3.5)."; return; }
        var c = RecipeBasisComparator.Compare(r, q, _settings.GetDecimal("production.max_batch_m3"), _settings.GetInt("recipe.plc_weight_scale"), out var err);
        if (c is null) { _msg.Text = err ?? "تعذر الحساب"; return; }
        string[] head = { "المادة", "رقم الوصفة", "لكل خلطة (كغ)", "لكل م³ (كغ)", "الفرق (كغ)", "النسبة", "كلمة PLC (خلطة)", "كلمة PLC (م³)" };
        for (int i = 0; i < head.Length; i++) _grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        void Cell(string t, int row, int col, bool bold = false, Brush? fg = null)
        {
            var tb = new TextBlock { Text = t, Margin = new Thickness(10, 3, 10, 3), FontWeight = bold ? FontWeights.Bold : FontWeights.Normal, Foreground = Ui.F(fg ?? Brushes.Black), FlowDirection = FlowDirection.LeftToRight };
            Grid.SetRow(tb, row); Grid.SetColumn(tb, col); _grid.Children.Add(tb);
        }
        string F(decimal v) => v.ToString("0.##", CultureInfo.InvariantCulture);
        _grid.RowDefinitions.Add(new RowDefinition()); for (int i = 0; i < head.Length; i++) Cell(head[i], 0, i, true);
        int row = 1;
        foreach (var x in c.Rows)
        {
            _grid.RowDefinitions.Add(new RowDefinition());
            Cell(x.Name, row, 0); Cell(F(x.RecipeValue), row, 1); Cell(F(x.PerBatchKg), row, 2, true); Cell(F(x.PerM3Kg), row, 3);
            Cell(F(x.DiffKg), row, 4, false, Math.Abs(x.DiffKg) > 1 ? Brushes.DarkRed : Brushes.Black); Cell("×" + F(x.Ratio), row, 5); Cell(x.WordPerBatch.ToString(CultureInfo.InvariantCulture), row, 6); Cell(x.WordPerM3.ToString(CultureInfo.InvariantCulture), row, 7);
            row++;
        }
        _grid.RowDefinitions.Add(new RowDefinition());
        Cell("المجموع", row, 0, true); Cell("", row, 1); Cell(F(c.TotalPerBatchKg), row, 2, true); Cell(F(c.TotalPerM3Kg), row, 3, true); Cell(F(c.TotalPerM3Kg - c.TotalPerBatchKg), row, 4, true);
        _verdict.Text = $"الطلب {F(c.OrderM3)} م³ ⇒ {c.BatchCount} خلطة × {F(c.BatchM3)} م³ (السعة {F(c.MaxBatchM3)} م³).\n" + c.Verdict;
    }
}
