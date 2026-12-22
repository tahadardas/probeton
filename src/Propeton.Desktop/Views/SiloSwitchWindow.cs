using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Propeton.Desktop.Views;

/// <summary>Shown when cement stops coming down (or on demand): the operator picks the silo that continues the weighing.</summary>
public sealed class SiloSwitchWindow : Window
{
    private readonly TextBlock _head = new() { FontSize = 26, FontWeight = FontWeights.Bold, TextWrapping = TextWrapping.Wrap, Foreground = Brushes.Firebrick };
    private readonly TextBlock _status = new() { FontSize = 18, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 0) };
    private readonly Button[] _buttons = new Button[4];
    private readonly SiloShape[] _silos = new SiloShape[4];
    private readonly Func<int, Task<(bool Ok, string Message)>> _switch;
    private int _current;

    public SiloSwitchWindow(Func<int, Task<(bool Ok, string Message)>> switchTo)
    {
        _switch = switchTo;
        Title = "تحويل سيلو الإسمنت"; FlowDirection = FlowDirection.RightToLeft; Width = 760; SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterScreen; Topmost = true; ResizeMode = ResizeMode.NoResize;
        SetResourceReference(BackgroundProperty, "PanelBg"); SetResourceReference(ForegroundProperty, "FgMain");
        var root = new StackPanel { Margin = new Thickness(22) };
        root.Children.Add(_head);
        root.Children.Add(new TextBlock { Text = "اختر السيلو الذي يتابع الوزن من حيث توقف:", FontSize = 18, Margin = new Thickness(0, 10, 0, 8) });
        // Same shapes and order (S1 on the left) as the silos on the plant drawing.
        var row = new StackPanel { Orientation = Orientation.Horizontal, FlowDirection = FlowDirection.LeftToRight, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 0) };
        var bare = new ControlTemplate(typeof(Button)) { VisualTree = new FrameworkElementFactory(typeof(ContentPresenter)) };
        var style = new Style(typeof(Button)); style.Setters.Add(new Setter(TemplateProperty, bare));
        for (int i = 0; i < 4; i++)
        {
            int silo = i + 1;
            var shape = _silos[i] = new SiloShape(silo);
            var b = new Button { Content = shape.View, Style = style, Margin = new Thickness(16, 0, 16, 0), Cursor = System.Windows.Input.Cursors.Hand };
            System.Windows.Automation.AutomationProperties.SetName(b, "سايلو " + silo);
            b.MouseEnter += (_, _) => shape.Hover(true); b.MouseLeave += (_, _) => shape.Hover(false);
            b.GotKeyboardFocus += (_, _) => shape.Hover(true); b.LostKeyboardFocus += (_, _) => shape.Hover(false);
            b.Click += async (_, _) => await PickAsync(silo);
            _buttons[i] = b; row.Children.Add(b);
        }
        root.Children.Add(row); root.Children.Add(_status);
        var close = new Button { Content = "إغلاق", FontSize = 18, Padding = new Thickness(30, 8, 30, 8), Margin = new Thickness(0, 14, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
        close.Click += (_, _) => Close(); root.Children.Add(close);
        Content = root;
    }

    /// <summary><paramref name="current"/> = silo whose screw is running (0 = unknown); its button stays usable only to switch back later.</summary>
    public void Show(string headline, int current)
    {
        _current = current; _head.Text = headline; _status.Text = "";
        for (int i = 0; i < 4; i++) { _buttons[i].IsEnabled = i + 1 != current; _silos[i].Set(i + 1 == current); }
        if (!IsVisible) Show(); else Activate();
    }

    private async Task PickAsync(int silo)
    {
        foreach (var b in _buttons) b.IsEnabled = false;
        _status.Foreground = Brushes.Gray; _status.Text = "جارٍ التحويل…";
        var (ok, message) = await _switch(silo);
        if (!IsLoaded) { if (!ok) MessageBox.Show(message, "تحويل السيلو"); return; }   // closed while switching: a closed window cannot be shown again
        if (ok) Show(message, silo); else Show(_head.Text, _current);
        _status.Text = message; _status.Foreground = ok ? Brushes.SeaGreen : Brushes.Firebrick;
    }

    private sealed class SiloShape
    {
        private readonly System.Windows.Shapes.Path _body, _cone; private readonly TextBlock _state; private bool _current;
        public Canvas View { get; } = new() { Width = 120, Height = 232, Background = Brushes.Transparent };

        public SiloShape(int number)
        {
            _body = new System.Windows.Shapes.Path { Data = new RectangleGeometry(new Rect(2, 2, 116, 166), 18, 18) };
            _cone = new System.Windows.Shapes.Path { Data = Geometry.Parse("M 2,170 L 118,170 L 74,228 L 46,228 Z"), StrokeLineJoin = PenLineJoin.Round };
            View.Children.Add(_body); View.Children.Add(_cone);
            foreach (var y in new[] { 50.0, 128.0 })
            {
                var band = new Rectangle { Width = 113, Height = 11, Fill = Hex("#3C73B8") };
                Canvas.SetLeft(band, 3.5); Canvas.SetTop(band, y); View.Children.Add(band);
            }
            Text("S" + number, 9, 28, "#1F3A57");
            _state = Text("", 78, 18, "#65727D");
            Set(false);
        }

        public void Set(bool current)
        {
            _current = current;
            _body.Fill = _cone.Fill = current ? new LinearGradientBrush(Hex("#E8F2FB").Color, Hex("#9DBBD9").Color, 0) : Hex("#E3E8EC");
            _state.Text = current ? "الحالي" : "اختر"; _state.Foreground = Hex(current ? "#2F6DB5" : "#65727D");
            Hover(false);
        }

        public void Hover(bool on)
        {
            _body.Stroke = _cone.Stroke = Hex(on ? "#1E8F5A" : _current ? "#2F6DB5" : "#8FA3B3");
            _body.StrokeThickness = _cone.StrokeThickness = on ? 5 : 2.5;
            if (!_current) _body.Fill = _cone.Fill = Hex(on ? "#D8F5E2" : "#E3E8EC");
        }

        private TextBlock Text(string text, double top, double size, string color)
        {
            var t = new TextBlock { Text = text, Width = 120, FontSize = size, FontWeight = FontWeights.Bold, TextAlignment = TextAlignment.Center, Foreground = Hex(color), FlowDirection = FlowDirection.RightToLeft };
            Canvas.SetTop(t, top); View.Children.Add(t); return t;
        }
        private static SolidColorBrush Hex(string c) => new((Color)ColorConverter.ConvertFromString(c));
    }
}
