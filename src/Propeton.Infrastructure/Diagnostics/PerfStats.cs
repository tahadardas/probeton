using System.Diagnostics;

namespace Propeton.Infrastructure.Diagnostics;

/// <summary>Timings of the running program: the last 512 samples of each measure, on the monotonic clock. Nothing is written to disk here.</summary>
public static class PerfStats
{
    public const int Window = 512;
    public const string RoundTrip = "rtt", PlcResponse = "plc", GateWait = "wait", MainPoll = "main", FastPoll = "fast", UiLatency = "ui", Render = "render", Save = "save";
    public static readonly string[] ScaleGap = { "gap.agg", "gap.cem", "gap.wat", "gap.add" };
    private static readonly (string Key, string Label)[] Labels =
    {
        (RoundTrip, "رحلة الإطار على المنفذ (ذهاباً وإياباً)"), (PlcResponse, "منها خارج زمن نقل الحروف (استجابة PLC والمحوّل)"), (GateWait, "انتظار دور القراءة"),
        (MainPoll, "الدورة الكاملة"), (FastPoll, "القراءة السريعة"), ("gap.agg", "الفاصل بين قراءتين: الركام"), ("gap.cem", "الفاصل بين قراءتين: السمنت"),
        ("gap.wat", "الفاصل بين قراءتين: الماء"), ("gap.add", "الفاصل بين قراءتين: المضاف"), (UiLatency, "تأخر استجابة الواجهة"), (Render, "رسم شاشة الإنتاج"), (Save, "حفظ خلطة في القاعدة")
    };

    private sealed class Series { public readonly double[] V = new double[Window]; public int Next, Count; public long Total; }
    private static readonly object Gate = new();
    private static readonly Dictionary<string, Series> All = new();
    private static long _frames, _timeouts;

    public static long Now => Stopwatch.GetTimestamp();
    public static double MsSince(long start) => Stopwatch.GetElapsedTime(start).TotalMilliseconds;
    public static void Add(string key, double ms)
    {
        lock (Gate)
        {
            if (!All.TryGetValue(key, out var s)) All[key] = s = new();
            s.V[s.Next] = ms; s.Next = (s.Next + 1) % Window; s.Count = Math.Min(Window, s.Count + 1); s.Total++;
        }
    }
    public static void Frame() => Interlocked.Increment(ref _frames);
    public static void Timeout() => Interlocked.Increment(ref _timeouts);
    public static long Frames => Interlocked.Read(ref _frames);
    public static long Timeouts => Interlocked.Read(ref _timeouts);
    public static void Reset() { lock (Gate) All.Clear(); Interlocked.Exchange(ref _frames, 0); Interlocked.Exchange(ref _timeouts, 0); }

    public sealed record Summary(string Key, string Label, long Samples, double Average, double P50, double P95, double P99, double Max);
    public static IReadOnlyList<Summary> Snapshot()
    {
        var list = new List<Summary>();
        lock (Gate)
            foreach (var (key, label) in Labels)
            {
                if (!All.TryGetValue(key, out var s) || s.Count == 0) continue;
                var v = s.V.Take(s.Count).ToArray(); Array.Sort(v);
                double At(double p) => v[Math.Min(v.Length - 1, (int)Math.Ceiling(p * v.Length) - 1)];
                list.Add(new(key, label, s.Total, v.Average(), At(.5), At(.95), At(.99), v[^1]));
            }
        return list;
    }
}
