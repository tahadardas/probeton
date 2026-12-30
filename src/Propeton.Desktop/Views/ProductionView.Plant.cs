using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using Propeton.Domain;
using static Propeton.Desktop.Views.PlantGeom;

namespace Propeton.Desktop.Views;

/// <summary>
/// The plant picture of the production screen, drawn from <see cref="PlantGeom"/> (vector parts + the mixer/truck sprites).
/// Every coloured part follows a real PLC output bit: open bin gates, weigh belt, incline belt, hopper doors, screw collector of the silo that is pulling,
/// water/additive feeds and the mixer door. Nothing here is a measurement and nothing is sent to the PLC.
/// </summary>
public partial class ProductionView
{
    private sealed record Unit(string[] Bits, Action<bool> Paint);
    private readonly List<Unit> _units = new();
    private readonly Border[] _binBody = new Border[4];
    private readonly TextBlock[] _binName = new TextBlock[4];
    private sealed record SiloUi(int Number, Rectangle Body, Polygon Cone, Line Outlet, TextBlock Label, TextBlock State);
    private readonly List<SiloUi> _siloUi = new();
    private sealed record ScaleRow(string Name, string Color, Ellipse Dot, TextBlock Value, TextBlock State, Func<PlantSnapshot, (bool On, string Value, string State)> Get);
    private readonly List<ScaleRow> _scaleRows = new();
    private TextBlock _noLink = null!;
    private DropShadowEffect _mixerFx = null!, _truckFx = null!;
    private System.Windows.Controls.Image _truckImg = null!;

    private static readonly string[] AllCementBits = { "QCM1ST", "QCM2ST", "QCM3ST", "QCM4ST", "QCM12ST", "QCM22ST", "QCM32ST", "QCM42ST" };
    private static readonly string[] WaterFillBits = { "QSU11AC", "QSU12AC", "QSU21AC", "QSU22AC" };
    private static readonly string[] MixerDoorBits = { "QMX1AC", "QMX2AC" };

    private static SolidColorBrush Br(string hex) => (SolidColorBrush)Ui.Bg(new SolidColorBrush(Col(hex)));   // themed + live: follows the selected theme
    private static LinearGradientBrush Grad(string a, string b, double angle = 0) { var g = new LinearGradientBrush(ThemeManager.Map(Col(a), Role.Bg), ThemeManager.Map(Col(b), Role.Bg), angle); g.Freeze(); return g; }   // gradients are rebuilt on a theme change
    private Rectangle Rect(double x, double y, double w, double h, Brush fill, Brush? stroke = null, double st = 1, double radius = 0, int z = 4)
    {
        var r = new Rectangle { Width = w, Height = h, Fill = fill, Stroke = stroke, StrokeThickness = st, RadiusX = radius, RadiusY = radius, IsHitTestVisible = true };
        Canvas.SetLeft(r, x); Canvas.SetTop(r, y); Panel.SetZIndex(r, z); Plant.Children.Add(r); return r;
    }
    private Polygon Poly(Brush fill, Brush? stroke, double st, int z, params (double X, double Y)[] pts)
    {
        var p = new Polygon { Fill = fill, Stroke = stroke, StrokeThickness = st, StrokeLineJoin = PenLineJoin.Round, Points = new PointCollection(pts.Select(q => new Point(q.X, q.Y))) };
        Panel.SetZIndex(p, z); Plant.Children.Add(p); return p;
    }
    private Line Ln(double x1, double y1, double x2, double y2, double th, Brush stroke, int z = 3, bool round = true)
    {
        var l = new Line { X1 = x1, Y1 = y1, X2 = x2, Y2 = y2, StrokeThickness = th, Stroke = stroke, StrokeStartLineCap = round ? PenLineCap.Round : PenLineCap.Flat, StrokeEndLineCap = round ? PenLineCap.Round : PenLineCap.Flat };
        Panel.SetZIndex(l, z); Plant.Children.Add(l); return l;
    }
    private TextBlock Txt(string t, double x, double y, double size, string color, bool bold = false, double width = 0, TextAlignment align = TextAlignment.Left, int z = 8)
    {
        var b = new TextBlock { Text = t, FontSize = size, Foreground = Ui.F(Hex(color)), FlowDirection = FlowDirection.RightToLeft, FontWeight = bold ? FontWeights.Bold : FontWeights.Normal, TextAlignment = align, IsHitTestVisible = false };
        if (width > 0) b.Width = width; Canvas.SetLeft(b, x); Canvas.SetTop(b, y); Panel.SetZIndex(b, z); Plant.Children.Add(b); return b;
    }
    private static DropShadowEffect Fx(string color) => new() { Color = Col(color), BlurRadius = 14, ShadowDepth = 0, Opacity = 0 };
    private void Reg(string[] bits, Action<bool> paint) { _units.Add(new Unit(bits, paint)); paint(false); }
    private System.Windows.Controls.Image Img(string n, double x, double y, double w, double h)
    {
        var src = Load(n); var i = new System.Windows.Controls.Image { Source = src, Width = w, Height = h, Stretch = Stretch.Uniform };
        Canvas.SetLeft(i, x); Canvas.SetTop(i, y); Plant.Children.Add(i); return i;
    }

    // A hopper above the mixer: body lights while it is being filled, its door lights while it discharges into the mixer.
    private void Hopper(string name, double cx, double w, double outW, string[] fillBits, string[] doorBits, string color, string fillText, string doorText)
    {
        var tint = Br(color); var body = Rect(cx - w / 2, HopTop, w, HopBody, Grad("#F3F6F8", "#CBD5DC", 0), Br("#6B7C88"), 1.2, 3);
        var funnel = Poly(Grad("#E9EEF1", "#BFCBD3", 0), Br("#6B7C88"), 1.2, 4, (cx - w / 2, HopTop + HopBody), (cx + w / 2, HopTop + HopBody), (cx + outW / 2, HopOutY), (cx - outW / 2, HopOutY));
        var door = Rect(cx - outW / 2 - 1, HopOutY, outW + 2, 5, Br("#8A98A5"), Br("#5C6B78"), 1, 1, 5);
        var fx = Fx(color); body.Effect = fx; var dfx = Fx(color); door.Effect = dfx;
        body.ToolTip = name; funnel.ToolTip = name; door.ToolTip = name + " — بابه";
        if (fillBits.Length > 0) Reg(fillBits, on => { body.Fill = on ? Br("#66" + color.TrimStart('#')) : Grad("#F3F6F8", "#CBD5DC", 0); funnel.Fill = on ? Br("#4D" + color.TrimStart('#')) : Grad("#E9EEF1", "#BFCBD3", 0); body.Stroke = on ? tint : Br("#6B7C88"); fx.Opacity = on ? .9 : 0; body.ToolTip = name + " — " + (on ? fillText : "جاهز"); });
        Reg(doorBits, on => { door.Fill = on ? tint : Br("#8A98A5"); dfx.Opacity = on ? 1 : 0; door.ToolTip = name + " — " + (on ? doorText : "الباب مغلق"); });
    }

    private void BuildPlant()
    {
        Plant.Background = Grad("#FAFCFB", "#DCE8EA", 90);
        Rect(0, 500, W, 20, Grad("#C9D6D9", "#E6EEF0", 90), null, 0, 0, 0);
        // the company's own name and logo (the picture is transparent: no backing)
        Txt("شركة الغضب للبيتون المجبول ومواد البناء محدودة المسؤولية", 10, 14, 20, "#1F4E8C", true, 590, TextAlignment.Center, 9);
        var logo = Img("logo_company", 664, 2, 76, 76); Panel.SetZIndex(logo, 9); RenderOptions.SetBitmapScalingMode(logo, BitmapScalingMode.HighQuality);
        _noLink = Txt("⚠ لا يوجد اتصال حي بالـPLC — الرسم لا يعكس المعمل", 14, 90, 12, "#B71C1C", true, 330);

        // ---- aggregate bins + gates ----
        Txt("حاويات الركام", BinX(3), 108, 11, "#41505B", true, 4 * 66 - 8, TextAlignment.Center);
        for (int i = 0; i < 4; i++)
        {
            int k = i + 1; double x = BinX(i), cx = BinCx(i);
            var body = new Border { Width = BinW, Height = BinBody, CornerRadius = new CornerRadius(4, 4, 0, 0), Background = Grad("#6C8DB5", "#34567F", 0), BorderBrush = Br("#243B5A"), BorderThickness = new Thickness(1.2), ToolTip = AggregateBins.Bin(i) };
            var inner = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            _binName[i] = new TextBlock { Text = _names[i], Foreground = Brushes.White, FontWeight = FontWeights.Bold, FontSize = 13, HorizontalAlignment = HorizontalAlignment.Center, FlowDirection = FlowDirection.RightToLeft };
            _binLbl[i] = new TextBlock { Text = "", Foreground = Br("#EAF2FB"), FontSize = 11, TextAlignment = TextAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, FlowDirection = FlowDirection.RightToLeft, Margin = new Thickness(0, 4, 0, 0) };
            inner.Children.Add(_binName[i]); inner.Children.Add(_binLbl[i]); body.Child = inner; _binBody[i] = body;
            Canvas.SetLeft(body, x); Canvas.SetTop(body, BinTop); Panel.SetZIndex(body, 4); Plant.Children.Add(body);
            var funnel = Poly(Grad("#5A7BA3", "#2E4E78", 0), Br("#243B5A"), 1.2, 4, (x, BinTop + BinBody), (x + BinW, BinTop + BinBody), (cx + 7, OutletY), (cx - 7, OutletY)); funnel.ToolTip = AggregateBins.Bin(i);
            var gate = Rect(cx - 10, OutletY, 20, GateH, Br("#8A98A5"), Br("#5C6B78"), 1, 1.5, 5); var gfx = Fx("#F2A900"); gate.Effect = gfx;
            var bits = new[] { $"QAG{k}1AC", $"QAG{k}2AC" }; var bd = body;
            Reg(bits, on => { gate.Fill = on ? Br("#F2A900") : Br("#8A98A5"); gfx.Opacity = on ? 1 : 0; bd.BorderBrush = on ? Br("#F2A900") : Br("#243B5A"); bd.BorderThickness = new Thickness(on ? 2.4 : 1.2); gate.ToolTip = $"بوابة الركام {k} — " + (on ? "مفتوحة" : "مغلقة"); });
        }

        // ---- weigh belt (horizontal) and incline belt ----
        var wb = Ln(BeltX1, BeltY, BeltX2, BeltY, BeltThick + 2, Br("#3E4C58"), 3); var wbTop = Ln(BeltX1 + 2, BeltY, BeltX2, BeltY, BeltThick - 2, Br("#6F7E8B"), 3);
        var inclEdge = Ln(InclStart.X, InclStart.Y, InclEnd.X, InclEnd.Y, 18, Br("#2C4F82"), 3); var incl = Ln(InclStart.X, InclStart.Y, InclEnd.X, InclEnd.Y, 12, Br("#C3CAD4"), 4);
        foreach (var pu in new[] { (BeltX1 + 3, BeltY), (BeltX2, BeltY) }) { var e = new Ellipse { Width = 17, Height = 17, Fill = Br("#2F3B46"), Stroke = Br("#8A98A5"), StrokeThickness = 1.5 }; Canvas.SetLeft(e, pu.Item1 - 8.5); Canvas.SetTop(e, pu.Item2 - 8.5); Panel.SetZIndex(e, 5); Plant.Children.Add(e); }
        Txt("سير الوزن", BeltX1, BeltY + 12, 11, "#41505B", true);
        Txt("السير الصاعد", BeltX2 + 8, BeltY + 8, 11, "#41505B", true);
        Reg(new[] { "QWB1ST", "QWB2ST" }, on => { wbTop.Stroke = Br(on ? "#2E9E5B" : "#6F7E8B"); wb.ToolTip = wbTop.ToolTip = "سير الوزن — " + (on ? "يعمل" : "متوقف"); });
        Reg(new[] { "QBESLST" }, on => { incl.Stroke = Br(on ? "#8FD3A8" : "#C3CAD4"); incl.ToolTip = inclEdge.ToolTip = "السير الصاعد — " + (on ? "يعمل" : "متوقف"); });

        // ---- hoppers above the mixer ----
        Txt("بنكر التجميع", AggCx - 38, 214, 10.5, "#41505B", true, 76, TextAlignment.Center);
        Hopper("بنكر التجميع", AggCx, AggW, 14, new[] { "QBESLST" }, new[] { "QBBAC" }, "#F2A900", "يستقبل الركام من السير", "يفرّغ الركام إلى الخلاط");
        Txt("مضاف", AddCx - 20, 222, 10.5, "#6A1B9A", true, 40, TextAlignment.Center);
        var addPipe = Ln(AddCx, 240, AddCx, HopTop, 5, Br("#A9B5BE"), 3, false);
        Hopper("خزان المضاف", AddCx, AddW, 8, new[] { "QKT1ST", "QKT2ST" }, new[] { "QKTKLAC" }, "#9C27B0", "المضخة تعمل", "يفرّغ المضاف");
        Reg(new[] { "QKT1ST", "QKT2ST" }, on => addPipe.Stroke = Br(on ? "#A84BC9" : "#A9B5BE"));
        Txt("ماء", WatCx - 20, 222, 10.5, "#1565C0", true, 40, TextAlignment.Center);
        var watPipe = Ln(WatCx, 240, WatCx, HopTop, 6, Br("#A9B5BE"), 3, false);
        Hopper("ميزان الماء", WatCx, WatW, 10, WaterFillBits, new[] { "QSUKLAC" }, "#1E88E5", "يملأ الماء", "يفرّغ الماء");
        Reg(WaterFillBits, on => watPipe.Stroke = Br(on ? "#2D9CF0" : "#A9B5BE"));
        Txt("سمنت", CemCx - 24, 222, 10.5, "#37474F", true, 48, TextAlignment.Center);
        Hopper("ميزان الإسمنت", CemCx, CemW, 12, AllCementBits, new[] { "QCMKLAC" }, "#1E9E4F", "يستقبل الإسمنت", "يفرّغ الإسمنت");

        // ---- cement silos (S1..S4), screw collector, drop into the cement hopper ----
        Txt("سايلوهات الإسمنت", SiloX(0), 74, 11, "#41505B", true, 4 * 48 - 8, TextAlignment.Center);
        var coll1 = Ln(SiloCx(3), CollectorY, CemCx, CollectorY, 9, Br("#A9B5BE"), 3, false); var coll2 = Ln(CemCx, CollectorY, CemCx, HopTop, 9, Br("#A9B5BE"), 3, false);
        Reg(AllCementBits, on => { var c = Br(on ? "#7FCF9C" : "#A9B5BE"); coll1.Stroke = c; coll2.Stroke = c; coll1.ToolTip = "مجرى حلزون الإسمنت — " + (on ? "يعمل" : "متوقف"); });
        for (int i = 0; i < 4; i++)
        {
            int n = i + 1; double x = SiloX(i), cx = SiloCx(i);
            var outlet = Ln(cx, SiloOutY, cx, CollectorY, 5, Br("#A9B5BE"), 3, false);
            var cone = Poly(Grad("#DCEAF6", "#A9C4DD", 0), Br("#5C7FA3"), 1.2, 4, (x, SiloTop + SiloBody), (x + SiloW, SiloTop + SiloBody), (cx + 7, SiloOutY), (cx - 7, SiloOutY));
            var body = Rect(x, SiloTop, SiloW, SiloBody, Grad("#E8F2FB", "#9DBBD9", 0), Br("#5C7FA3"), 1.4, 7, 4);
            Rect(x + 1, SiloTop + 28, SiloW - 2, 7, Br("#3C73B8"), null, 0, 0, 5).IsHitTestVisible = false; Rect(x + 1, SiloTop + 72, SiloW - 2, 7, Br("#3C73B8"), null, 0, 0, 5).IsHitTestVisible = false;
            var label = Txt("S" + n, x, SiloTop + 8, 12, "#1F3A57", true, SiloW, TextAlignment.Center, 9);
            var state = Txt("غير مفعّل", x, SiloTop + 38, 8.5, "#65727D", true, SiloW, TextAlignment.Center, 9); state.Margin = new Thickness(0);
            _siloUi.Add(new SiloUi(n, body, cone, outlet, label, state));
        }

        // ---- mixer and truck (legacy sprites) ----
        _mixerImg = Img("mixer", Mixer.X, Mixer.Y, Mixer.Width, Mixer.Height); Panel.SetZIndex(_mixerImg, 2); _mixerFx = Fx("#EF6C00"); _mixerFx.BlurRadius = 22; _mixerImg.Effect = _mixerFx;
        _truckImg = Img("truck", Truck.X, Truck.Y, Truck.Width, Truck.Height); Panel.SetZIndex(_truckImg, 6); _truckImg.RenderTransformOrigin = new Point(0.5, 0.5); _truckImg.RenderTransform = new ScaleTransform(-1, 1);
        _truckFx = Fx("#E53935"); _truckFx.BlurRadius = 20; _truckImg.Effect = _truckFx;
        BuildPaddles();
        Reg(MixerDoorBits, on => { _mixerFx.Color = Col(on ? "#E53935" : "#EF6C00"); _truckFx.Opacity = on ? .9 : 0; _mixerImg.ToolTip = "الخلاط — " + (on ? "الباب مفتوح — تفريغ" : _mixerFull ? "فيه مواد — خلط" : "فارغ"); _truckImg.ToolTip = "الشاحنة — " + (on ? "يتم التحميل" : "بانتظار التفريغ"); });
        BuildBeacon(); BuildStageBar();

        // ---- right column: live scale readouts + batch information ----
        var panel = new Border { Width = ColW, Height = 118, Background = Br("#FFFFFF"), BorderBrush = Br("#9AB3C4"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(5), Padding = new Thickness(6, 3, 6, 3) };
        var rows = new StackPanel(); panel.Child = rows;
        void Row(string name, string color, Func<PlantSnapshot, (bool On, string Value, string State)> get)
        {
            var g = new Grid { Height = 21, FlowDirection = FlowDirection.RightToLeft };
            g.ColumnDefinitions.Add(new() { Width = new GridLength(16) }); g.ColumnDefinitions.Add(new() { Width = new GridLength(46) }); g.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
            var dot = new Ellipse { Width = 10, Height = 10, Fill = Br("#B9C4CC"), VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
            var nm = new TextBlock { Text = name, FontWeight = FontWeights.Bold, FontSize = 12, Foreground = Ui.F(Hex(color)), VerticalAlignment = VerticalAlignment.Center }; Grid.SetColumn(nm, 1);
            var sp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center }; Grid.SetColumn(sp, 2);
            var val = new TextBlock { FontSize = 13, FontWeight = FontWeights.Bold, Foreground = Br("#14283C"), MinWidth = 64 };
            var st = new TextBlock { FontSize = 10, Foreground = Br("#65727D"), Margin = new Thickness(6, 2, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            sp.Children.Add(val); sp.Children.Add(st); g.Children.Add(dot); g.Children.Add(nm); g.Children.Add(sp); rows.Children.Add(g);
            _scaleRows.Add(new ScaleRow(name, color, dot, val, st, get));
        }
        Row("ركام", "#8A5A12", p => { bool d = Any(p, "QBBAC"), b = Any(p, "QBESLST"), w = Any(p, "QWB1ST", "QWB2ST"); var bins = Enumerable.Range(1, 4).Where(k => Any(p, $"QAG{k}1AC", $"QAG{k}2AC")).ToList(); return (d || b || w || bins.Count > 0, F(p.AggregateKg, 0) + " كغ", d ? "يُفرَّغ" : b ? "صاعد" : w ? "الوزن" : bins.Count > 0 ? "بنكر " + string.Join("،", bins) : ""); });
        Row("سمنت", "#1B7F44", p => { var s = Enumerable.Range(1, 4).Where(k => Any(p, $"QCM{k}ST", $"QCM{k}2ST")).ToList(); bool d = Any(p, "QCMKLAC"); return (d || s.Count > 0, F(p.CementKg, 0) + " كغ", d ? "يُفرَّغ" : s.Count > 0 ? "من سايلو " + string.Join("،", s) : ""); });
        Row("ماء", "#1565C0", p => { bool d = Any(p, "QSUKLAC"), f = Any(p, WaterFillBits); return (d || f, F(p.WaterKg, 0) + " كغ", d ? "يُفرَّغ" : f ? "يملأ" : ""); });
        Row("مضاف", "#7B1FA2", p => { bool d = Any(p, "QKTKLAC"), f = Any(p, "QKT1ST", "QKT2ST"); return (d || f, F(p.AdditiveGrams / 1000m, 1) + " كغ", d ? "يُفرَّغ" : f ? "تعمل" : ""); });
        Row("خلاط", "#C2570C", p => { bool d = Any(p, MixerDoorBits); return (d || _mixerFull, d ? "تفريغ" : _mixerFull ? "خلط" : "فارغ", d ? "الباب مفتوح" : ""); });
        Canvas.SetLeft(panel, ColX); Canvas.SetTop(panel, 262); Panel.SetZIndex(panel, 8); Plant.Children.Add(panel);

        var box = new Border { Width = ColW, Height = 92, Background = Br("#0F6F73"), CornerRadius = new CornerRadius(5), Padding = new Thickness(8, 6, 8, 6) };
        _info = new TextBlock { Foreground = Brushes.White, FontSize = 11.5, TextWrapping = TextWrapping.Wrap, FlowDirection = FlowDirection.RightToLeft }; box.Child = _info;
        Canvas.SetLeft(box, ColX); Canvas.SetTop(box, 388); Panel.SetZIndex(box, 8); Plant.Children.Add(box);
        _bottom = Txt("", 14, 472, 11, "#1B5E57", true, 270, TextAlignment.Left, 9); _bottom.TextWrapping = TextWrapping.Wrap;   // a long company name must not run under the truck
        _status = Txt("", ColX, 480, 12, "#1B5E57", true, ColW, TextAlignment.Left, 9);
        BuildProducedCard();
        ApplyLive(_lastSnapshot);
    }

    // ---- produced quantity: the free area under the weigh belt, readable from a distance ----
    private TextBlock _producedBig = null!, _producedOf = null!;
    private void BuildProducedCard()
    {
        var sp = new StackPanel { FlowDirection = FlowDirection.RightToLeft };
        TextBlock Line(double size, string color) { var t = new TextBlock { FontSize = size, FontWeight = FontWeights.Bold, Foreground = Ui.F(Hex(color)), HorizontalAlignment = HorizontalAlignment.Center }; sp.Children.Add(t); return t; }
        Line(14, "#1B5E57").Text = "الكمية المنتجة";
        _producedBig = Line(38, "#14803C"); _producedOf = Line(13, "#55636F");
        var card = new Border { Width = 270, Height = 106, Background = Br("#FFFFFF"), BorderBrush = Br("#9AB3C4"), BorderThickness = new Thickness(1.5), CornerRadius = new CornerRadius(8), Padding = new Thickness(6, 2, 6, 4), Child = sp };
        Canvas.SetLeft(card, 40); Canvas.SetTop(card, 364); Panel.SetZIndex(card, 8); Plant.Children.Add(card);
        ShowProduced(null);
    }
    private void ShowProduced(ViewModels.ProductionTable? t)
    {
        bool order = t is { HasOrder: true };
        _producedBig.Text = (order ? t!.ProducedM3 : 0m).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + " م³";
        _producedOf.Text = order ? "من " + t!.OrderM3.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + " م³" : "لا طلبية جارية";
    }

    // Two counter-rotating paddle shafts drawn over the mixer sprite; they turn while the mixer holds material or its door is open.
    private readonly List<(RotateTransform Rot, double Dir)> _paddles = new();
    private bool _spinning;
    private void BuildPaddles()
    {
        double cy = Mixer.Y + Mixer.Height * PadY;
        foreach (var (fx, dir) in new[] { (PadX1, 1.0), (PadX2, -1.0) })
        {
            double cx = Mixer.X + Mixer.Width * fx;
            var disc = new Ellipse { Width = PadR * 2 + 4, Height = PadR * 2 + 4, Fill = Br("#8FA2AE"), IsHitTestVisible = false };
            Canvas.SetLeft(disc, cx - PadR - 2); Canvas.SetTop(disc, cy - PadR - 2); Panel.SetZIndex(disc, 3); Plant.Children.Add(disc);
            var g = new Canvas { Width = 0, Height = 0, IsHitTestVisible = false }; var rot = new RotateTransform(0); g.RenderTransform = rot;
            for (int a = 0; a < 4; a++)
            {
                var arm = new Rectangle { Width = PadR, Height = 5, Fill = Br("#E8731A"), Stroke = Br("#9C4A0B"), StrokeThickness = .8, RadiusX = 1.5, RadiusY = 1.5, RenderTransform = new RotateTransform(a * 90, 0, 2.5) };
                Canvas.SetLeft(arm, 0); Canvas.SetTop(arm, -2.5); g.Children.Add(arm);
                var tip = new Rectangle { Width = 8, Height = 11, Fill = Br("#F28C28"), Stroke = Br("#9C4A0B"), StrokeThickness = .8, RadiusX = 1.5, RadiusY = 1.5, RenderTransform = new RotateTransform(a * 90, -PadR + 8 - 8, 5.5) };
                Canvas.SetLeft(tip, PadR - 4); Canvas.SetTop(tip, -5.5); tip.RenderTransform = new RotateTransform(a * 90, -(PadR - 4), 5.5); g.Children.Add(tip);
            }
            var hub = new Ellipse { Width = 9, Height = 9, Fill = Br("#C75A0E"), Stroke = Br("#7A3607"), StrokeThickness = 1 }; Canvas.SetLeft(hub, -4.5); Canvas.SetTop(hub, -4.5); g.Children.Add(hub);
            Canvas.SetLeft(g, cx); Canvas.SetTop(g, cy); Panel.SetZIndex(g, 3); Plant.Children.Add(g);
            _paddles.Add((rot, dir));
        }
    }
    private void UpdateMixerSpin(PlantSnapshot p)
    {
        bool run = p.Connected && (_mixerFull || Any(p, MixerDoorBits) || Any(p, "IMXUCGN"));
        if (run == _spinning) return; _spinning = run;
        foreach (var (rot, dir) in _paddles)
        {
            if (run) rot.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(0, 360 * dir, TimeSpan.FromSeconds(2.2)) { RepeatBehavior = RepeatBehavior.Forever });
            else rot.BeginAnimation(RotateTransform.AngleProperty, null);
        }
    }
    private const double PadX1 = 0.318, PadX2 = 0.655, PadY = 0.545, PadR = 30;

    private void ApplyLive(PlantSnapshot p)
    {
        _noLink.Visibility = p.Connected ? Visibility.Hidden : Visibility.Visible;
        foreach (var u in _units) u.Paint(Any(p, u.Bits));
        foreach (var (id, c) in _chips)
        {
            var st = p.Stages is not null && p.Stages.TryGetValue(id, out var v) ? v : StageState.Waiting;
            (c.Box.Background, c.Text.Foreground, c.Text.Text) = st switch
            {
                StageState.Active => (Ui.Bg(Hex("#FFE08A")), Ui.F(Hex("#5B3A00")), "▶ " + c.Name),
                StageState.Done => (Ui.Bg(Hex("#BFE8CB")), Ui.F(Hex("#0F5132")), "✔ " + c.Name),
                _ => (Ui.Bg(Hex("#DDE3E8")), Ui.F(Hex("#55636F")), "○ " + c.Name)
            };
        }
        _beacon.Visibility = Any(p, MixerDoorBits) ? Visibility.Visible : Visibility.Hidden;
        _mixerFx.Opacity = Any(p, MixerDoorBits) ? .85 : _mixerFull && p.Connected ? .6 : 0;
        for (int k = 0; k < _scaleRows.Count; k++)
        {
            var r = _scaleRows[k]; var (on, value, state) = r.Get(p);
            bool read = k > 3 || (p.Unavailable & (1 << k)) == 0;   // rows 0..3 are the four scales: not read is not zero
            r.Value.Text = p.Connected && read ? value : "—"; r.State.Text = p.Connected && read ? state : ""; r.Value.Opacity = k < 4 && (p.Held & (1 << k)) != 0 ? .45 : 1;
            r.Dot.Fill = Br(!p.Connected ? "#C9D1D7" : on ? r.Color : "#B9C4CC");
            if (on && p.Connected && _pulsing.Add(r.Dot)) r.Dot.BeginAnimation(OpacityProperty, new DoubleAnimation(1, .3, TimeSpan.FromMilliseconds(450)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever });
            else if (!(on && p.Connected) && _pulsing.Remove(r.Dot)) { r.Dot.BeginAnimation(OpacityProperty, null); r.Dot.Opacity = 1; }
        }
    }

    /// <summary>What the four bins say, for the tests of an unread material.</summary>
    public string[] BinTexts => _binLbl.Select(x => x.Text).ToArray();

    private void ApplySilos(PlantSnapshot p, ProductionConfig c)
    {
        foreach (var s in _siloUi)
        {
            bool selected = c.SelectedSilos.Contains(s.Number);
            bool active = Any(p, $"QCM{s.Number}ST", $"QCM{s.Number}2ST");
            bool mismatch = active && !selected;
            string border = mismatch ? "#B71C1C" : active ? "#1E8F5A" : selected ? "#2F6DB5" : "#8FA3B3";
            s.Body.Fill = mismatch ? Br("#F8D4D4") : active ? Grad("#D8F5E2", "#7FCF9C", 0) : selected ? Grad("#E8F2FB", "#9DBBD9", 0) : Br("#E3E8EC");
            s.Cone.Fill = s.Body.Fill; s.Body.Stroke = s.Cone.Stroke = Br(border); s.Body.StrokeThickness = active ? 2.4 : 1.4;
            s.Outlet.Stroke = Br(active ? "#7FCF9C" : "#A9B5BE");
            s.State.Text = mismatch ? "خطأ" : active ? "يسحب" : selected ? "مفعّل" : "غير مفعّل"; s.State.Foreground = Ui.F(Hex(border));
            s.Body.ToolTip = s.Cone.ToolTip = $"سايلو الإسمنت {s.Number}: {s.State.Text}" + (mismatch ? " — يسحب وهو غير مختار في الوصفة!" : "");
            s.Body.Opacity = s.Cone.Opacity = p.Connected || selected ? 1 : .7;
        }
    }
}
