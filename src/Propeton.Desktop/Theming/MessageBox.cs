using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Propeton.Desktop;

/// <summary>
/// Themed replacement for System.Windows.MessageBox. It lives in the application namespace, so every existing <c>MessageBox.Show(...)</c> call in the program
/// resolves to this class (same signatures, same results) and the dialogs follow the selected theme instead of showing the system white box.
/// </summary>
public static class MessageBox
{
    public static MessageBoxResult Show(string text) => Show(null, text, "", MessageBoxButton.OK, MessageBoxImage.None);
    public static MessageBoxResult Show(string text, string caption) => Show(null, text, caption, MessageBoxButton.OK, MessageBoxImage.None);
    public static MessageBoxResult Show(string text, string caption, MessageBoxButton buttons) => Show(null, text, caption, buttons, MessageBoxImage.None);
    public static MessageBoxResult Show(string text, string caption, MessageBoxButton buttons, MessageBoxImage image) => Show(null, text, caption, buttons, image);
    public static MessageBoxResult Show(string text, string caption, MessageBoxButton buttons, MessageBoxImage image, MessageBoxResult defaultResult) => Show(null, text, caption, buttons, image, defaultResult);
    /// <summary>A question whose buttons say what they do (Yes, No, Cancel in that order); Esc and the default are the last, harmless one.</summary>
    public static MessageBoxResult Ask(string text, string caption, MessageBoxImage image, string yes, string no, string? cancel = null) =>
        Show(null, text, caption, cancel is null ? MessageBoxButton.YesNo : MessageBoxButton.YesNoCancel, image, cancel is null ? MessageBoxResult.No : MessageBoxResult.Cancel, new[] { yes, no, cancel ?? "" });
    public static MessageBoxResult Show(Window? owner, string text, string caption = "", MessageBoxButton buttons = MessageBoxButton.OK, MessageBoxImage image = MessageBoxImage.None, MessageBoxResult defaultResult = MessageBoxResult.None, string[]? labels = null)
    {
        var app = Application.Current;
        if (app is null) return MessageBoxResult.None;
        if (!app.Dispatcher.CheckAccess()) return app.Dispatcher.Invoke(() => Show(owner, text, caption, buttons, image, defaultResult, labels));
        var own = owner ?? app.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive && w.IsVisible) ?? (app.MainWindow is { IsVisible: true } m ? m : null);
        var dlg = new Dialog(text, caption, buttons, image, defaultResult, labels);
        if (own is not null && !ReferenceEquals(own, dlg)) { try { dlg.Owner = own; dlg.WindowStartupLocation = WindowStartupLocation.CenterOwner; } catch (InvalidOperationException) { } }
        dlg.ShowDialog();
        return dlg.Result;
    }

    private sealed class Dialog : Window
    {
        public MessageBoxResult Result { get; private set; }
        private readonly MessageBoxResult _escape;
        public Dialog(string text, string caption, MessageBoxButton buttons, MessageBoxImage image, MessageBoxResult def, string[]? labels)
        {
            Title = string.IsNullOrEmpty(caption) ? "Propeton" : caption; SizeToContent = SizeToContent.WidthAndHeight; ResizeMode = ResizeMode.NoResize; ShowInTaskbar = false;
            WindowStartupLocation = WindowStartupLocation.CenterScreen; FlowDirection = FlowDirection.RightToLeft; MinWidth = 380; MaxWidth = 640; FontFamily = new FontFamily("Segoe UI"); FontSize = 15;
            _escape = buttons switch { MessageBoxButton.YesNo => MessageBoxResult.No, MessageBoxButton.OK => MessageBoxResult.OK, _ => MessageBoxResult.Cancel };
            Result = _escape;
            var (glyph, tok) = image switch
            {
                MessageBoxImage.Error => ("×", "Danger"), MessageBoxImage.Warning => ("!", "Warn"), MessageBoxImage.Question => ("?", "AccentText"), MessageBoxImage.Information => ("i", "Info"), _ => ("", "AccentText"),
            };
            var root = new Grid { Margin = new Thickness(0) };
            root.RowDefinitions.Add(new RowDefinition()); root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var body = new DockPanel { Margin = new Thickness(26, 24, 26, 20), LastChildFill = true };
            if (glyph != "")
            {
                var badge = new Grid { Width = 44, Height = 44, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 0, 0, 0) };
                var circle = new Ellipse { Width = 44, Height = 44, StrokeThickness = 2.5 }; circle.SetResourceReference(Shape.StrokeProperty, tok); circle.SetResourceReference(Shape.FillProperty, "PanelAlt");
                var g = new TextBlock { Text = glyph, FontSize = 24, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, -3, 0, 0) }; g.SetResourceReference(TextBlock.ForegroundProperty, tok);
                badge.Children.Add(circle); badge.Children.Add(g); DockPanel.SetDock(badge, Dock.Left); body.Children.Add(badge);
            }
            body.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 420, Margin = new Thickness(glyph == "" ? 0 : 18, 2, 0, 0), Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = 520, LineHeight = 24 } });
            root.Children.Add(body);
            var bar = new Border { BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(18, 12, 18, 12) }; bar.SetResourceReference(Border.BackgroundProperty, "PanelAlt"); bar.SetResourceReference(Border.BorderBrushProperty, "PanelBorder");
            var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left };
            void Add(string label, MessageBoxResult r, bool primary)
            {
                if (labels is not null) label = labels[r == MessageBoxResult.Yes ? 0 : r == MessageBoxResult.No ? 1 : 2];
                var b = new Button { Content = label, MinWidth = 96, IsDefault = def == MessageBoxResult.None ? primary : r == def, Tag = r, IsCancel = r == _escape && !primary };
                if (!primary) b.Style = (Style)Application.Current.Resources["GhostButton"];
                b.Click += (_, _) => { Result = r; DialogResult = true; }; btns.Children.Add(b);
            }
            switch (buttons)
            {
                case MessageBoxButton.OK: Add(ThemeText.DialogOk, MessageBoxResult.OK, true); break;
                case MessageBoxButton.OKCancel: Add(ThemeText.DialogOk, MessageBoxResult.OK, true); Add(ThemeText.DialogCancel, MessageBoxResult.Cancel, false); break;
                case MessageBoxButton.YesNo: Add(ThemeText.DialogYes, MessageBoxResult.Yes, true); Add(ThemeText.DialogNo, MessageBoxResult.No, false); break;
                default: Add(ThemeText.DialogYes, MessageBoxResult.Yes, true); Add(ThemeText.DialogNo, MessageBoxResult.No, false); Add(ThemeText.DialogCancel, MessageBoxResult.Cancel, false); break;
            }
            bar.Child = btns; Grid.SetRow(bar, 1); root.Children.Add(bar); Content = root;
            Loaded += (_, _) => { var all = btns.Children.OfType<Button>().ToList(); var pick = all.FirstOrDefault(b => b.Tag is MessageBoxResult t && t == def) ?? all.FirstOrDefault(b => b.IsDefault) ?? all[0]; foreach (var b in all) b.IsDefault = ReferenceEquals(b, pick); pick.Focus(); };
            PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape && buttons != MessageBoxButton.YesNo) { Result = _escape; DialogResult = true; e.Handled = true; } };
        }
    }
}
