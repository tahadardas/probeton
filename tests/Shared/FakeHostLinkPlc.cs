using System.Globalization;
using System.Text;
using Propeton.Infrastructure.Plc;

namespace Propeton.TestSupport;

/// <summary>TEST-ONLY wire-level stand-in for the PLC's serial port (not part of the application). Speaks RR/RD/WD frames with real FCS.</summary>
public sealed class FakeHostLinkPlc : ISerialTransport
{
    public readonly Dictionary<int, ushort> Dm = new();
    public readonly Dictionary<int, ushort> Cio = new();
    public readonly List<string> Frames = new();
    public bool Silent, TimeoutOnWrite, AckStart = true;
    public bool LoseWriteReply;   // the PLC takes the value, the answer never arrives
    /// <summary>Emulates the ladder reset (MAIN#47): D578=1 (MURTRES) clears 59.00-59.04.</summary>
    public bool ResetClears;
    public string WriteEndCode = "00";
    public int WriteCount => Frames.Count(f => f.Length > 5 && f.Substring(3, 2) == "WD");

    /// <summary>Slows down writes only, so a test can look at the program while a recipe download is still in flight.</summary>
    public int WriteDelayMs;
    public async Task<string> ExchangeAsync(string frame, TimeSpan timeout, CancellationToken ct = default)
    {
        if (WriteDelayMs > 0 && frame.Substring(3, 2) == "WD") await Task.Delay(WriteDelayMs, ct);
        return await Answer(frame);
    }
    private Task<string> Answer(string frame)
    {
        Frames.Add(frame);
        if (Silent) throw new TimeoutException("fake PLC: no response");
        int unit = int.Parse(frame.AsSpan(1, 2), NumberStyles.Integer, CultureInfo.InvariantCulture); string h = frame.Substring(3, 2);
        int start = int.Parse(frame.AsSpan(5, 4), NumberStyles.Integer, CultureInfo.InvariantCulture);
        if (h is "RD" or "RR")
        {
            int n = int.Parse(frame.AsSpan(9, 4), NumberStyles.Integer, CultureInfo.InvariantCulture); var mem = h == "RD" ? Dm : Cio; var sb = new StringBuilder("00");
            for (int i = 0; i < n; i++) sb.Append((mem.TryGetValue(start + i, out var v) ? v : (ushort)0).ToString("X4", CultureInfo.InvariantCulture));
            return Resp(unit, h, sb.ToString());
        }
        if (h == "WD")
        {
            if (TimeoutOnWrite) throw new TimeoutException("fake PLC: write sent, no response");
            if (WriteEndCode == "00")
            {
                ushort val = ushort.Parse(frame.AsSpan(9, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture); Dm[start] = val;
                if (LoseWriteReply) throw new TimeoutException("fake PLC: written, reply lost");
                if (start == 578 && val == 1 && ResetClears) Cio[59] = (ushort)(Cio.GetValueOrDefault(59) & ~0b11111);
                if (start == 576 && val == 1 && AckStart) Cio[59] = (ushort)(Cio.GetValueOrDefault(59) | 0b0110); // MSTART (59.01) + MPLCBAS (59.02)
            }
            return Resp(unit, "WD", WriteEndCode);
        }
        return Resp(unit, h, "16");
    }
    private static Task<string> Resp(int unit, string h, string body) => Task.FromResult(OmronHostLinkCodec.AddFcs($"@{unit:00}{h}{body}"));
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
