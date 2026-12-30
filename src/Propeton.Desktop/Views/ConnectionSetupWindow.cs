using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Propeton.Desktop.ViewModels;
using Propeton.Domain;
using Propeton.Infrastructure.Database;
using Propeton.Infrastructure.Plc;

namespace Propeton.Desktop.Views;

/// <summary>
/// Connection screen. Everything except the COM port is FIXED (19200 / Even / 7 / 2 / unit 0 / control mode) and is rewritten to these values on every connect.
/// The person only picks the port (or presses auto-detect) and presses "اتصال"; on success the production screen opens.
/// </summary>
public sealed class ConnectionSetupWindow : Window
{
    private readonly SettingsService _s; private readonly MonitorViewModel? _monitor;
    private readonly ComboBox _port = new() { IsEditable = true, FontSize = 22, MinWidth = 170, Padding = new Thickness(8, 6, 8, 6), Foreground = Ui.F(Brushes.Black), Background = Ui.Bg(Brushes.White), FlowDirection = FlowDirection.LeftToRight };
    private readonly TextBlock _icon = new() { FontSize = 54, Text = "○", Foreground = Ui.F(Brushes.Gray), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 0, 0) };
    private readonly TextBlock _status = new() { FontSize = 22, FontWeight = FontWeights.Bold, TextWrapping = TextWrapping.Wrap }, _detail = new() { FontSize = 13, TextWrapping = TextWrapping.Wrap, Foreground = Ui.F(Brushes.DimGray), Margin = new Thickness(0, 4, 0, 0) };
    private readonly TextBlock _scanLog = new() { FontSize = 14, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
    private readonly CheckBox _ask = new() { Content = "إظهار هذه الشاشة عند كل تشغيل", Margin = new Thickness(0, 12, 0, 0) };
    private readonly ProgressBar _bar = new() { IsIndeterminate = true, Height = 6, Margin = new Thickness(0, 10, 0, 0), Visibility = Visibility.Collapsed };
    private Button _connect = null!, _scan = null!, _refresh = null!;
    private bool _busy, _closed;

    public ConnectionSetupWindow(SettingsService s, MonitorViewModel? monitor = null)
    {
        _s = s; _monitor = monitor; Title = "الاتصال بالـPLC"; Width = 700; SizeToContent = SizeToContent.Height; MaxHeight = 760; WindowStartupLocation = WindowStartupLocation.CenterScreen; FlowDirection = FlowDirection.RightToLeft;
        Background = (Brush)Application.Current.FindResource("PageBg"); ResizeMode = ResizeMode.NoResize;
        var p = new StackPanel { Margin = new Thickness(24) };
        p.Children.Add(new TextBlock { Text = "الاتصال بالـPLC", FontSize = 28, FontWeight = FontWeights.Bold });
        p.Children.Add(Card(new TextBlock { Text = "إعدادات ثابتة: 19200 · Even · 7 بت · 2 توقف · وحدة 0 · وضع تحكم. لا تحتاج لتغيير شيء سوى رقم المنفذ.", TextWrapping = TextWrapping.Wrap, FontSize = 14 }, "#E6EEF7", 10));

        // PLC status card
        var st = new DockPanel(); DockPanel.SetDock(_icon, Dock.Right); st.Children.Add(_icon);
        var sp = new StackPanel { Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center }; sp.Children.Add(new TextBlock { Text = "حالة الـPLC", FontSize = 13, Foreground = Ui.F(Brushes.DimGray) }); sp.Children.Add(_status); sp.Children.Add(_detail); st.Children.Add(sp);
        p.Children.Add(Card(st, "#FFFFFF", 12));

        // port row
        p.Children.Add(new TextBlock { Text = "منفذ COM", FontWeight = FontWeights.SemiBold, FontSize = 15, Margin = new Thickness(0, 16, 0, 4) });
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(_port);
        _refresh = Btn("↻", RefreshPorts, "#244257"); _refresh.ToolTip = "تحديث قائمة المنافذ"; _refresh.Margin = new Thickness(8, 0, 0, 0);
        _scan = Btn("🔍 بحث تلقائي عن منفذ الـPLC", () => _ = ScanAsync(), "#1E5B9B"); _scan.Margin = new Thickness(8, 0, 0, 0);
        row.Children.Add(_refresh); row.Children.Add(_scan); p.Children.Add(row);
        p.Children.Add(_scanLog); p.Children.Add(_bar);

        var bottom = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 18, 0, 0) };
        _connect = Btn("🔌 اتصال", () => _ = ConnectAsync(), "#106B64"); _connect.FontSize = 20; _connect.Padding = new Thickness(36, 10, 36, 10);
        var skip = Btn("متابعة بدون اتصال", () => { if (Persist(false)) DialogResult = false; }, "#6B7785");
        bottom.Children.Add(_connect); bottom.Children.Add(skip); p.Children.Add(bottom);
        _ask.IsChecked = s.GetBool("startup.show_connection_screen"); p.Children.Add(_ask);
        Content = p;

        RefreshPorts(); ShowInitialStatus();
        Closed += (_, _) => _closed = true;
        Loaded += (_, _) => { if (_port.Text.Length == 0 && PortScanner.ListPorts().Count > 0) _ = ScanAsync(); };
    }

    private static Border Card(UIElement child, string bg, double pad) => new() { Background = Ui.Bg((Brush)new BrushConverter().ConvertFromString(bg)!), CornerRadius = new CornerRadius(8), Padding = new Thickness(pad), Margin = new Thickness(0, 10, 0, 0), Child = child, BorderBrush = (Brush)Application.Current.FindResource("PanelBorder"), BorderThickness = new Thickness(1) };
    private Button Btn(string t, Action a, string bg) { var b = new Button { Content = t, Margin = new Thickness(0, 0, 8, 0), Focusable = false }; b.Background = Ui.Bg((Brush)new BrushConverter().ConvertFromString(bg)!); b.Foreground = Ui.F(Brushes.White); b.Click += (_, _) => a(); return b; }

    private void SetStatus(string icon, Brush color, string text, string detail) { _icon.Text = icon; _icon.Foreground = Ui.F(color); _status.Text = text; _status.Foreground = Ui.F(color); _detail.Text = detail; }
    private static readonly Brush Green = new SolidColorBrush(Color.FromRgb(0x1E, 0x9E, 0x4F)), Red = new SolidColorBrush(Color.FromRgb(0xC6, 0x28, 0x28)), Amber = new SolidColorBrush(Color.FromRgb(0xB2, 0x6A, 0x00));
    private void ShowInitialStatus()
    {
        if (_monitor?.Phase == LinkPhase.Connected) SetStatus("●", Green, "متصل", _monitor.ConnectionText);
        else SetStatus("○", Brushes.Gray, "غير متصل", "اختر المنفذ (أو اضغط بحث تلقائي) ثم اضغط «اتصال».");
    }
    private void RefreshPorts()
    {
        var keep = _port.Text; var ports = PortScanner.ListPorts(); _port.ItemsSource = ports;
        _port.Text = keep.Length > 0 ? keep : _s.Get("plc.com_port").Trim();
        if (_port.Text.Length == 0 || (ports.Count > 0 && !ports.Contains(_port.Text, StringComparer.OrdinalIgnoreCase))) { if (ports.Count == 1) _port.Text = ports[0]; }
        _scanLog.Text = ports.Count == 0 ? "⚠ لا توجد منافذ COM على هذا الجهاز — وصّل محوّل USB-Serial ثم اضغط ↻." : "المنافذ الموجودة: " + string.Join("  ", ports);
        _scanLog.Foreground = Ui.F(ports.Count == 0 ? Amber : Brushes.DimGray);
    }
    private void SetBusy(bool b) { _busy = b; _connect.IsEnabled = _scan.IsEnabled = _refresh.IsEnabled = !b; _bar.Visibility = b ? Visibility.Visible : Visibility.Collapsed; }

    private async Task ScanAsync()
    {
        if (_busy) return; SetBusy(true);
        try
        {
            _monitor?.Disconnect(keepRun: true); SetStatus("⌛", Brushes.Gray, "جارٍ البحث عن الـPLC …", "يُفحص كل منفذ بقراءة D576 فقط (لا كتابة).");
            if (_monitor is not null && !await _monitor.ClosedAsync()) { SetStatus("✘", Red, "المنفذ لم يتحرر بعد", "انتظر لحظات ثم أعد البحث."); return; }
            var lines = new List<string>(); var progress = new Progress<PortProbeResult>(r =>
            {
                lines.Add($"{(r.Result == PortProbe.PlcAnswers ? "✔" : "✘")} {r.Port}: {r.Detail}"); _scanLog.Text = string.Join("\n", lines); _scanLog.Foreground = Ui.F(Brushes.Black);
            });
            var all = await PortScanner.ScanAsync(progress, 0);
            var found = all.Where(r => r.Result == PortProbe.PlcAnswers).ToList();
            if (all.Count == 0) { SetStatus("✘", Red, "لا توجد منافذ COM", "وصّل محوّل USB-Serial ثم أعد المحاولة."); RefreshPorts(); }
            else if (found.Count == 1) { _port.Text = found[0].Port; SetStatus("✔", Green, $"وُجد الـPLC على {found[0].Port}", "اضغط «اتصال» للمتابعة إلى شاشة الإنتاج."); }
            else if (found.Count > 1) { _port.Text = found[0].Port; SetStatus("⚠", Amber, "أكثر من منفذ يردّ", "اختر المنفذ الصحيح يدوياً: " + string.Join(", ", found.Select(f => f.Port))); }
            else
            {
                var busy = all.Where(r => r.Result == PortProbe.Busy).Select(r => r.Port).ToList();
                SetStatus("✘", Red, "لم يُعثر على الـPLC على أي منفذ",
                    (busy.Count > 0 ? $"المنافذ المشغولة ببرنامج آخر: {string.Join(", ", busy)} — أغلق Probeton القديم/CX-Programmer ثم أعد البحث. " : "") + "تأكد أن الـPLC يعمل وأن الكابل موصول وأن منفذه مضبوط على Host Link.");
            }
        }
        finally { SetBusy(false); }
    }

    private bool Persist(bool strict)
    {
        var port = _port.Text.Trim().ToUpperInvariant();
        if (!System.Text.RegularExpressions.Regex.IsMatch(port, @"^COM[1-9][0-9]{0,2}$")) { if (!strict) return true; SetStatus("✘", Red, "اختر منفذ COM", "اكتب COM3 مثلاً أو اضغط «بحث تلقائي»."); return false; }
        var fixedValues = new (string Key, string Value)[] { ("plc.com_port", port), ("plc.baud", "19200"), ("plc.parity", "E"), ("plc.data_bits", "7"), ("plc.stop_bits", "2"), ("plc.unit_no", "0"), ("plc.mode", "Control") };
        foreach (var (k, v) in fixedValues) { var err = _s.Set(k, v); if (err != null) { SetStatus("✘", Red, "تعذر حفظ الإعداد", $"{k}: {err}"); return false; } }
        _s.Set("startup.show_connection_screen", _ask.IsChecked == true ? "true" : "false");
        return true;
    }

    private async Task ConnectAsync()
    {
        if (_busy || !Persist(true)) return;
        if (_monitor is null) { DialogResult = true; return; }
        SetBusy(true);
        try
        {
            SetStatus("⌛", Brushes.Gray, "جارٍ الاتصال …", $"{_port.Text.Trim().ToUpperInvariant()} — قراءة D576 للتحقق من أن الـPLC يردّ.");
            var r = await _monitor.ConnectAndVerifyAsync();
            if (r.Ok) { SetStatus("●", Green, "متصل بالـPLC", r.Detail); await Task.Delay(700); if (!_closed) DialogResult = true; }   // the person may have closed the window while we were connecting
            else SetStatus("✘", Red, "تعذر الاتصال بالـPLC", r.Detail + "\n\nجرّب «بحث تلقائي» للعثور على المنفذ الصحيح.");
        }
        finally { SetBusy(false); }
    }
}
