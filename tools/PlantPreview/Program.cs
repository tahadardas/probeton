// Renders the production screen to PNG files (developer tool, no PLC, no serial port): one image per scenario of PLC output bits.
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Propeton.Desktop.Views;
using Propeton.Domain;

string outDir = args.Length > 0 ? args[0] : Path.Combine(AppContext.BaseDirectory, "preview");
Directory.CreateDirectory(outDir);
var scenarios = new (string Name, bool Conn, ProductionPhase Phase, string[] Lit, int Agg, int Cem, int Wat, int Add)[]
{
    ("idle",       true,  ProductionPhase.Idle, Array.Empty<string>(), 0, 0, 0, 0),
    ("offline",    false, ProductionPhase.UnknownUntilReconciled, Array.Empty<string>(), 0, 0, 0, 0),
    ("aggregate",  true,  ProductionPhase.Weighing, new[] { "QAG11AC", "QAG31AC", "QWB1ST", "QBESLST" }, 420, 0, 0, 0),
    ("cement",     true,  ProductionPhase.Weighing, new[] { "QCM1ST", "QCM2ST", "QSU11AC", "QKT1ST" }, 750, 210, 40, 800),
    ("discharge",  true,  ProductionPhase.Discharging, new[] { "QBBAC", "QCMKLAC", "QSUKLAC", "QKTKLAC", "QMX1AC" }, 750, 300, 150, 1500),
};
var t = new Thread(() =>
{
    var app = new Application();
    var view = new ProductionView();
    var win = new Window { Width = 1500, Height = 820, Content = view, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0, ShowInTaskbar = false, Background = Brushes.White };
    win.Show();
    var cfg = new ProductionConfig(2m, 1750, 350, 150, 1, new decimal[] { 40, 17, 25, 18 }, 0, new HashSet<int> { 1, 2 }, 4, "زبون تجريبي", "مجبل الغضب");
    int i = 0; var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) }; int ticks = 0;
    void Apply()
    {
        var s = scenarios[i];
        var p = new PlantSnapshot(DateTimeOffset.UtcNow, s.Conn, "LIVE", s.Phase, s.Agg, s.Cem, s.Wat, s.Add, 3000, 40, "", null, new HashSet<string>(s.Lit));
        view.Render(p, cfg, s.Phase.ToString(), null);
    }
    Apply();
    timer.Tick += (_, _) =>
    {
        ticks++; Apply();
        if (ticks < 22) return;           // ~2.2 s so the animated particles are on screen
        view.UpdateLayout();
        var rtb = new RenderTargetBitmap((int)view.ActualWidth, (int)view.ActualHeight, 96, 96, PixelFormats.Pbgra32); rtb.Render(view);
        var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(rtb));
        using (var fs = File.Create(Path.Combine(outDir, scenarios[i].Name + ".png"))) enc.Save(fs);
        ticks = 0; i++;
        if (i >= scenarios.Length) { timer.Stop(); app.Shutdown(); } else Apply();
    };
    timer.Start();
    app.Run();
});
t.SetApartmentState(ApartmentState.STA); t.Start(); t.Join();
Console.WriteLine("done -> " + outDir);
