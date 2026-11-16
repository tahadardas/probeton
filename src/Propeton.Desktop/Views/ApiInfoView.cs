using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using QRCoder;
using Propeton.Desktop.Api;

namespace Propeton.Desktop.Views;

/// <summary>Shows whether the read-only status API is on, its addresses and token, and lets an admin renew the token.</summary>
public sealed class ApiInfoView : UserControl
{
    public const string MenuTitle = "الربط الخارجي (قراءة فقط)";
    private readonly ApiHost _host; private readonly Func<bool> _isAdmin; private readonly Action _openSettings;
    private readonly TextBlock _state = new() { FontSize = 17, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
    private readonly StackPanel _urls = new(); private readonly TextBox _token = new() { IsReadOnly = true, FlowDirection = FlowDirection.LeftToRight, FontFamily = new System.Windows.Media.FontFamily("Consolas"), Width = 520, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly Image _qr = new() { Width = 220, Height = 220, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 0, 0) }; private readonly TextBlock _qrNote = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 0) };
    private readonly TextBlock _msg = new() { Margin = new Thickness(0, 8, 0, 0), TextWrapping = TextWrapping.Wrap };

    public ApiInfoView(ApiHost host, Func<bool> isAdmin, Action openSettings)
    {
        _host = host; _isAdmin = isAdmin; _openSettings = openSettings; FlowDirection = FlowDirection.RightToLeft;
        var p = new StackPanel { Margin = new Thickness(18) };
        p.Children.Add(new TextBlock { Text = MenuTitle, FontSize = 26, FontWeight = FontWeights.Bold });
        var sub = new TextBlock { Text = "واجهة قراءة فقط لعرض حالة المعمل على الهاتف أو نظام آخر. لا تتصل بالـPLC ولا تقبل أي أمر كتابة (GET فقط)، وتحتاج مفتاحاً. تعمل بدون تشفير (HTTP) فاستخدمها على شبكة موثوقة فقط. معطّلة افتراضياً.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 12) };
        sub.SetResourceReference(TextBlock.ForegroundProperty, "FgMuted"); p.Children.Add(sub);
        p.Children.Add(_state); p.Children.Add(new TextBlock { Text = "عناوين الفتح (على هذا الجهاز أو من الهاتف إن كانت الشبكة المحلية مفعّلة):", Margin = new Thickness(0, 12, 0, 4) }); p.Children.Add(_urls);
        p.Children.Add(new TextBlock { Text = "المفتاح (يُلصق بعد ?key= في العنوان، أو في ترويسة Authorization: Bearer):", Margin = new Thickness(0, 12, 0, 4) }); p.Children.Add(_token);
        var bar = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        Button B(string t, Action a, bool ghost = false) { var b = new Button { Content = t, Padding = new Thickness(14, 6, 14, 6), Margin = new Thickness(0, 0, 8, 0) }; if (ghost) b.SetResourceReference(FrameworkElement.StyleProperty, "GhostButton"); b.Click += (_, _) => a(); bar.Children.Add(b); return b; }
        B("نسخ المفتاح", () => { Clipboard.SetText(_host.Token); Say("تم نسخ المفتاح.", true); });
        B("نسخ العنوان مع المفتاح", () => { var u = _host.Urls().FirstOrDefault(); if (u is null) { Say("الخدمة غير مفعّلة.", false); return; } Clipboard.SetText(u + "?key=" + _host.Token); Say("تم نسخ العنوان.", true); }, true);
        B("تجديد المفتاح", Renew, true); B("فتح الإعدادات", _openSettings, true);
        p.Children.Add(bar); p.Children.Add(_msg);
        p.Children.Add(new TextBlock { Text = "ربط تطبيق الأندرويد (مرة واحدة): افتح التطبيق وامسح هذا الرمز، فلا تكتب المفتاح.", FontSize = 15, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 16, 0, 0), TextWrapping = TextWrapping.Wrap });
        p.Children.Add(_qr); p.Children.Add(_qrNote);
        var list = new TextBlock { Text = "المسارات: /health (عام) — /m (صفحة الهاتف) — /api/v1/status — /api/v1/silos — /api/v1/notifications — /api/v1/maintenance/due — /api/v1/batches/today", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 14, 0, 0), FlowDirection = FlowDirection.LeftToRight };
        list.SetResourceReference(TextBlock.ForegroundProperty, "FgMuted"); p.Children.Add(list);
        Content = new ScrollViewer { Content = p, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }; host.StateChanged += () => Dispatcher.BeginInvoke(Reload); Reload();
    }

    private void Say(string t, bool ok) { _msg.Text = t; _msg.SetResourceReference(TextBlock.ForegroundProperty, ok ? "Ok" : "Danger"); }
    private void Renew()
    {
        if (!_isAdmin()) { Say("تجديد المفتاح للمدير فقط.", false); return; }
        if (MessageBox.Show("سيتوقف كل جهاز يستخدم المفتاح الحالي حتى تعطيه المفتاح الجديد. متابعة؟", "تجديد المفتاح", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        _host.RegenerateToken(); Say("تم إنشاء مفتاح جديد.", true);
    }

    public void Reload()
    {
        _token.Text = _host.Token; _urls.Children.Clear(); UpdateQr();
        if (_host.Running)
        {
            _state.Text = "الخدمة تعمل على المنفذ " + _host.Port + (_host.LanOpen ? " — مفتوحة للشبكة المحلية" : " — هذا الجهاز فقط"); _state.SetResourceReference(TextBlock.ForegroundProperty, _host.LanOpen ? "Warn" : "Ok");
            foreach (var u in _host.Urls()) _urls.Children.Add(new TextBox { Text = u, IsReadOnly = true, FlowDirection = FlowDirection.LeftToRight, Width = 520, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 4) });
        }
        else { _state.Text = _host.LastError.Length > 0 ? "تعذّر التشغيل: " + _host.LastError : "الخدمة متوقفة (فعّلها من الإعدادات › الربط الخارجي)"; _state.SetResourceReference(TextBlock.ForegroundProperty, _host.LastError.Length > 0 ? "Danger" : "FgMuted"); }
    }

    private void UpdateQr()
    {
        // The pairing code carries the LAN address(es) and the key. Anyone who photographs it can read the plant state, so it is shown only on this screen.
        var lan = _host.Urls().Where(u => !u.Contains("127.0.0.1", StringComparison.Ordinal)).Select(u => u[..^2]).ToList();
        if (!_host.Running || lan.Count == 0)
        {
            _qr.Source = null; _qrNote.Text = _host.Running ? "الشبكة المحلية مغلقة: فعّل «السماح من الشبكة المحلية» في الإعدادات › الربط الخارجي ليظهر رمز الربط." : "فعّل الخدمة والشبكة المحلية من الإعدادات › الربط الخارجي ليظهر رمز الربط.";
            _qrNote.SetResourceReference(TextBlock.ForegroundProperty, "FgMuted"); return;
        }
        var payload = "propeton://pair?u=" + Uri.EscapeDataString(string.Join(",", lan)) + "&k=" + _host.Token;
        using var gen = new QRCodeGenerator(); using var data = gen.CreateQrCode(payload, QRCodeGenerator.ECCLevel.M); var png = new PngByteQRCode(data).GetGraphic(10);
        var bmp = new BitmapImage(); bmp.BeginInit(); bmp.CacheOption = BitmapCacheOption.OnLoad; bmp.StreamSource = new MemoryStream(png); bmp.EndInit(); bmp.Freeze(); _qr.Source = bmp;
        RenderOptions.SetBitmapScalingMode(_qr, BitmapScalingMode.NearestNeighbor);
        _qrNote.Text = "الهاتف والحاسوب على نفس الشبكة. عند تجديد المفتاح يلزم مسح الرمز من جديد. لا تصوّر هذا الرمز ولا ترسله."; _qrNote.SetResourceReference(TextBlock.ForegroundProperty, "Warn");
    }
}
