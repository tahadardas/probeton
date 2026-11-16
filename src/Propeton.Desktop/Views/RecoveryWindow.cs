using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Propeton.Desktop.ViewModels;
using Propeton.Domain;

namespace Propeton.Desktop.Views;

/// <summary>
/// Shows what an interrupted batch already received and what is left. The technician edits the quantities and approves; the program only calculates.
/// Approval re-activates the batch through the normal guarded start (authorization, idle PLC, write+readback, START once).
/// </summary>
public sealed class RecoveryWindow : Window
{
    private readonly Dictionary<string, TextBox> _boxes = new();
    public RecoveryWindow(MonitorViewModel vm, RecoveryPlan plan)
    {
        Title = "إكمال خلطة متوقفة"; Width = 760; SizeToContent = SizeToContent.Height; MaxHeight = 760; FlowDirection = FlowDirection.RightToLeft;
        WindowStartupLocation = WindowStartupLocation.CenterOwner; ResizeMode = ResizeMode.NoResize;
        var root = new StackPanel { Margin = new Thickness(16) };
        var src = plan.Source;
        root.Children.Add(new TextBlock { Text = "الخلطة توقفت قبل اكتمالها", FontSize = 22, FontWeight = FontWeights.Bold, Foreground = Ui.F(Brushes.DarkRed) });
        root.Children.Add(new TextBlock { Text = $"الخلطة {src.BatchNo} — {src.Recipe} — {src.Customer} {src.Truck}".Trim(), Margin = new Thickness(0, 2, 0, 8), TextWrapping = TextWrapping.Wrap });
        var grid = new Grid(); string[] head = { "المادة", "الهدف (كغ)", "نزل (كغ)", "المتبقي المقترح", "الكمية المعتمدة للتنزيل (كغ)" };
        for (int i = 0; i < head.Length; i++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = i == 4 ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
        void Cell(UIElement u, int r, int c) { Grid.SetRow(u, r); Grid.SetColumn(u, c); grid.Children.Add(u); }
        TextBlock T(string t, bool b = false) => new() { Text = t, FontWeight = b ? FontWeights.Bold : FontWeights.Normal, Margin = new Thickness(8, 4, 8, 4), VerticalAlignment = VerticalAlignment.Center };
        grid.RowDefinitions.Add(new RowDefinition()); for (int i = 0; i < head.Length; i++) Cell(T(head[i], true), 0, i);
        string F(decimal v) => v.ToString("0.#", CultureInfo.InvariantCulture);
        int row = 1;
        foreach (var l in plan.Lines)
        {
            grid.RowDefinitions.Add(new RowDefinition());
            Cell(T(l.Name), row, 0); Cell(T(F(l.Target)), row, 1); Cell(T(F(l.Delivered)), row, 2); Cell(T(F(l.Remaining), true), row, 3);
            var tb = new TextBox { Text = F(l.Remaining), Width = 110, FlowDirection = FlowDirection.LeftToRight, Margin = new Thickness(8, 2, 8, 2), HorizontalAlignment = HorizontalAlignment.Right };
            _boxes[l.Key] = tb; Cell(tb, row, 4); row++;
        }
        root.Children.Add(grid);
        root.Children.Add(new TextBlock { Text = string.Join("\n", plan.Warnings.Select(w => "⚠ " + w)), TextWrapping = TextWrapping.Wrap, Foreground = Ui.F(Brushes.DarkOrange), Margin = new Thickness(0, 10, 0, 8) });
        var who = new TextBox { Width = 220, Text = vm.Operator.Name };
        var who2 = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 4) }; who2.Children.Add(new TextBlock { Text = "اسم الفني المعتمِد: ", VerticalAlignment = VerticalAlignment.Center }); who2.Children.Add(who);
        root.Children.Add(who2);
        var ack = new CheckBox { Content = "راجعتُ الكميات فعلياً (الميزان والخلاط) وأتحمل مسؤولية تنزيلها؛ الحساب مجرد اقتراح.", Margin = new Thickness(0, 4, 0, 8) };
        root.Children.Add(ack);
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 8) };
        root.Children.Add(status);
        Button Btn(string t, string bg) => new() { Content = t, Background = Ui.Bg((Brush)new BrushConverter().ConvertFromString(bg)!), Foreground = Ui.F(Brushes.White), FontWeight = FontWeights.Bold, Padding = new Thickness(14, 6, 14, 6), Margin = new Thickness(0, 0, 8, 0) };
        var ok = Btn("✔ موافقة وإعادة التفعيل", "#2E7D32"); var later = Btn("لاحقاً", "#546E7A"); var drop = Btn("تجاهل نهائياً", "#B03A3F");
        ok.Click += async (_, _) =>
        {
            if (ack.IsChecked != true) { status.Text = "أكّد المراجعة والمسؤولية أولاً."; return; }
            var vals = new Dictionary<string, decimal>();
            foreach (var kv in _boxes)
            {
                if (!decimal.TryParse(kv.Value.Text.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var v) || v < 0) { status.Text = "كمية غير صحيحة في: " + plan.Lines.First(x => x.Key == kv.Key).Name; return; }
                vals[kv.Key] = v;
            }
            ok.IsEnabled = false; status.Text = "جارٍ تنزيل الكميات والتحقق منها…";
            var r = await vm.StartRecoveryAsync(plan, vals, who.Text.Trim());
            status.Text = vm.CommandMessage;
            if (r is { Outcome: Propeton.Domain.CommandOutcome.Acknowledged or Propeton.Domain.CommandOutcome.SentUnverified }) { await Task.Delay(1500); DialogResult = true; }
            else ok.IsEnabled = true;
        };
        later.Click += (_, _) => { DialogResult = false; };
        drop.Click += (_, _) =>
        {
            if (MessageBox.Show(this, "تجاهل الإكمال نهائياً؟ ستبقى الخلطة ناقصة في الطلبية.", "تأكيد", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            vm.DismissRecovery(who.Text.Trim()); DialogResult = false;
        };
        root.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Children = { ok, later, drop } });
        Content = new ScrollViewer { Content = root, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }
}
