using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Propeton.Infrastructure.Security;

namespace Propeton.Desktop.Views;

/// <summary>Sign-in window. firstRun = no users exist yet: the person creates the first administrator (no default accounts exist).</summary>
public sealed class LoginWindow : Window
{
    public AppUser? User { get; private set; }
    private readonly UserService _svc; private readonly bool _first;
    private readonly TextBox _user = new() { FontSize = 18, Padding = new Thickness(6), FlowDirection = FlowDirection.LeftToRight };
    private readonly TextBox _display = new() { FontSize = 18, Padding = new Thickness(6) };
    private readonly PasswordBox _pw = new() { FontSize = 18, Padding = new Thickness(6) }, _pw2 = new() { FontSize = 18, Padding = new Thickness(6) };
    private readonly TextBlock _msg = new() { Foreground = Ui.F(Brushes.OrangeRed), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0), FontSize = 14 };

    public LoginWindow(UserService svc, bool firstRun, string? prefillUser = null, string? note = null)
    {
        _svc = svc; _first = firstRun; FlowDirection = FlowDirection.RightToLeft;
        Title = firstRun ? "إنشاء مدير النظام" : "تسجيل الدخول"; Width = 460; SizeToContent = SizeToContent.Height; WindowStartupLocation = WindowStartupLocation.CenterScreen; ResizeMode = ResizeMode.NoResize; Topmost = false;
        var p = new StackPanel { Margin = new Thickness(26) };
        p.Children.Add(new TextBlock { Text = firstRun ? "أول تشغيل: أنشئ حساب المدير" : "Propeton Next", FontSize = 24, FontWeight = FontWeights.Bold });
        p.Children.Add(new TextBlock
        {
            Text = note ?? (firstRun ? "لا توجد حسابات بعد، ولا توجد كلمة مرور افتراضية. هذا الحساب يملك كل الصلاحيات ويُنشئ باقي المستخدمين. احتفظ بكلمة المرور — استعادتها تتطلب وصولاً إلى الجهاز." : "أدخل اسم الدخول وكلمة المرور."),
            TextWrapping = TextWrapping.Wrap, Foreground = Ui.F(Brushes.Gray), Margin = new Thickness(0, 6, 0, 12)
        });
        void Row(string l, Control c) { p.Children.Add(new TextBlock { Text = l, Margin = new Thickness(0, 8, 0, 3) }); p.Children.Add(c); }
        Row("اسم الدخول", _user);
        if (firstRun) Row("الاسم الظاهر (اختياري)", _display);
        Row("كلمة المرور", _pw);
        if (firstRun) Row("تأكيد كلمة المرور", _pw2);
        p.Children.Add(_msg);
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 16, 0, 0) };
        var ok = new Button { Content = firstRun ? "إنشاء ودخول" : "دخول", IsDefault = true, Padding = new Thickness(26, 8, 26, 8), Margin = new Thickness(0, 0, 10, 0), FontSize = 16 };
        ok.Click += (_, _) => Submit();
        var exit = new Button { Content = "خروج من البرنامج", Padding = new Thickness(16, 8, 16, 8), IsCancel = true, FontSize = 14 };
        exit.Click += (_, _) => { DialogResult = false; };
        row.Children.Add(ok); row.Children.Add(exit); p.Children.Add(row);
        p.Children.Add(new TextBlock { Text = "Machine ID: " + Propeton.Infrastructure.Security.MachineId.Get(), FontSize = 11, Foreground = Ui.F(Brushes.Gray), FlowDirection = FlowDirection.LeftToRight, Margin = new Thickness(0, 12, 0, 0) });
        Content = p;
        if (prefillUser is { Length: > 0 }) { _user.Text = prefillUser; Loaded += (_, _) => _pw.Focus(); } else Loaded += (_, _) => _user.Focus();
    }

    private void Submit()
    {
        _msg.Text = "";
        if (_first)
        {
            if (_pw.Password != _pw2.Password) { _msg.Text = "كلمتا المرور غير متطابقتين"; return; }
            var err = _svc.Create(_user.Text, _display.Text, _pw.Password, true, true, Array.Empty<string>(), _user.Text.Trim());
            if (err is not null) { _msg.Text = err; return; }
        }
        var (u, e) = _svc.Authenticate(_user.Text, _pw.Password);
        if (u is null) { _msg.Text = e ?? "فشل الدخول"; _pw.Clear(); _pw.Focus(); return; }
        User = u; DialogResult = true;
    }
}

/// <summary>Small modal that asks for a (new) password twice.</summary>
public sealed class PasswordPromptWindow : Window
{
    public string Password => _a.Password; public string Old => _old.Password;
    private readonly PasswordBox _old = new() { FontSize = 16, Padding = new Thickness(5) };
    private readonly PasswordBox _a = new() { FontSize = 16, Padding = new Thickness(5) }, _b = new() { FontSize = 16, Padding = new Thickness(5) };
    private readonly TextBlock _msg = new() { Foreground = Ui.F(Brushes.OrangeRed), Margin = new Thickness(0, 8, 0, 0), TextWrapping = TextWrapping.Wrap };
    public PasswordPromptWindow(string title, bool askOld = false)
    {
        Title = title; Width = 400; SizeToContent = SizeToContent.Height; WindowStartupLocation = WindowStartupLocation.CenterOwner; FlowDirection = FlowDirection.RightToLeft; ResizeMode = ResizeMode.NoResize;
        var p = new StackPanel { Margin = new Thickness(20) };
        p.Children.Add(new TextBlock { Text = title, FontSize = 18, FontWeight = FontWeights.Bold });
        if (askOld) { p.Children.Add(new TextBlock { Text = "كلمة المرور الحالية", Margin = new Thickness(0, 10, 0, 3) }); p.Children.Add(_old); }
        p.Children.Add(new TextBlock { Text = "كلمة المرور الجديدة", Margin = new Thickness(0, 10, 0, 3) }); p.Children.Add(_a);
        p.Children.Add(new TextBlock { Text = "تأكيدها", Margin = new Thickness(0, 8, 0, 3) }); p.Children.Add(_b); p.Children.Add(_msg);
        var ok = new Button { Content = "حفظ", IsDefault = true, Padding = new Thickness(20, 6, 20, 6), Margin = new Thickness(0, 12, 8, 0) };
        ok.Click += (_, _) =>
        {
            if (_a.Password != _b.Password) { _msg.Text = "غير متطابقتين"; return; }
            if (UserService.ValidatePassword(_a.Password) is { } e) { _msg.Text = e; return; }
            DialogResult = true;
        };
        var cancel = new Button { Content = "إلغاء", IsCancel = true, Padding = new Thickness(20, 6, 20, 6), Margin = new Thickness(0, 12, 0, 0) };
        var r = new StackPanel { Orientation = Orientation.Horizontal }; r.Children.Add(ok); r.Children.Add(cancel); p.Children.Add(r);
        Content = p;
    }
}
