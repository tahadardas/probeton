using System.IO;
using System.IO.Ports;
using System.Text;

namespace Propeton.Infrastructure.Plc;

public enum PortProbe { PlcAnswers, NoReply, WrongReply, Busy, CannotOpen }
public sealed record PortProbeResult(string Port, PortProbe Result, string Detail, int? D576 = null);

/// <summary>
/// Finds the COM port the PLC is on: opens each port with the FIXED PLC parameters (19200/E/7/2, unit 0) and reads one word (D576) with FCS + end-code check.
/// Read-only: nothing is ever written. A port counts only if the PLC itself answers correctly.
/// </summary>
public static class PortScanner
{
    public const int Baud = 19200, DataBits = 7;

    public static IReadOnlyList<string> ListPorts()
    {
        try { return SerialPort.GetPortNames().Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(p => int.TryParse(p.AsSpan(3), out var n) ? n : 999).ThenBy(p => p).ToList(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { return Array.Empty<string>(); }
    }

    public static async Task<PortProbeResult> ProbeAsync(string port, int unit = 0, int timeoutMs = 700, CancellationToken ct = default)
    {
        var work = Task.Run(() => ProbeCore(port, unit, timeoutMs, ct), ct);
        var done = await Task.WhenAny(work, Task.Delay(timeoutMs * 4 + 2500, ct));
        if (done != work) return new(port, PortProbe.CannotOpen, "المنفذ لا يستجيب لعملية الفتح (قد يكون Bluetooth أو محوّلاً معلّقاً).");
        return await work;
    }

    private static PortProbeResult ProbeCore(string port, int unit, int timeoutMs, CancellationToken ct)
    {
        SerialPort sp;
        try
        {
            sp = new SerialPort(port, Baud, Parity.Even, DataBits, StopBits.Two) { Handshake = Handshake.None, DtrEnable = false, RtsEnable = false, Encoding = Encoding.ASCII, ReadTimeout = 200, WriteTimeout = 500 };
            sp.Open();
        }
        catch (UnauthorizedAccessException) { return new(port, PortProbe.Busy, "المنفذ مشغول ببرنامج آخر (Probeton القديم / CX-Programmer / نسخة أخرى)."); }
        catch (Exception ex) when (ex is IOException or ArgumentException or InvalidOperationException) { return new(port, PortProbe.CannotOpen, "تعذر فتح المنفذ: " + ex.Message); }
        try
        {
            string last = "";
            for (int attempt = 0; attempt < 2; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                string cmd = HostLink.BuildRead(unit, HostLinkArea.Dm, 576, 1);
                sp.DiscardInBuffer(); var bytes = OmronHostLinkCodec.ToAsciiBytes(cmd); sp.Write(bytes, 0, bytes.Length);
                var sb = new StringBuilder(); var end = DateTime.UtcNow.AddMilliseconds(timeoutMs);
                while (DateTime.UtcNow < end)
                {
                    while (sp.BytesToRead > 0) { sb.Append((char)sp.ReadByte()); if (sb.Length >= 2 && sb[^1] == '\r' && sb[^2] == '*') goto got; }
                    Thread.Sleep(5);
                }
                last = sb.Length > 0 ? sb.ToString() : "";
                if (sb.Length > 0) return new(port, PortProbe.WrongReply, "ردّ شيء غير مكتمل/غير مفهوم — غالباً جهاز آخر أو إعدادات مختلفة.");
                continue;
            got:
                string rsp = sb.ToString();
                try { var w = HostLink.ParseReadResponse(rsp, unit, "RD", 1); return new(port, PortProbe.PlcAnswers, $"الـPLC يردّ بشكل صحيح (D576={w[0]})", w[0]); }
                catch (HostLinkException ex) { return new(port, PortProbe.WrongReply, PlcErrorTranslator.Short(ex.Message)); }
            }
            _ = last;
            return new(port, PortProbe.NoReply, "المنفذ يُفتح لكن لا ردّ (لا يوجد PLC عليه).");
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or InvalidOperationException or UnauthorizedAccessException)
        { return new(port, PortProbe.CannotOpen, "خطأ أثناء الفحص: " + ex.Message); }
        finally { try { sp.Dispose(); } catch (IOException) { } }
    }

    /// <summary>Probes every port in turn; reports each result as it completes.</summary>
    public static async Task<IReadOnlyList<PortProbeResult>> ScanAsync(IProgress<PortProbeResult>? progress = null, int unit = 0, CancellationToken ct = default)
    {
        var all = new List<PortProbeResult>();
        foreach (var p in ListPorts()) { var r = await ProbeAsync(p, unit, 700, ct); all.Add(r); progress?.Report(r); }
        return all;
    }
}
