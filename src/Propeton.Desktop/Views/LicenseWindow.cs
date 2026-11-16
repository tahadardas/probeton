using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Propeton.Infrastructure.Security;

namespace Propeton.Desktop.Views;

/// <summary>
/// Shown at startup only when the program is not activated for this computer (first install, moved to another PC, or the activation period ended).
/// It shows this machine's code and takes the activation code the developer provides. No dates or "yearly" wording are shown.
/// </summary>
public sealed class LicenseWindow : Window
{
    private readonly LicenseGate _gate;
    private readonly TextBox _code = new() { FontSize = 15, Padding = new Thickness(8), MinHeight = 90, TextWrapping = TextWrapping.Wrap, AcceptsReturn = true, FlowDirection = FlowDirection.LeftToRight, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly TextBlock _msg = new() { Foreground = Ui.F(Brushes.OrangeRed), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0), FontSize = 14 };

    public LicenseWindow(LicenseGate gate, LicenseState reason)
    {
        _gate = gate; FlowDirection = FlowDirection.RightToLeft;
        Title = "تفعيل Propeton Next"; Width = 540; SizeToContent = SizeToContent.Height; WindowStartupLocation = WindowStartupLocation.CenterScreen; ResizeMode = ResizeMode.NoResize;
        Background = Ui.Tok("PageBg");
        var p = new StackPanel { Margin = new Thickness(28) };
        p.Children.Add(new TextBlock { Text = "Propeton Next", FontSize = 26, FontWeight = FontWeights.Bold });
        p.Children.Add(new TextBlock
        {
            Text = reason == LicenseState.WrongMachine
                ? "هذه النسخة مفعّلة لجهاز آخر ولا تعمل على هذا الكمبيوتر. للتفعيل على هذا الجهاز أرسل «رمز الجهاز» التالي إلى المزوّد لتحصل على رمز التفعيل."
                : "يلزم تفعيل البرنامج على هذا الجهاز. أرسل «رمز الجهاز» التالي إلى المزوّد لتحصل على رمز التفعيل.",
            TextWrapping = TextWrapping.Wrap, Foreground = Ui.F(Brushes.Gray), Margin = new Thickness(0, 8, 0, 14)
        });
        p.Children.Add(new TextBlock { Text = "رمز الجهاز", Margin = new Thickness(0, 0, 0, 3), FontWeight = FontWeights.SemiBold });
        var mid = new TextBox { Text = _gate.MachineId, IsReadOnly = true, FontSize = 22, FontWeight = FontWeights.Bold, FontFamily = new FontFamily("Consolas"), Padding = new Thickness(8), FlowDirection = FlowDirection.LeftToRight, TextAlignment = TextAlignment.Center };
        var copy = new Button { Content = "نسخ", Padding = new Thickness(14, 8, 14, 8), Margin = new Thickness(8, 0, 0, 0) };
        copy.Click += (_, _) => { try { Clipboard.SetText(_gate.MachineId); _msg.Foreground = Ui.F(Brushes.SeaGreen); _msg.Text = "نُسخ رمز الجهاز."; } catch { } };
        var midRow = new DockPanel(); DockPanel.SetDock(copy, Dock.Left); midRow.Children.Add(copy); midRow.Children.Add(mid); p.Children.Add(midRow);
        p.Children.Add(new TextBlock { Text = "رمز التفعيل", Margin = new Thickness(0, 14, 0, 3), FontWeight = FontWeights.SemiBold });
        p.Children.Add(_code);
        p.Children.Add(_msg);
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 18, 0, 0) };
        var ok = new Button { Content = "تفعيل", IsDefault = true, Padding = new Thickness(30, 9, 30, 9), Margin = new Thickness(0, 0, 10, 0), FontSize = 16, FontWeight = FontWeights.Bold };
        ok.Click += (_, _) => Submit();
        var exit = new Button { Content = "خروج", Padding = new Thickness(18, 9, 18, 9), IsCancel = true, FontSize = 14 };
        exit.Click += (_, _) => { DialogResult = false; };
        row.Children.Add(ok); row.Children.Add(exit); p.Children.Add(row);
        Content = p;
    }

    private void Submit()
    {
        var st = _gate.Activate(_code.Text, DateTimeOffset.UtcNow);
        if (st.Ok) { DialogResult = true; return; }
        _msg.Foreground = Ui.F(Brushes.OrangeRed);
        _msg.Text = st.State switch
        {
            LicenseState.WrongMachine => "رمز التفعيل مخصّص لجهاز آخر.",
            LicenseState.Expired => "انتهت صلاحية رمز التفعيل. اطلب رمزاً جديداً.",
            _ => "رمز التفعيل غير صالح. تأكد من نسخه كاملاً."
        };
    }
}
