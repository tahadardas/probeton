using System.Windows;
using System.Windows.Media;
using Propeton.Desktop.Theming;
using Propeton.Desktop.ViewModels;
using Propeton.Domain;
using Propeton.Infrastructure.Plc;

static partial class Cases
{
    // ---------- scale reading age ----------
    sealed class Scales : IDisposable
    {
        public readonly Rig Rig = new(); public long Now = 100_000;
        public Scales() => T.Set(Rig.Vm, "ScaleClock", (Func<long>)(() => Now));
        /// <summary>One drawing of the aggregate scale; a null stamp means the word was not read.</summary>
        public int Draw(int kg, DateTimeOffset? stamp)
        {
            var live = new Dictionary<string, TagValue>();
            if (stamp is { } at) live[StageMap.LiveScale[0]] = new TagValue(StageMap.LiveScale[0], kg, SignalQuality.Fresh, at);
            var shown = T.Call(Rig.Vm, "HoldScales", (kg, 0, 0, 0), live)!;
            return (int)shown.GetType().GetField("Item1")!.GetValue(shown)!;
        }
        public string Note => Rig.Vm.StaleScales.Split('،')[0];
        public void Dispose() => Rig.Dispose();
    }
    static readonly DateTimeOffset At = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);

    public static void T08()
    {
        using var s = new Scales(); s.Draw(100, At);
        s.Now += 5_000; s.Draw(100, At); T.True(s.Note.Contains("5 ث"), "age after redraw: " + s.Note);
        s.Now += 3_000; s.Draw(100, At); T.True(s.Note.Contains("8 ث"), "age keeps growing: " + s.Note);
    }

    public static void T09()
    {
        using var s = new Scales(); s.Draw(100, At);
        s.Now += 8_000; s.Draw(100, At.AddSeconds(8));
        T.True(!s.Note.Contains("الركام"), "a new sample of the same weight is live: " + s.Note);
        s.Now += 2_000; s.Draw(0, null); T.True(s.Note.Contains("2 ث"), "age counted from the new sample: " + s.Note);
    }

    public static void T10()
    {
        using var s = new Scales(); s.Draw(500, At.AddSeconds(10));
        s.Now += 4_000; T.Equal(500, s.Draw(120, At.AddSeconds(9)), "an older sample does not replace a newer one");
        T.True(s.Note.Contains("4 ث"), "nor reset its age: " + s.Note);
    }

    // ---------- materials table ----------
    static (Rig Rig, Dictionary<string, TagValue> Live, string[] Bits) Connected()
    {
        var r = new Rig(); r.Plc.Cio[64] = 0b10;
        T.Wait(r.Vm.ConnectAndVerifyAsync()); T.Wait(r.Vm.TickAsync());
        var bits = T.Static<string[]>(typeof(MonitorViewModel), "FastBits");
        var live = StageMap.AllWeightTags.Concat(StageMap.LiveScale).Concat(StageMap.Tares).Concat(bits).Distinct()
            .ToDictionary(n => n, n => new TagValue(n, 0, SignalQuality.Fresh, DateTimeOffset.UtcNow));
        live[StageMap.LiveScale[0]] = live[StageMap.LiveScale[0]] with { Value = 321 };
        return (r, live, bits);
    }
    static bool Stale(Rig r) => (bool)T.Get(r.Vm.Table!, "Stale")!;

    public static void T11()
    {
        var (r, live, bits) = Connected(); using var _ = r;
        T.True(!Stale(r) && r.Vm.Snapshot!.AggregateKg == 0, "fresh and empty after a full read");
        live.Remove(bits[0]); T.Call(r.Vm, "ApplyWeights", live);
        T.True(Stale(r), "a missing output word must mark the table");
        T.True(r.Vm.Snapshot!.AggregateKg > 0, "the healthy scale still follows");
    }

    public static void T12()
    {
        var (r, live, bits) = Connected(); using var _ = r;
        var missing = live[bits[0]]; live.Remove(bits[0]); T.Call(r.Vm, "ApplyWeights", live);
        live[bits[0]] = missing; T.Call(r.Vm, "ApplyWeights", live);
        T.True(!Stale(r), "the warning leaves by itself");
    }

    // ---------- diagnostic wire time ----------
    static double? Wire(int bytes, SerialSettings? s) =>
        (double?)(typeof(HostLinkTagReader).GetMethod("WireMs") ?? throw new MissingMethodException("WireMs")).Invoke(null, new object?[] { bytes, s });

    public static void T13()
    {
        var ms = Wire(100, new SerialSettings("none", 19200, 'E', 7, 2));
        T.True(ms is { } v && Math.Abs(v - 100 * 11 * 1000.0 / 19200) < 1e-9, "7E2 at 19200: " + ms);
    }

    public static void T14()
    {
        T.True(Math.Abs(Wire(100, new SerialSettings("none", 9600, 'N', 8, 1))!.Value - 100 * 10 * 1000.0 / 9600) < 1e-9, "8N1 at 9600");
        T.True(Math.Abs(Wire(58, new SerialSettings("none", 38400, 'O', 7, 1))!.Value - 58 * 10 * 1000.0 / 38400) < 1e-9, "7O1 at 38400");
        T.True(Wire(100, new SerialSettings("none", 0, 'E', 7, 2)) is null, "no baud: unavailable");
        T.True(Wire(100, null) is null, "no settings: unavailable");
    }

    // ---------- theme resources ----------
    static Application App() => Application.Current ?? new Application();
    static Color Of(object b) => ((SolidColorBrush)b).Color;

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    static List<WeakReference> ToggleAndRemember(int times)
    {
        var app = App(); var seen = new List<WeakReference>();
        for (int i = 0; i < times; i++)
        {
            ThemeManager.Apply(i % 2 == 0 ? "light" : "dark", "theme", false);
            seen.Add(new WeakReference(app.Resources["PanelBg"]));
        }
        return seen;
    }

    public static void T15()
    {
        var seen = ToggleAndRemember(10);
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();   // test only: see what is still referenced
        int alive = seen.Count(w => w.IsAlive);
        T.True(alive <= 1, $"{alive} of 10 replaced brushes are still held");
    }

    public static void T16()
    {
        var app = App(); ThemeManager.Apply("light", "theme", false);
        var follower = Ui.Tok("PanelBg");
        ToggleAndRemember(10);   // ends on dark
        var dark = ThemeManager.Themes[1];
        T.Equal(ThemeManager.Token(dark, "PanelBg"), Of(app.Resources["PanelBg"]), "resource");
        T.Equal(ThemeManager.Token(dark, "PanelBg"), Of(follower), "brush held by code");
        T.True(ReferenceEquals(Ui.Bg((Brush)app.Resources["PanelBg"]), app.Resources["PanelBg"]), "a theme brush is not mapped twice");
        ThemeManager.Apply("light", "theme", false);
    }
}
