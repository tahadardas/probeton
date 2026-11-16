using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using static Propeton.Desktop.Views.PlantGeom;

namespace Propeton.Desktop.Views;

/// <summary>
/// Moving material on the plant drawing, driven ONLY by the PLC output bits that are ON (read-only).
/// Every path is built from <see cref="PlantGeom"/>, the same numbers the drawing uses: aggregates fall from an open bin gate onto the weigh belt,
/// ride it (only while QWB1ST/2ST is ON) and the incline belt (only while QBESLST is ON) into the aggregate hopper; cement runs from the silo that is pulling
/// along the screw collector into the cement hopper; water and additive drip into their hoppers; an open hopper door or the mixer door drops material below.
/// It is a picture of the signals, not a measurement.
/// </summary>
public sealed class PlantAnimator : IDisposable
{
    private sealed class P { public Ellipse E = null!; public Point[] Path = null!; public string?[] Gate = null!; public int Seg; public double Dist; public double Speed; public double Fade = 1; public string Src = ""; }
    private readonly Canvas _c; private readonly List<P> _ps = new(); private readonly Random _r = new(7);
    private readonly Dictionary<string, double> _acc = new(); private readonly HashSet<string> _lit = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, bool> _gate = new(); private DateTime _last = DateTime.UtcNow; private bool _connected, _hooked;
    private readonly Line _beltDash, _wbDash;

    private sealed record Flow(string Id, string[] Bits, double Rate, Func<P, P> Make);
    private readonly List<Flow> _flows = new();

    public PlantAnimator(Canvas canvas)
    {
        _c = canvas;
        Line Dash(Point a, Point b) { var l = new Line { X1 = a.X, Y1 = a.Y, X2 = b.X, Y2 = b.Y, Stroke = new SolidColorBrush(Color.FromRgb(0xE8, 0xEE, 0xF2)), StrokeThickness = 3, StrokeDashArray = new DoubleCollection { 2, 3.6 }, Opacity = 0, IsHitTestVisible = false }; Panel.SetZIndex(l, 6); _c.Children.Add(l); return l; }
        _wbDash = Dash(new Point(BeltX1 + 8, BeltY), new Point(BeltX2, BeltY));
        _beltDash = Dash(InclStart, InclEnd);
        for (int i = 0; i < 4; i++)
        {
            int k = i; double cx = BinCx(i), sx = SiloCx(i);
            _flows.Add(new($"agg{i + 1}", new[] { $"QAG{i + 1}1AC", $"QAG{i + 1}2AC" }, 12,
                p => Set(p, Brown(), 3 + _r.NextDouble() * 2, 62, new[] { Jit(new Point(cx, OutletY + GateH + 1), 3), new Point(cx, BeltY - 2), new Point(BeltX2, BeltY - 2), new Point(InclEnd.X, InclEnd.Y - 2), new Point(AggCx + (_r.NextDouble() - .5) * 20, HopTop + 8) },
                    new string?[] { null, "wb", "bes", null })));
            _flows.Add(new($"cem{i + 1}", new[] { $"QCM{i + 1}ST", $"QCM{i + 1}2ST" }, 16,
                p => Set(p, Gray(), 2.8, 90, new[] { Jit(new Point(sx, SiloOutY - 4), 3), new Point(sx, CollectorY), new Point(CemCx, CollectorY), new Point(CemCx + (_r.NextDouble() - .5) * 14, HopTop + 8) }, new string?[] { null, null, null })));
        }
        _flows.Add(new("water", new[] { "QSU11AC", "QSU12AC", "QSU21AC", "QSU22AC" }, 14, p => Set(p, Blue(), 3, 80, new[] { new Point(WatCx, 238), new Point(WatCx + (_r.NextDouble() - .5) * 10, HopTop + 8) }, new string?[] { null })));
        _flows.Add(new("waterk", new[] { "QSUKLAC" }, 16, p => Set(p, Blue(), 3.2, 110, new[] { Jit(new Point(WatCx, HopOutY + 4), 3), new Point(WatCx - 4, Mixer.Y + 34) }, new string?[] { null })));
        _flows.Add(new("add", new[] { "QKT1ST", "QKT2ST" }, 8, p => Set(p, Purple(), 2.6, 70, new[] { new Point(AddCx, 240), new Point(AddCx, HopTop + 8) }, new string?[] { null })));
        _flows.Add(new("addk", new[] { "QKTKLAC" }, 8, p => Set(p, Purple(), 2.8, 100, new[] { Jit(new Point(AddCx, HopOutY + 4), 2), new Point(AddCx, Mixer.Y + 34) }, new string?[] { null })));
        _flows.Add(new("cemk", new[] { "QCMKLAC" }, 18, p => Set(p, Gray(), 2.8, 115, new[] { Jit(new Point(CemCx, HopOutY + 4), 3), new Point(CemCx, Mixer.Y + 34) }, new string?[] { null })));
        _flows.Add(new("aggk", new[] { "QBBAC" }, 18, p => Set(p, Brown(), 3.6, 115, new[] { Jit(new Point(AggCx, HopOutY + 4), 4), new Point(AggCx, Mixer.Y + 34) }, new string?[] { null })));
        _flows.Add(new("mix", new[] { "QMX1AC", "QMX2AC" }, 22, p => Set(p, Concrete(), 3.4, 95, new[] { Jit(new Point(Door.X, Door.Y + 2), 6), new Point(Door.X - 22, Door.Y + 12), new Point(Door.X - 46, Door.Y + 24) }, new string?[] { null, null })));
        _c.Loaded += (_, _) => Hook(); _c.Unloaded += (_, _) => Unhook(); if (_c.IsLoaded) Hook();
    }

    private static Point Jit(Point p, double j) => new(p.X + (Random.Shared.NextDouble() - .5) * 2 * j, p.Y + (Random.Shared.NextDouble() - .5) * 2 * j);
    private static P Set(P p, Brush b, double size, double speed, Point[] path, string?[] gates)
    {
        p.E = new Ellipse { Width = size, Height = size, Fill = b, IsHitTestVisible = false, Opacity = .95 };
        p.Path = path; p.Gate = gates; p.Speed = speed * (0.85 + Random.Shared.NextDouble() * .3); return p;
    }
    private static Brush Frozen(byte r, byte g, byte b) { var x = new SolidColorBrush(Color.FromRgb(r, g, b)); x.Freeze(); return x; }
    private Brush Brown() => Frozen((byte)(120 + _r.Next(50)), (byte)(100 + _r.Next(40)), (byte)(70 + _r.Next(30)));
    private static Brush Gray() => Frozen(0xE4, 0xE7, 0xEA);
    private static Brush Blue() => Frozen(0x2D, 0x9C, 0xF0);
    private static Brush Purple() => Frozen(0xA8, 0x4B, 0xC9);
    private static Brush Concrete() => Frozen(0x93, 0x98, 0x9E);

    private void Hook() { if (_hooked) return; CompositionTarget.Rendering += OnFrame; _hooked = true; _last = DateTime.UtcNow; }
    private void Unhook() { if (!_hooked) return; CompositionTarget.Rendering -= OnFrame; _hooked = false; }
    public void Dispose() { Unhook(); foreach (var p in _ps) _c.Children.Remove(p.E); _ps.Clear(); }

    /// <summary>Latest PLC output bits that are ON (null = no data).</summary>
    public void Apply(IReadOnlySet<string>? lit, bool connected)
    {
        _connected = connected; _lit.Clear(); if (lit is not null && connected) foreach (var b in lit) _lit.Add(b);
        _gate["wb"] = _lit.Contains("QWB1ST") || _lit.Contains("QWB2ST"); _gate["bes"] = _lit.Contains("QBESLST");
        SetDash(_wbDash, _gate["wb"]); SetDash(_beltDash, _gate["bes"]);
    }
    private static void SetDash(Line l, bool run)
    {
        l.Opacity = run ? .75 : 0;
        if (run && l.Tag is null) { l.Tag = "on"; l.BeginAnimation(Shape.StrokeDashOffsetProperty, new DoubleAnimation(0, -11.2, TimeSpan.FromMilliseconds(520)) { RepeatBehavior = RepeatBehavior.Forever }); }
        else if (!run && l.Tag is not null) { l.Tag = null; l.BeginAnimation(Shape.StrokeDashOffsetProperty, null); }
    }

    private void OnFrame(object? s, EventArgs e)
    {
        var now = DateTime.UtcNow; double dt = Math.Min(0.08, (now - _last).TotalSeconds); _last = now; if (dt <= 0) return;
        if (_connected)
            foreach (var f in _flows)
            {
                if (!f.Bits.Any(_lit.Contains)) { _acc[f.Id] = 0; continue; }
                _acc[f.Id] = (_acc.TryGetValue(f.Id, out var a) ? a : 0) + f.Rate * dt;
                while (_acc[f.Id] >= 1) { _acc[f.Id]--; if (_ps.Count < 320 && _ps.Count(x => x.Src == f.Id) < 70) Spawn(f); }
            }
        for (int i = _ps.Count - 1; i >= 0; i--)
        {
            var p = _ps[i];
            if (p.Seg >= p.Path.Length - 1) { p.Fade -= dt * 4; p.E.Opacity = Math.Max(0, p.Fade); if (p.Fade <= 0) { _c.Children.Remove(p.E); _ps.RemoveAt(i); } continue; }
            string? g = p.Gate[p.Seg]; bool go = g is null || (_gate.TryGetValue(g, out var on) && on);
            if (go)
            {
                var a = p.Path[p.Seg]; var b = p.Path[p.Seg + 1]; double len = Math.Max(1, (b - a).Length);
                p.Dist += p.Speed * dt * (g is null ? 1 : 0.9); if (p.Dist >= len) { p.Dist -= len; p.Seg++; }
            }
            if (p.Seg < p.Path.Length - 1)
            {
                var a = p.Path[p.Seg]; var b = p.Path[p.Seg + 1]; double t = Math.Min(1, p.Dist / Math.Max(1, (b - a).Length));
                Canvas.SetLeft(p.E, a.X + (b.X - a.X) * t - p.E.Width / 2); Canvas.SetTop(p.E, a.Y + (b.Y - a.Y) * t - p.E.Height / 2);
            }
        }
    }

    private void Spawn(Flow f)
    {
        var p = f.Make(new P { Src = f.Id }); Panel.SetZIndex(p.E, 16);
        Canvas.SetLeft(p.E, p.Path[0].X); Canvas.SetTop(p.E, p.Path[0].Y); _c.Children.Add(p.E); _ps.Add(p);
    }
}
