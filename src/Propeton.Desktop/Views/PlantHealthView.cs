using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Propeton.Desktop.ViewModels;
using Propeton.Infrastructure.Diagnostics;
using Propeton.Infrastructure.Plc;

namespace Propeton.Desktop.Views;

/// <summary>
/// Live plant check. READ-ONLY: it only reads PLC bits/words (no command, no write, never touches the mixer).
/// Each card is one physical part; colour = what the PLC says now + run-time rules (command ON but no feedback / no weight movement).
/// </summary>
public sealed class PlantHealthView : UserControl
{
    private readonly MonitorViewModel _vm; private readonly TagCatalog _cat;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly Dictionary<string, (Border Box, TextBlock Name, TextBlock State)> _cards = new();
    private readonly Dictionary<string, Health> _prev = new();
    private readonly TextBlock _banner = new() { FontSize = 18, FontWeight = FontWeights.Bold, TextWrapping = TextWrapping.Wrap };
    private readonly Border _bannerBox = new() { Padding = new Thickness(12, 8, 12, 8), CornerRadius = new CornerRadius(6), Margin = new Thickness(0, 0, 0, 8) };
    private readonly StackPanel _details = new(); private readonly ListBox _log = new() { Height = 150, FontSize = 12 };
    private readonly WrapPanel _analog = new(); private string? _selected;

    private static SolidColorBrush B(string h) => (SolidColorBrush)new BrushConverter().ConvertFromString(h)!;
    private static (string Bg, string Fg, string Ar) HealthStyle(Health h) => h switch
    {
        Health.Fault => ("#C62828", "#FFFFFF", "عطل"), Health.Warning => ("#F59E0B", "#3B2300", "تحذير"), Health.Ok => ("#2E9E5B", "#FFFFFF", "يعمل ومؤكَّد"),
        Health.Active => ("#4F9DDE", "#FFFFFF", "يعمل"), Health.Off => ("#E4EAF0", "#3F5365", "متوقف"), _ => ("#C9CFD6", "#55636F", "غير معروف")
    };

    public PlantHealthView(TagCatalog cat, MonitorViewModel vm)
    {
        _vm = vm; _cat = cat; FlowDirection = FlowDirection.RightToLeft;
        var root = new Grid(); root.ColumnDefinitions.Add(new() { Width = new GridLength(1.6, GridUnitType.Star) }); root.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star), MinWidth = 330 });
        var left = new StackPanel { Margin = new Thickness(8) };
        _bannerBox.Child = _banner; left.Children.Add(_bannerBox);
        left.Children.Add(new TextBlock { Text = "قراءة فقط: لا يُرسل أي أمر من هذه الصفحة. اللون من حالة الـPLC الآن + قواعد وقت التشغيل (أمر يعمل بلا تأكيد أو وزن لا يتحرك).", TextWrapping = TextWrapping.Wrap, Foreground = Ui.F(B("#55636F")), Margin = new Thickness(0, 0, 0, 8) });
        foreach (var g in PlantLayout.Components.GroupBy(c => c.Group))
        {
            var wrap = new WrapPanel();
            foreach (var c in g.OrderBy(x => x.Row).ThenBy(x => x.Col)) wrap.Children.Add(Card(c));
            left.Children.Add(new Border { BorderBrush = Ui.Bd(B("#C5D3DF")), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Padding = new Thickness(6), Margin = new Thickness(0, 0, 0, 8),
                Child = new StackPanel { Children = { new TextBlock { Text = g.Key, FontWeight = FontWeights.Bold, Foreground = Ui.F(B("#18324B")), Margin = new Thickness(2, 0, 0, 4) }, wrap } } });
        }
        left.Children.Add(new TextBlock { Text = "قنوات الحساسات التناظرية (CJ1W-AD081، CIO 2001–2009)", FontWeight = FontWeights.Bold, Foreground = Ui.F(B("#18324B")), Margin = new Thickness(0, 4, 0, 4) });
        left.Children.Add(_analog);
        left.Children.Add(new TextBlock { Text = "«مفصول» يعني أن الوحدة تكشف قطع السلك على القناة. القنوات غير المستعملة قد تظهر مفصولة؛ ربط القناة بالميزان غير موجود في الملفات، فتحقّق منه على الطاولة.", TextWrapping = TextWrapping.Wrap, Foreground = Ui.F(B("#55636F")), FontSize = 11, Margin = new Thickness(0, 4, 0, 0) });
        var sv = new ScrollViewer { Content = left, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var right = new DockPanel { Margin = new Thickness(8) };
        var logBox = new StackPanel(); DockPanel.SetDock(logBox, Dock.Bottom);
        logBox.Children.Add(new TextBlock { Text = "سجل التغيّرات", FontWeight = FontWeights.Bold, Margin = new Thickness(0, 6, 0, 2) }); logBox.Children.Add(_log);
        right.Children.Add(logBox);
        right.Children.Add(new ScrollViewer { Content = _details, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Grid.SetColumn(right, 1); root.Children.Add(sv); root.Children.Add(right); Content = root;
        _timer.Tick += (_, _) => Refresh();
        Loaded += (_, _) => { _vm.DiagnosticsActive = true; _timer.Start(); Refresh(); };
        Unloaded += (_, _) => { _vm.DiagnosticsActive = false; _timer.Stop(); };
        ShowDetails(null);
    }

    private FrameworkElement Card(ComponentDef c)
    {
        var name = new TextBlock { Text = c.NameAr, FontWeight = FontWeights.Bold, FontSize = 12, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center };
        var st = new TextBlock { FontSize = 11, TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 2, 0, 0) };
        var box = new Border { Width = 128, Height = 62, Margin = new Thickness(3), CornerRadius = new CornerRadius(7), Padding = new Thickness(4), Cursor = System.Windows.Input.Cursors.Hand, Child = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { name, st } } };
        box.MouseLeftButtonUp += (_, _) => { _selected = c.Id; ShowDetails(c.Id); };
        _cards[c.Id] = (box, name, st); Paint(c.Id, Health.Unknown, ""); return box;
    }
    private void Paint(string id, Health h, string extra)
    {
        var (bg, fg, ar) = HealthStyle(h); var (box, name, st) = _cards[id];
        box.Background = Ui.Bg(B(bg)); name.Foreground = st.Foreground = Ui.F(B(fg)); st.Text = ar + extra;
        box.BorderThickness = new Thickness(id == _selected ? 3 : 0); box.BorderBrush = Ui.Bd(B("#18324B"));
    }

    private void Refresh()
    {
        var r = _vm.Health;
        if (r is null) { _banner.Text = "لا اتصال بالـPLC — لا يمكن الفحص الحي"; _bannerBox.Background = Ui.Bg(B("#C9CFD6")); _banner.Foreground = Ui.F(B("#33414E")); foreach (var c in PlantLayout.Components) Paint(c.Id, Health.Unknown, ""); return; }
        int faults = r.Components.Count(c => c.State == Health.Fault), warns = r.Components.Count(c => c.State == Health.Warning);
        _banner.Text = faults > 0 ? $"أعطال نشطة: {faults}" + (warns > 0 ? $" — تحذيرات: {warns}" : "") + " — " + string.Join(" • ", r.Problems.Take(3).Select(p => p.Def.NameAr))
            : warns > 0 ? $"تحذيرات: {warns} — " + string.Join(" • ", r.Problems.Take(3).Select(p => p.Def.NameAr)) : "لا أعطال ولا تحذيرات الآن";
        (_bannerBox.Background, _banner.Foreground) = faults > 0 ? (B("#C62828"), B("#FFFFFF")) : warns > 0 ? (B("#F59E0B"), B("#3B2300")) : (B("#2E9E5B"), B("#FFFFFF"));
        foreach (var c in r.Components)
        {
            Paint(c.Def.Id, c.State, "");
            if (_prev.TryGetValue(c.Def.Id, out var old) && old != c.State && (c.State >= Health.Warning || old >= Health.Warning))
                _log.Items.Insert(0, $"{r.At.LocalDateTime:HH:mm:ss}  {c.Def.NameAr}: {HealthStyle(old).Ar} ← {HealthStyle(c.State).Ar}" + (c.Reasons.Count > 0 ? "  (" + c.Reasons[0] + ")" : ""));
            _prev[c.Def.Id] = c.State;
        }
        while (_log.Items.Count > 200) _log.Items.RemoveAt(_log.Items.Count - 1);
        _analog.Children.Clear();
        foreach (var a in r.Analog)
            _analog.Children.Add(new Border { Margin = new Thickness(3), Padding = new Thickness(8, 4, 8, 4), CornerRadius = new CornerRadius(5), Background = Ui.Bg(B(a.Disconnected ? "#F8D7A8" : "#DCEFE3")),
                Child = new TextBlock { Text = $"AI{a.Index}: {a.Raw}" + (a.Disconnected ? "  — مفصول" : ""), FontSize = 12 } });
        if (r.Analog.Count == 0) _analog.Children.Add(new TextBlock { Text = "لم تُقرأ قنوات التناظري (لا ردّ)", Foreground = Ui.F(B("#8A3B12")) });
        if (_selected is not null) ShowDetails(_selected);
    }

    private void ShowDetails(string? id)
    {
        _details.Children.Clear();
        void T(string s, bool bold = false, string? fg = null, double size = 13) => _details.Children.Add(new TextBlock { Text = s, FontWeight = bold ? FontWeights.Bold : FontWeights.Normal, TextWrapping = TextWrapping.Wrap, FontSize = size, Foreground = Ui.F(B(fg ?? "#18324B")), Margin = new Thickness(0, 2, 0, 2) });
        if (id is null) { T("اضغط على أي مكوّن لعرض إشاراته وسبب حالته.", false, "#55636F"); return; }
        var d = PlantLayout.Components.First(c => c.Id == id); var st = _vm.Health?.Components.FirstOrDefault(c => c.Def.Id == id);
        T(d.NameAr, true, null, 16); T("الحالة: " + HealthStyle(st?.State ?? Health.Unknown).Ar);
        if (st is not null) foreach (var rs in st.Reasons) T("• " + rs, false, "#8A1C1C");
        foreach (var n in d.Notes) T("ملاحظة من السلم: " + n, false, "#7A4B00", 12);
        T("الإشارات", true);
        var g = new Grid(); g.ColumnDefinitions.Add(new() { Width = new GridLength(1.2, GridUnitType.Star) }); g.ColumnDefinitions.Add(new() { Width = GridLength.Auto }); g.ColumnDefinitions.Add(new() { Width = new GridLength(0.6, GridUnitType.Star) });
        int row = 0;
        void Sig(string tag, string role)
        {
            g.RowDefinitions.Add(new());
            string addr = _cat.TryGet(tag, out var t) ? t.Address.ToString() : "؟";
            string val = st is not null && st.Values.TryGetValue(tag, out var v) ? v.ToString(CultureInfo.InvariantCulture) : "—";
            string noProd = LadderFacts.NoProducer.Contains(tag) ? " (لا مقطع يضبطه)" : LadderFacts.NeverRaised.Contains(tag) ? " (معطّل بـP_Off)" : "";
            var a = new TextBlock { Text = $"{tag}{noProd}", FontSize = 12 }; var b = new TextBlock { Text = addr, FontSize = 12, Margin = new Thickness(8, 0, 8, 0), Foreground = Ui.F(B("#55636F")) }; var c = new TextBlock { Text = val + " · " + role, FontSize = 12, FontWeight = FontWeights.Bold };
            Grid.SetRow(a, row); Grid.SetRow(b, row); Grid.SetRow(c, row); Grid.SetColumn(b, 1); Grid.SetColumn(c, 2); g.Children.Add(a); g.Children.Add(b); g.Children.Add(c); row++;
        }
        foreach (var t in d.Cmds) Sig(t, "أمر خرج");
        if (d.FbOn is not null) Sig(d.FbOn, "تأكيد/حد فتح"); if (d.ClosedFb is not null) Sig(d.ClosedFb, "حد إغلاق");
        if (d.Progress is not null) Sig(d.Progress, "وزن (خام)");
        foreach (var f in d.Flags) Sig(f.Tag, "علم عطل");
        foreach (var i in d.Info) Sig(i.Tag, i.Ar);
        _details.Children.Add(g);
        if (d.Flags.Length > 0) { T("معنى الأعلام", true); foreach (var f in d.Flags) T($"{f.Tag}: {f.Ar}  [{f.Source}]", false, "#3F5365", 11); }
        T("«من الاسم» = تفسير لاسم الرمز (تركي مختصر) لم يُتحقق منه في الموقع.", false, "#55636F", 11);
    }
}
