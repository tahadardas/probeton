using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using Propeton.Domain;
using Propeton.Infrastructure.Database;

namespace Propeton.Desktop.Views;

public sealed class NotificationsView : UserControl
{
    private readonly SqlitePlantStore _store; private readonly DataGrid _grid = new(); private readonly CheckBox _only = new() { Content = "النشطة فقط", IsChecked = true, Foreground = (Brush)Application.Current.FindResource("FgMain"), Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _summary = new() { FontSize = 14, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 8, 0, 2) };
    public event Action? Changed;
    /// <summary>Who is acknowledging: the signed-in user.</summary>
    public Func<string> Actor { get; set; } = () => Environment.UserName;
    public NotificationsView(SqlitePlantStore store)
    {
        _store = store; FlowDirection = FlowDirection.RightToLeft;
        var root = new Grid(); root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); root.RowDefinitions.Add(new RowDefinition());
        var head = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
        head.Children.Add(new TextBlock { Text = "الإشعارات والإنذارات", FontSize = 27, FontWeight = FontWeights.Bold });
        head.Children.Add(new TextBlock { Text = "الإنذار يبقى نشطاً ما دام شرطه قائماً، ويُسجَّل عدد مرات التكرار. «إقرار» يعني أن المشغّل اطّلع ولا يغيّر حالة الآلة.", Foreground = (Brush)FindResource("FgMuted"), TextWrapping = TextWrapping.Wrap });
        head.Children.Add(_summary);
        var bar = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        var ack = new Button { Content = "✔ إقرار المحدد" }; ack.Click += (_, _) => { if (_grid.SelectedItem is NotificationItem n) { _store.AcknowledgeNotification(n.Id, Actor()); Reload(); } };
        var ackAll = new Button { Content = "✔✔ إقرار الكل" }; ackAll.Click += (_, _) => { _store.AcknowledgeNotification((int?)null, Actor()); Reload(); };
        var prune = new Button { Content = "🗑 حذف المنتهية القديمة" }; prune.Click += (_, _) => { _store.PruneNotifications(30); Reload(); };
        _only.Click += (_, _) => Reload();
        bar.Children.Add(ack); bar.Children.Add(ackAll); bar.Children.Add(prune); bar.Children.Add(_only); head.Children.Add(bar); root.Children.Add(head);
        _grid.AutoGenerateColumns = false; _grid.IsReadOnly = true; _grid.SelectionMode = DataGridSelectionMode.Single; _grid.HeadersVisibility = DataGridHeadersVisibility.Column; _grid.GridLinesVisibility = DataGridGridLinesVisibility.Horizontal; Grid.SetRow(_grid, 1);
        _grid.MouseDoubleClick += (_, _) => { if (_grid.SelectedItem is NotificationItem n && n.Active && n.AckedAt is null) { _store.AcknowledgeNotification(n.Id, Actor()); Reload(); } };
        var rowStyle = new Style(typeof(DataGridRow));
        rowStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(3)));
        var critical = new DataTrigger { Binding = new Binding(nameof(NotificationItem.Severity)), Value = Severity.Critical }; critical.Setters.Add(new Setter(Control.BackgroundProperty, new DynamicResourceExtension("DangerBg"))); critical.Setters.Add(new Setter(Control.ForegroundProperty, new DynamicResourceExtension("Danger"))); rowStyle.Triggers.Add(critical);
        var warning = new DataTrigger { Binding = new Binding(nameof(NotificationItem.Severity)), Value = Severity.Warning }; warning.Setters.Add(new Setter(Control.BackgroundProperty, new DynamicResourceExtension("WarnBg"))); warning.Setters.Add(new Setter(Control.ForegroundProperty, new DynamicResourceExtension("Warn"))); rowStyle.Triggers.Add(warning);
        var inactive = new DataTrigger { Binding = new Binding(nameof(NotificationItem.Active)), Value = false }; inactive.Setters.Add(new Setter(UIElement.OpacityProperty, .68)); rowStyle.Triggers.Add(inactive);
        _grid.RowStyle = rowStyle;
        DataGridTextColumn Col(string h, string path, double w, string? fmt = null) => new() { Header = h, Binding = new Binding(path) { Mode = BindingMode.OneWay, StringFormat = fmt }, Width = w };
        _grid.Columns.Add(Col("المستوى", nameof(NotificationItem.Severity), 80)); _grid.Columns.Add(Col("العنوان", nameof(NotificationItem.Title), 260));
        _grid.Columns.Add(new DataGridTextColumn { Header = "التفاصيل", Binding = new Binding(nameof(NotificationItem.Message)) { Mode = BindingMode.OneWay }, Width = new DataGridLength(1, DataGridLengthUnitType.Star), ElementStyle = Wrap() });
        _grid.Columns.Add(Col("التكرار", nameof(NotificationItem.Occurrences), 60)); _grid.Columns.Add(Col("أول ظهور", nameof(NotificationItem.FirstSeen), 140, "MM-dd HH:mm:ss"));
        _grid.Columns.Add(Col("نشط", nameof(NotificationItem.Active), 55)); _grid.Columns.Add(Col("أُقِرّ", nameof(NotificationItem.AckedAt), 140, "MM-dd HH:mm:ss"));
        _grid.RowHeight = double.NaN; root.Children.Add(_grid); Content = root; Reload();
    }
    private static Style Wrap() { var s = new Style(typeof(TextBlock)); s.Setters.Add(new Setter(TextBlock.TextWrappingProperty, TextWrapping.Wrap)); s.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(4))); return s; }
    private static SolidColorBrush Brush(string hex) => (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
    public void Reload()
    {
        var items = _store.GetNotifications(_only.IsChecked == true);
        _grid.ItemsSource = items;
        int critical = items.Count(n => n.Active && n.Severity == Severity.Critical);
        int warnings = items.Count(n => n.Active && n.Severity == Severity.Warning);
        int unread = items.Count(n => n.Active && n.AckedAt is null);
        _summary.Text = $"⛔ أعطال حرجة: {critical}     ⚠ تحذيرات: {warnings}     🔔 غير مُقَرّة: {unread}";
        _summary.Foreground = Ui.F(critical > 0 ? Brush("#C62828") : warnings > 0 ? Brush("#A15C00") : Brush("#26734D"));
        Changed?.Invoke();
    }
}
