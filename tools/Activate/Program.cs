using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Propeton.Infrastructure.Security;

// Developer tool (NEVER shipped to a customer). Type the device code shown by Propeton Next, choose how long the activation lasts, get the activation code.
// The signing key is NOT inside this program: it is read from license_private.key (beside Activate.exe, in a "secrets" folder above it, or a file you pick).
namespace Activate;

public static class Program
{
    [STAThread]
    public static void Main()
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
        app.Run(new MainWindow());
    }
}

public sealed class MainWindow : Window
{
    private static readonly string StateDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PropetonActivate");
    private static readonly string KeyPathFile = Path.Combine(StateDir, "keypath.txt"), LogFile = Path.Combine(StateDir, "issued.csv");

    private string? _key;      // private key text (kept in memory only)
    private readonly TextBox _machine = Box(22, true), _note = Box(15, false), _custom = Box(18, true), _out = Box(14, true);
    private readonly ComboBox _unit = new() { FontSize = 16, MinWidth = 90, Margin = new Thickness(8, 0, 0, 0) };
    private readonly RadioButton _rYear = Radio("سنة", true), _rHalf = Radio("6 أشهر"), _rTwo = Radio("يومان"), _rCustom = Radio("مدة أخرى:");
    private readonly TextBlock _keyState = new() { TextWrapping = TextWrapping.Wrap, FontSize = 13, Margin = new Thickness(0, 0, 0, 10) };
    private readonly TextBlock _msg = new() { TextWrapping = TextWrapping.Wrap, FontSize = 15, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 10, 0, 0) };
    private readonly Button _copy = new() { Content = "نسخ رمز التفعيل", FontSize = 16, Padding = new Thickness(18, 8, 18, 8), IsEnabled = false, Margin = new Thickness(0, 8, 0, 0) };

    private static TextBox Box(double size, bool ltr) => new() { FontSize = size, Padding = new Thickness(8, 6, 8, 6), FlowDirection = ltr ? FlowDirection.LeftToRight : FlowDirection.RightToLeft, FontFamily = ltr ? new FontFamily("Consolas") : new FontFamily("Segoe UI") };
    private static RadioButton Radio(string text, bool on = false) => new() { Content = text, IsChecked = on, FontSize = 17, Margin = new Thickness(0, 0, 22, 0), VerticalContentAlignment = VerticalAlignment.Center, GroupName = "dur" };
    private static TextBlock Label(string t) => new() { Text = t, FontSize = 14, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 12, 0, 4) };

    public MainWindow()
    {
        Title = "Activate — إصدار رموز تفعيل Propeton Next"; Width = 640; SizeToContent = SizeToContent.Height; ResizeMode = ResizeMode.CanMinimize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen; FlowDirection = FlowDirection.RightToLeft; FontFamily = new FontFamily("Segoe UI");
        var p = new StackPanel { Margin = new Thickness(24) };
        p.Children.Add(new TextBlock { Text = "Activate", FontSize = 28, FontWeight = FontWeights.Bold });
        p.Children.Add(new TextBlock { Text = "أدخل رمز الجهاز الظاهر في نافذة تفعيل البرنامج، اختر المدة، ثم أصدر رمز التفعيل.", Foreground = Brushes.Gray, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 10) });
        var pick = new Button { Content = "اختيار ملف المفتاح…", Padding = new Thickness(12, 4, 12, 4), HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, 0, 4) };
        pick.Click += (_, _) => PickKey();
        p.Children.Add(_keyState); p.Children.Add(pick);

        p.Children.Add(Label("رمز الجهاز"));
        _machine.TextAlignment = TextAlignment.Center; _machine.CharacterCasing = CharacterCasing.Upper; _machine.MaxLength = 40;
        var paste = new Button { Content = "لصق", Padding = new Thickness(14, 6, 14, 6), Margin = new Thickness(8, 0, 0, 0) };
        paste.Click += (_, _) => { try { if (Clipboard.ContainsText()) _machine.Text = Clipboard.GetText().Trim(); } catch { } };
        var mrow = new DockPanel(); DockPanel.SetDock(paste, Dock.Left); mrow.Children.Add(paste); mrow.Children.Add(_machine); p.Children.Add(mrow);

        p.Children.Add(Label("مدة التفعيل"));
        var d1 = new StackPanel { Orientation = Orientation.Horizontal }; d1.Children.Add(_rYear); d1.Children.Add(_rHalf); d1.Children.Add(_rTwo); p.Children.Add(d1);
        _custom.Width = 90; _custom.Text = "30"; _custom.TextAlignment = TextAlignment.Center;
        foreach (var u in new[] { "يوم", "شهر", "سنة" }) _unit.Items.Add(u); _unit.SelectedIndex = 0;
        _custom.GotKeyboardFocus += (_, _) => _rCustom.IsChecked = true; _unit.DropDownOpened += (_, _) => _rCustom.IsChecked = true;
        var d2 = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) }; d2.Children.Add(_rCustom); d2.Children.Add(_custom); d2.Children.Add(_unit); p.Children.Add(d2);

        p.Children.Add(Label("ملاحظة / اسم العميل (اختياري — تُحفظ في سجلك فقط)"));
        p.Children.Add(_note);

        var go = new Button { Content = "إصدار رمز التفعيل", IsDefault = true, FontSize = 19, FontWeight = FontWeights.Bold, Padding = new Thickness(20, 11, 20, 11), Margin = new Thickness(0, 18, 0, 0), Background = new SolidColorBrush(Color.FromRgb(0x1E, 0x8F, 0x5A)), Foreground = Brushes.White };
        go.Click += (_, _) => Issue();
        p.Children.Add(go);

        p.Children.Add(Label("رمز التفعيل"));
        _out.IsReadOnly = true; _out.TextWrapping = TextWrapping.Wrap; _out.MinHeight = 96; _out.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        p.Children.Add(_out);
        _copy.Click += (_, _) => { try { Clipboard.SetText(_out.Text); Say("نُسخ رمز التفعيل إلى الحافظة.", true); } catch { Say("تعذر النسخ؛ حدّد النص وانسخه يدوياً.", false); } };
        p.Children.Add(_copy); p.Children.Add(_msg);
        Content = p;
        LoadKey(FindKey());
        Loaded += (_, _) => _machine.Focus();
    }

    private void Say(string text, bool ok) { _msg.Text = text; _msg.Foreground = ok ? Brushes.SeaGreen : Brushes.OrangeRed; }

    private static string? FindKey()
    {
        try { if (File.Exists(KeyPathFile)) { var saved = File.ReadAllText(KeyPathFile).Trim(); if (File.Exists(saved)) return saved; } } catch (IOException) { }
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (int i = 0; i < 6 && dir is not null; i++, dir = dir.Parent)
        {
            foreach (var c in new[] { Path.Combine(dir.FullName, "license_private.key"), Path.Combine(dir.FullName, "secrets", "license_private.key") }) if (File.Exists(c)) return c;
        }
        return null;
    }

    /// <summary>Loads the key and proves it is the one the shipped program trusts (a test code must verify against the compiled-in public key).</summary>
    private void LoadKey(string? path)
    {
        _key = null;
        if (path is null) { _keyState.Text = "⚠ لم يُعثر على ملف المفتاح license_private.key. ضعه بجانب Activate.exe أو اختره بالزر."; _keyState.Foreground = Brushes.OrangeRed; return; }
        try
        {
            var k = File.ReadAllText(path).Trim();
            var probe = LicenseToken.Issue(k, "TEST-TEST-TEST-TEST", TimeSpan.FromDays(1), DateTimeOffset.UtcNow);
            if (LicenseToken.Verify(probe, "TEST-TEST-TEST-TEST").State != LicenseState.Active) throw new InvalidOperationException("mismatch");
            _key = k; _keyState.Text = "✔ المفتاح جاهز: " + path; _keyState.Foreground = Brushes.SeaGreen;
            try { Directory.CreateDirectory(StateDir); File.WriteAllText(KeyPathFile, path); } catch (IOException) { }
        }
        catch (Exception)
        {
            _keyState.Text = "⚠ هذا الملف ليس مفتاح الترخيص الصحيح لهذا الإصدار من البرنامج: " + path; _keyState.Foreground = Brushes.OrangeRed;
        }
    }

    private void PickKey()
    {
        var d = new Microsoft.Win32.OpenFileDialog { Title = "ملف مفتاح الترخيص", Filter = "license_private.key|*.key|كل الملفات|*.*" };
        if (d.ShowDialog(this) == true) LoadKey(d.FileName);
    }

    /// <summary>End of the activation period counted from now, or null + reason.</summary>
    private (DateTimeOffset? Until, string? Error) Until(DateTimeOffset now)
    {
        if (_rYear.IsChecked == true) return (now.AddYears(1), null);
        if (_rHalf.IsChecked == true) return (now.AddMonths(6), null);
        if (_rTwo.IsChecked == true) return (now.AddDays(2), null);
        if (!int.TryParse(_custom.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) || n <= 0) return (null, "أدخل عدداً صحيحاً موجباً للمدة.");
        if (n > 2000) return (null, "المدة كبيرة جداً.");
        var until = _unit.SelectedIndex switch { 1 => now.AddMonths(n), 2 => now.AddYears(n), _ => now.AddDays(n) };
        if (until - now > LicenseToken.MaxValidity - TimeSpan.FromDays(1)) return (null, $"أقصى مدة يقبلها البرنامج {LicenseToken.MaxValidity.TotalDays:0} يوماً (نحو 5 سنوات ونصف).");
        return (until, null);
    }

    private void Issue()
    {
        _out.Text = ""; _copy.IsEnabled = false;
        if (_key is null) { Say("لا يوجد مفتاح صالح. اختر ملف license_private.key أولاً.", false); return; }
        var id = MachineId.Normalize(_machine.Text);
        if (id.Length != 16 || !id.All(Uri.IsHexDigit)) { Say("رمز الجهاز غير صحيح. يجب أن يكون 16 خانة بالشكل XXXX-XXXX-XXXX-XXXX كما يظهر في نافذة التفعيل.", false); return; }
        var now = DateTimeOffset.UtcNow; var (until, err) = Until(now);
        if (until is null) { Say(err!, false); return; }
        string code;
        try { code = LicenseToken.Issue(_key, id, until.Value - now, now); }
        catch (Exception ex) { Say("تعذر الإصدار: " + ex.Message, false); return; }
        if (LicenseToken.Verify(code, id).State != LicenseState.Active) { Say("فشل التحقق من الرمز الناتج؛ لم يُصدر شيء.", false); return; }
        _out.Text = code; _copy.IsEnabled = true;
        string pretty = $"{id[..4]}-{id[4..8]}-{id[8..12]}-{id[12..]}";
        var local = until.Value.ToLocalTime();
        Say($"صدر الرمز للجهاز {pretty} — ينتهي في {local:yyyy-MM-dd HH:mm} (بعد {Math.Ceiling((until.Value - now).TotalDays):0} يوماً).", true);
        try
        {
            Directory.CreateDirectory(StateDir);
            if (!File.Exists(LogFile)) File.WriteAllText(LogFile, "issued_local,machine,expires_local,note\r\n", new UTF8Encoding(true));
            File.AppendAllText(LogFile, $"{DateTime.Now:yyyy-MM-dd HH:mm},{pretty},{local:yyyy-MM-dd HH:mm},\"{_note.Text.Trim().Replace("\"", "'")}\"\r\n", new UTF8Encoding(false));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* the log is a convenience */ }
    }
}
