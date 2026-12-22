using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace Propeton.Desktop.Views;

/// <summary>Shown when cement stops coming down (or on demand): the operator picks the silo that continues the weighing.</summary>
public sealed class SiloSwitchWindow : Window
{
    private readonly TextBlock _head = new() { FontSize = 26, FontWeight = FontWeights.Bold, TextWrapping = TextWrapping.Wrap, Foreground = Brushes.Firebrick };
    private readonly TextBlock _status = new() { FontSize = 18, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 0) };
    private readonly Button[] _buttons = new Button[4];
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
        var row = new UniformGrid { Rows = 1 };
        for (int i = 0; i < 4; i++)
        {
            int silo = i + 1;
            var b = new Button { Content = "سايلو " + silo, FontSize = 24, Height = 90, Margin = new Thickness(5) };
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
        for (int i = 0; i < 4; i++) { _buttons[i].IsEnabled = i + 1 != current; _buttons[i].Content = "سايلو " + (i + 1) + (i + 1 == current ? " (الحالي)" : ""); }
        if (!IsVisible) Show(); else Activate();
    }

    private async Task PickAsync(int silo)
    {
        foreach (var b in _buttons) b.IsEnabled = false;
        _status.Foreground = Brushes.Gray; _status.Text = "جارٍ التحويل…";
        var (ok, message) = await _switch(silo);
        if (ok) Show(message, silo); else Show(_head.Text, _current);
        _status.Text = message; _status.Foreground = ok ? Brushes.SeaGreen : Brushes.Firebrick;
    }
}
