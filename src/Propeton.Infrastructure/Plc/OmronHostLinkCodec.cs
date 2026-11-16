using System.Globalization;
using System.Text;

namespace Propeton.Infrastructure.Plc;

/// <summary>
/// Pure offline codec. No serial writing. DO NOT conflate protocol support with
/// proof of the legacy Probeton transport, address space, or operational safety.
/// </summary>
public static class OmronHostLinkCodec
{
    public static string AddFcs(string body)
    {
        if (string.IsNullOrEmpty(body) || body[0] != '@')
            throw new ArgumentException("Host Link body must begin with @", nameof(body));
        var fcs = CalculateFcs(body);
        return body + fcs.ToString("X2", CultureInfo.InvariantCulture) + "*\r";
    }

    public static byte CalculateFcs(string body)
    {
        byte xor = 0;
        foreach (char c in body)
        {
            if (c > 127) throw new ArgumentException("Only ASCII frames are supported");
            xor ^= (byte)c;
        }
        return xor;
    }

    public static bool VerifyFcs(string frame)
    {
        if (string.IsNullOrEmpty(frame) || !frame.StartsWith('@') || !frame.EndsWith("*\r", StringComparison.Ordinal))
            return false;
        string bodyPlusFcs = frame[..^2];
        if (bodyPlusFcs.Length < 5) return false;
        string hex = bodyPlusFcs[^2..];
        if (!byte.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var expected))
            return false;
        try { return CalculateFcs(bodyPlusFcs[..^2]) == expected; }
        catch (ArgumentException) { return false; }
    }

    public static string BuildDmReadFrame(int station, int start, int words)
    {
        if (station is < 0 or > 31 || start is < 0 or > 9999 || words is < 1 or > 30 || start + words > 10000)
            throw new ArgumentOutOfRangeException(nameof(words), "Unverified sample only; validate target and limits first");
        return AddFcs($"@{station:00}RD{start:0000}{words:0000}");
    }

    public static byte[] ToAsciiBytes(string frame) => Encoding.ASCII.GetBytes(frame);
}
