using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Propeton.Infrastructure.Plc;

public sealed record CapturedFrame(double TimeMs, string Direction, HostLinkFrame Frame);

public sealed record CaptureReport(string Source, IReadOnlyList<CapturedFrame> Frames, int GarbageChars, IReadOnlyList<string> SerialNotes, int TotalBytes)
{
    public IEnumerable<CapturedFrame> Commands => Frames.Where(f => f.Frame.Kind == HostLinkFrameKind.Command);
    /// <summary>Commands seen from the PC that are NOT approved read commands (e.g. writes). Their existence is critical evidence.</summary>
    public IEnumerable<CapturedFrame> NonReadCommands => Frames.Where(f => f.Direction == "PC>PLC" && !(f.Frame.Kind == HostLinkFrameKind.Command && f.Frame.IsReadCommand));
    public int FcsFailures => Frames.Count(f => f.Frame.Kind != HostLinkFrameKind.Unknown && !f.Frame.FcsOk);

    public string ToMarkdown()
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# تقرير التقاط المنفذ التسلسلي — {Source}").AppendLine();
        sb.AppendLine($"- بايتات مقروءة: {TotalBytes} · إطارات مفككة: {Frames.Count} · بايتات خارج الإطارات: {GarbageChars} · أخطاء FCS: {FcsFailures}");
        foreach (var n in SerialNotes) sb.AppendLine("- إعداد منفذ ملتقط: " + n);
        sb.AppendLine().AppendLine("## أوامر القراءة (PC→PLC)").AppendLine("| الأمر | البداية | العدد | المرات |").AppendLine("|---|---|---|---|");
        foreach (var g in Commands.Where(c => c.Frame.IsReadCommand).GroupBy(c => (c.Frame.Header, c.Frame.Start, c.Frame.Count)).OrderBy(g => g.Key.Header).ThenBy(g => g.Key.Start))
            sb.AppendLine($"| {g.Key.Header} | {g.Key.Start} | {g.Key.Count} | {g.Count()} |");
        var nr = NonReadCommands.ToList();
        sb.AppendLine().AppendLine($"## أوامر غير قراءة أو غير مفهومة من الحاسوب: {nr.Count}");
        if (nr.Count == 0) sb.AppendLine("لا شيء — لكن هذا لا يثبت أن البرنامج لا يكتب (قد لا يغطي الالتقاط دورة بدء الصبّة)."); else foreach (var f in nr.Take(50)) sb.AppendLine($"- t={f.TimeMs:0}ms `{Escape(f.Frame.Raw)}` ← {f.Frame.Summary}");
        sb.AppendLine().AppendLine("## رموز النهاية في الردود").AppendLine("| الرمز | المعنى | المرات |").AppendLine("|---|---|---|");
        foreach (var g in Frames.Where(f => f.Frame.Kind == HostLinkFrameKind.Response).GroupBy(f => f.Frame.EndCode).OrderBy(g => g.Key)) sb.AppendLine($"| {g.Key} | {HostLink.DescribeEndCode(g.Key)} | {g.Count()} |");
        var lat = Latencies(); if (lat.Count > 0) sb.AppendLine().AppendLine($"## زمن الاستجابة بين أمر وردّه: متوسط {lat.Average():0.#} م.ث · أقصى {lat.Max():0.#} م.ث · عدد {lat.Count}");
        sb.AppendLine().AppendLine("> هذا التقرير مستخرج من التقاط حقيقي فقط إذا كان الملف المصدر التقاطاً حقيقياً من البرنامج القديم؛ ملفات الاختبار الاصطناعية موسومة SYNTHETIC.");
        return sb.ToString();
    }

    public List<double> Latencies()
    {
        var l = new List<double>(); CapturedFrame? pending = null;
        foreach (var f in Frames.OrderBy(f => f.TimeMs))
        {
            if (f.Direction == "PC>PLC" && f.Frame.Kind == HostLinkFrameKind.Command) pending = f;
            else if (f.Direction == "PLC>PC" && pending != null) { l.Add(f.TimeMs - pending.TimeMs); pending = null; }
        }
        return l;
    }

    /// <summary>Golden-frame file for regression tests. Only meaningful when the source is a genuine capture.</summary>
    public string ToGoldenJson() => JsonSerializer.Serialize(new
    {
        source = Source, generated = DateTimeOffset.UtcNow,
        frames = Frames.Select(f => new { t_ms = f.TimeMs, dir = f.Direction, raw = Escape(f.Frame.Raw), summary = f.Frame.Summary, fcs_ok = f.Frame.FcsOk })
    }, new JsonSerializerOptions { WriteIndented = true });
    private static string Escape(string s) => s.Replace("\r", "\\r").Replace("\n", "\\n");
}

/// <summary>Offline parser for (a) the SerialTap CSV and (b) Sysinternals Portmon text logs. Never touches a port.</summary>
public static class SerialCaptureParser
{
    private static readonly Regex Portmon = new(@"IRP_MJ_(READ|WRITE).*?Length\s+\d+:\s*((?:[0-9A-Fa-f]{2}\s*)+)", RegexOptions.Compiled);
    private static readonly Regex PmTime = new(@"^\s*\d+\s+(\d+(?:\.\d+)?)\s", RegexOptions.Compiled);
    private static readonly Regex Baud = new(@"SET_BAUD_RATE.*?Rate:\s*(\d+)", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex Line = new(@"SET_LINE_CONTROL.*", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public static CaptureReport Parse(string source, string text)
    {
        var chunks = new List<(double ms, string dir, byte[] bytes)>(); var notes = new List<string>();
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.TrimEnd('\r'); if (line.Length == 0 || line[0] == '#') continue;
            var m = Portmon.Match(line);
            if (m.Success)
            {
                double t = PmTime.Match(line) is { Success: true } tm ? double.Parse(tm.Groups[1].Value, CultureInfo.InvariantCulture) * 1000 : 0;
                chunks.Add((t, m.Groups[1].Value == "WRITE" ? "PC>PLC" : "PLC>PC", Hex(m.Groups[2].Value))); continue;
            }
            var b = Baud.Match(line); if (b.Success) { notes.Add("Baud " + b.Groups[1].Value); continue; }
            var l = Line.Match(line); if (l.Success) { notes.Add(l.Value.Trim()); continue; }
            var parts = line.Split(',', 3);
            if (parts.Length == 3 && double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var ms) && (parts[1] is "PC>PLC" or "PLC>PC"))
                chunks.Add((ms, parts[1], Hex(parts[2])));
        }
        var frames = new List<CapturedFrame>(); var buf = new Dictionary<string, string> { ["PC>PLC"] = "", ["PLC>PC"] = "" }; int garbage = 0, total = 0;
        foreach (var (ms, dir, bytes) in chunks.OrderBy(c => c.ms))
        {
            total += bytes.Length; var (fr, rem, g) = HostLink.SplitFrames(buf[dir] + Encoding.Latin1.GetString(bytes)); buf[dir] = rem; garbage += g;
            foreach (var f in fr) frames.Add(new CapturedFrame(ms, dir, HostLink.Decode(f, dir == "PC>PLC")));
        }
        return new CaptureReport(source, frames, garbage, notes.Distinct().ToList(), total);
    }
    private static byte[] Hex(string s)
    {
        var clean = new string(s.Where(Uri.IsHexDigit).ToArray()); var r = new byte[clean.Length / 2];
        for (int i = 0; i < r.Length; i++) r[i] = byte.Parse(clean.AsSpan(i * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        return r;
    }
}
