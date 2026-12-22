using System.Globalization;
using System.IO;
using System.Media;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Propeton.Desktop.ViewModels;
using Propeton.Infrastructure.Plc;

namespace Propeton.Desktop.Views;

/// <summary>Two-tone alarm generated in memory (looping). Stops when silenced or disposed.</summary>
public sealed class Siren : IDisposable
{
    private SoundPlayer? _p; private MemoryStream? _ms;
    public bool Playing { get; private set; }
    public void Start()
    {
        if (Playing) return;
        try
        {
            const int rate = 22050; int n = rate * 12 / 10; var pcm = new byte[n];
            for (int i = 0; i < n; i++) { double f = (i / (rate * 0.3)) % 2 < 1 ? 950 : 640; pcm[i] = (byte)(128 + 110 * Math.Sign(Math.Sin(2 * Math.PI * f * i / rate))); }
            _ms = new MemoryStream(); using (var w = new BinaryWriter(_ms, Encoding.ASCII, true))
            {
                w.Write(Encoding.ASCII.GetBytes("RIFF")); w.Write(36 + n); w.Write(Encoding.ASCII.GetBytes("WAVEfmt ")); w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(rate); w.Write(rate); w.Write((short)1); w.Write((short)8);
                w.Write(Encoding.ASCII.GetBytes("data")); w.Write(n); w.Write(pcm);
            }
            _ms.Position = 0; _p = new SoundPlayer(_ms); _p.PlayLooping(); Playing = true;
        }
        catch { SystemSounds.Hand.Play(); }
    }
    public void Stop() { try { _p?.Stop(); } catch { } Playing = false; }
    public void Dispose() { Stop(); _p?.Dispose(); _ms?.Dispose(); }
}

/// <summary>
/// Shown when a measured weight exceeds the batch requirement by the alarm threshold. It names the material/gate and shows what the PLC outputs say.
/// Its red button sends a HOLD request through the PLC (named command) — it is NOT an emergency stop and cannot cut power;
/// the physical emergency stop on the panel stays the only safe stop.
/// </summary>
public sealed class OverweightAlarmWindow : Window
{
    public bool Acknowledged { get; private set; }
    private readonly MonitorViewModel _vm; private readonly Siren _siren = new(); private readonly DispatcherTimer _t = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly TextBlock _items = new() { FontSize = 16, TextWrapping = TextWrapping.Wrap }, _action = new() { FontSize = 14, TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.Bold };
    private readonly Button _stop = new(), _mute = new(); private OverStatus _st;
    private readonly TextBlock _head = new() { Foreground = Ui.F(Brushes.White), FontSize = 24, FontWeight = FontWeights.Bold, TextWrapping = TextWrapping.Wrap };
    private static SolidColorBrush B(string h) => (SolidColorBrush)new BrushConverter().ConvertFromString(h)!;

    public OverweightAlarmWindow(MonitorViewModel vm, OverStatus st, bool siren)
    {
        _vm = vm; _st = st; Title = "تنبيه: تجاوز الوزن"; Width = 640; SizeToContent = SizeToContent.Height; Topmost = true; ShowInTaskbar = true;
        FlowDirection = FlowDirection.RightToLeft; WindowStartupLocation = WindowStartupLocation.CenterScreen; Background = Ui.Bg(B("#FFF3F0"));
        var head = new Border { Background = Ui.Bg(B("#B71C1C")), Padding = new Thickness(14, 10, 14, 10), Child = _head };
        StyleBtn(_stop, "إيقاف المجبل (طلب انتظار للـPLC)", "#C62828", 20); _stop.Click += async (_, _) => { _stop.IsEnabled = false; await _vm.PauseAsync("زر نافذة التنبيه"); Refresh(); };
        StyleBtn(_mute, "إسكات الصفارة", "#5B7288", 14); _mute.Click += (_, _) => { _siren.Stop(); _mute.IsEnabled = false; };
        var ack = new Button(); StyleBtn(ack, "أُقرّ بالتنبيه وأغلق", "#37474F", 14); ack.Click += (_, _) => { Acknowledged = true; _vm.AcknowledgeOverweight(); Close(); };
        var note = new TextBlock { Text = "هذا الزر يرسل طلب انتظار (D577=1) عبر الاتصال التسلسلي ويتحقق من انطفاء خرجات التحميل؛ لا يقطع الطاقة ولا يُغني عن زر الطوارئ الفعلي على اللوحة. الاستئناف من الشاشة الرئيسية (استئناف من حيث توقف).", TextWrapping = TextWrapping.Wrap, Foreground = Ui.F(B("#5D4037")), FontSize = 12, Margin = new Thickness(0, 8, 0, 0) };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) }; row.Children.Add(_mute); row.Children.Add(ack);
        Content = new StackPanel { Children = { head, new StackPanel { Margin = new Thickness(14), Children = { _items, new Separator { Margin = new Thickness(0, 8, 0, 8) }, _action, new Border { Margin = new Thickness(0, 10, 0, 0), Child = _stop }, row, note } } } };
        Loaded += (_, _) => { if (siren) _siren.Start(); _t.Start(); Refresh(); }; Closed += (_, _) => { _t.Stop(); _siren.Dispose(); }; _t.Tick += (_, _) => Refresh(); Refresh();
    }
    private static void StyleBtn(Button b, string text, string bg, double size) { b.Content = text; b.Background = Ui.Bg(B(bg)); b.Foreground = Ui.F(Brushes.White); b.FontWeight = FontWeights.Bold; b.FontSize = size; b.Padding = new Thickness(14, 10, 14, 10); b.Margin = new Thickness(0, 0, 8, 0); b.HorizontalAlignment = HorizontalAlignment.Stretch; }

    /// <summary>A new/escalated alarm arrived while the window is open: refresh the list and sound again.</summary>
    public void Update(OverStatus st, bool siren) { _st = st; if (siren) { _siren.Start(); _mute.IsEnabled = true; } Refresh(); }

    private void Refresh()
    {
        var sb = new StringBuilder();
        _head.Text = "⚠ نزل زيادة: " + string.Join("، ", (_vm.Over ?? _st).Items.Select(i => $"{i.Name} +{i.Over:N0} كغ"));
        foreach (var i in (_vm.Over ?? _st).Items)
            sb.AppendLine($"{(i.Level == OverLevel.Alarm ? "🔴" : "🟠")} {i.Name}: مطلوب {i.Required:N0} — مقاس {i.Measured:N0} — زيادة +{i.Over:N0} كغ\n     {i.Diagnosis}");
        _items.Text = sb.ToString().TrimEnd();
        var p = _vm.LastPause;
        _action.Text = _vm.IsHeld ? "✔ الـPLC في وضع الانتظار الآن (مقروء من الـPLC)." + (p is { StillOn.Count: > 0 } ? "\n⚠ " + p.Message : "") : p is null ? "لم يُرسل طلب الانتظار بعد." : "✖ " + p.Message;
        _action.Foreground = Ui.F(B(_vm.IsHeld && !(p is { StillOn.Count: > 0 }) ? "#1B5E20" : "#B71C1C")); _stop.IsEnabled = !_vm.IsHeld;
    }
}

/// <summary>Resume dialog: continue exactly where the PLC paused. «Start over» is shown but disabled: no documented software path exists to abort a half batch.</summary>
public sealed class ResumeChoiceWindow : Window
{
    public ResumeChoiceWindow(MonitorViewModel vm)
    {
        Title = "استئناف الإنتاج"; Width = 520; SizeToContent = SizeToContent.Height; FlowDirection = FlowDirection.RightToLeft; WindowStartupLocation = WindowStartupLocation.CenterOwner; ResizeMode = ResizeMode.NoResize;
        var msg = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 14 };
        var sb = new StringBuilder("التحميل متوقف مؤقتاً في الـPLC. المقاس الآن:\n");
        if (vm.Table is { } t) foreach (var r in t.Rows.Where(r => r.Required > 0 || r.Measured > 0)) sb.AppendLine($"  {r.Name}: {r.Measured:N0} من {r.Required:N0}" + (r.Diff >= 20 ? $"   ⚠ أعلى من المطلوب بـ {r.Diff:N0}" : ""));
        if (vm.Over is not null) sb.AppendLine("\n⚠ يوجد تجاوز وزن لم يُعالَج بعد؛ تأكد من البوابة قبل الاستئناف.");
        msg.Text = sb.ToString().TrimEnd();
        var status = new TextBlock { Margin = new Thickness(0, 8, 0, 0), TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.Bold };
        Button Btn(string text, string bg, bool on = true) => new() { Content = text, Background = Ui.Bg((Brush)new BrushConverter().ConvertFromString(bg)!), Foreground = Ui.F(Brushes.White), FontWeight = FontWeights.Bold, FontSize = 15, Padding = new Thickness(12, 9, 12, 9), Margin = new Thickness(0, 6, 0, 0), IsEnabled = on };
        var cont = Btn("▶ استئناف من حيث توقفت", "#2E7D32");
        cont.Click += async (_, _) => { cont.IsEnabled = false; status.Text = await vm.ResumeAsync(); await Task.Delay(1200); Close(); };
        var fresh = Btn("↺ بدء الخلطة من جديد (غير متاح من البرنامج)", "#9E9E9E", false);
        fresh.ToolTip = "لا يوجد في السلم مسار موثّق لإلغاء خلطة نصف منتهية: RESET_NEXT_REQUEST مسموح فقط بعد انتهاء الخلطة. فرّغ الموازين من اللوحة ثم ابدأ خلطة جديدة.";
        var keep = Btn("إبقاء الإنتاج متوقفاً", "#546E7A"); keep.Click += (_, _) => Close();
        Content = new StackPanel { Margin = new Thickness(16), Children = { msg, status, cont, fresh, new TextBlock { Text = "«من جديد»: فرّغ ميزان الركام/الإسمنت/الماء يدوياً ثم ابدأ خلطة جديدة؛ البرنامج لا يرسل أمر إلغاء لخلطة قيد التنفيذ لأن سلوكه في السلم غير مثبت.", FontSize = 11, Foreground = Ui.F(Brushes.Gray), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) }, keep } };
    }
}
