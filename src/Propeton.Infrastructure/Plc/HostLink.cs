using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Propeton.Infrastructure.Plc;

/// <summary>Host Link (C-mode) read-only memory areas: RR=CIO, RL=LR, RH=HR, RD=DM.</summary>
public enum HostLinkArea { Cio, Lr, Hr, Dm }

public enum HostLinkFrameKind { Command, Response, Unknown }

/// <summary>One decoded frame. For commands: Header/Unit/Start/Count. For responses: Header/Unit/EndCode/Words.</summary>
public sealed record HostLinkFrame(HostLinkFrameKind Kind, string Raw, int Unit, string Header, bool FcsOk, int Start, int Count,
    string EndCode, IReadOnlyList<ushort> Words, string Problem)
{
    public bool IsReadCommand => Kind == HostLinkFrameKind.Command && HostLink.ReadHeaders.Contains(Header);
    public string Summary => Kind switch
    {
        HostLinkFrameKind.Command => $"CMD {Header} unit={Unit:00} start={Start} count={Count}",
        HostLinkFrameKind.Response => $"RSP {Header} unit={Unit:00} end={EndCode} ({HostLink.DescribeEndCode(EndCode)}) words={Words.Count}",
        _ => "UNKNOWN: " + Problem
    };
}

/// <summary>
/// OMRON Host Link C-mode codec, READ commands only. There is deliberately no builder for any write/control command.
/// STATUS: based on the published Host Link frame layout; NOT yet confirmed against a real capture of the legacy program
/// (see docs/HOSTLINK_READONLY_GATEWAY_AR.md). Never treat this as proof that probeton.exe uses Host Link.
/// </summary>
public static class HostLink
{
    public static readonly HashSet<string> ReadHeaders = new() { "RR", "RL", "RH", "RD" };
    public const int MaxWords = 30;

    private static string Header(HostLinkArea a) => a switch { HostLinkArea.Cio => "RR", HostLinkArea.Lr => "RL", HostLinkArea.Hr => "RH", _ => "RD" };
    public static HostLinkArea? AreaOf(string header) => header switch { "RR" => HostLinkArea.Cio, "RL" => HostLinkArea.Lr, "RH" => HostLinkArea.Hr, "RD" => HostLinkArea.Dm, _ => null };

    public static string BuildRead(int unit, HostLinkArea area, int start, int words)
    {
        if (unit is < 0 or > 31) throw new ArgumentOutOfRangeException(nameof(unit));
        if (start is < 0 or > 9999) throw new ArgumentOutOfRangeException(nameof(start));
        if (words is < 1 or > MaxWords || start + words > 10000) throw new ArgumentOutOfRangeException(nameof(words));
        return OmronHostLinkCodec.AddFcs($"@{unit:00}{Header(area)}{start:0000}{words:0000}");
    }


    /// <summary>Single-word DM write (WD). Only <see cref="IsAllowedWriteFrame"/>-approved frames may ever be sent.</summary>
    public static string BuildWriteDm(int unit, int start, ushort word)
    {
        if (unit is < 0 or > 31) throw new ArgumentOutOfRangeException(nameof(unit));
        if (start is < 0 or > 9999) throw new ArgumentOutOfRangeException(nameof(start));
        return OmronHostLinkCodec.AddFcs($"@{unit:00}WD{start:0000}{word:X4}");
    }

    /// <summary>A write frame is allowed only if it is exactly one DM word AND that (word,value) pair belongs to a registered command.</summary>
    public static bool IsAllowedWriteFrame(string frame, IReadOnlySet<(int Word, ushort Value)> allowed, out string reason, IReadOnlyDictionary<int, (ushort Min, ushort Max)>? ranges = null)
    {
        reason = "";
        if (string.IsNullOrEmpty(frame) || frame.Length != 17 || frame[0] != '@') { reason = "not a single-word WD frame"; return false; }
        if (!OmronHostLinkCodec.VerifyFcs(frame)) { reason = "bad framing or FCS"; return false; }
        if (frame.Substring(3, 2) != "WD") { reason = "not a WD frame"; return false; }
        if (!int.TryParse(frame.AsSpan(5, 4), NumberStyles.Integer, CultureInfo.InvariantCulture, out var start)
            || !ushort.TryParse(frame.AsSpan(9, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var value)) { reason = "unparsable WD frame"; return false; }
        if (ranges is not null && ranges.TryGetValue(start, out var rg) && value >= rg.Min && value <= rg.Max) return true;
        if (!allowed.Contains((start, value))) { reason = $"write D{start}={value} is not a registered command"; return false; }
        return true;
    }

    public static void ParseWriteResponse(string frame, int expectedUnit)
    {
        var f = Decode(frame, false);
        if (f.Kind != HostLinkFrameKind.Response) throw new HostLinkException("malformed write response: " + f.Problem);
        if (!f.FcsOk) throw new HostLinkException("write response FCS mismatch");
        if (f.Header == "IC") throw new HostLinkException("PLC replied IC (undefined command)");
        if (f.Unit != expectedUnit || f.Header != "WD") throw new HostLinkException($"response for unit {f.Unit:00}/{f.Header}, expected {expectedUnit:00}/WD");
        if (f.EndCode != "00") throw new HostLinkException($"write refused, end code {f.EndCode}: {DescribeEndCode(f.EndCode)}");
    }

    /// <summary>The gate every outgoing frame must pass. Anything that is not RR/RL/RH/RD is refused, regardless of caller.</summary>
    public static bool IsReadOnlyCommandFrame(string frame, out string reason)
    {
        reason = "";
        if (string.IsNullOrEmpty(frame) || frame.Length < 9 || frame[0] != '@') { reason = "not a Host Link frame"; return false; }
        if (!OmronHostLinkCodec.VerifyFcs(frame)) { reason = "bad framing or FCS"; return false; }
        var h = frame.Substring(3, 2);
        if (!ReadHeaders.Contains(h)) { reason = $"command '{h}' is not an approved read command"; return false; }
        if (frame.Length != 1 + 2 + 2 + 4 + 4 + 2 + 2) { reason = "unexpected read-frame length"; return false; }
        return true;
    }

    public static HostLinkFrame Decode(string frame, bool? fromPc = null)
    {
        HostLinkFrame Bad(string why) => new(HostLinkFrameKind.Unknown, frame, -1, "", false, 0, 0, "", Array.Empty<ushort>(), why);
        if (string.IsNullOrEmpty(frame) || frame[0] != '@' || !frame.EndsWith("*\r", StringComparison.Ordinal) || frame.Length < 9) return Bad("framing");
        bool fcs = OmronHostLinkCodec.VerifyFcs(frame);
        if (!int.TryParse(frame.AsSpan(1, 2), NumberStyles.Integer, CultureInfo.InvariantCulture, out var unit)) return Bad("unit");
        string header = frame.Substring(3, 2);
        string body = frame[5..^4]; // between header and FCS
        bool looksCommand = fromPc ?? (ReadHeaders.Contains(header) && body.Length == 8);
        if (looksCommand && body.Length >= 8 && int.TryParse(body.AsSpan(0, 4), NumberStyles.Integer, CultureInfo.InvariantCulture, out var s) && int.TryParse(body.AsSpan(4, 4), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n))
            return new(HostLinkFrameKind.Command, frame, unit, header, fcs, s, n, "", Array.Empty<ushort>(), "");
        if (body.Length < 2) return header == "IC" ? new(HostLinkFrameKind.Response, frame, unit, header, fcs, 0, 0, "IC", Array.Empty<ushort>(), "") : Bad("short response");
        string end = body[..2]; string data = body[2..];
        var words = new List<ushort>();
        if (end == "00" && data.Length % 4 == 0)
            for (int i = 0; i < data.Length; i += 4)
            { if (!ushort.TryParse(data.AsSpan(i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var w)) return Bad("data not hex"); words.Add(w); }
        return new(HostLinkFrameKind.Response, frame, unit, header, fcs, 0, 0, end, words, "");
    }

    /// <summary>Parses a response; throws <see cref="HostLinkException"/> for any anomaly (never guesses).</summary>
    public static IReadOnlyList<ushort> ParseReadResponse(string frame, int expectedUnit, string expectedHeader, int expectedWords)
    {
        var f = Decode(frame, false);
        if (f.Kind != HostLinkFrameKind.Response) throw new HostLinkException("malformed response: " + f.Problem);
        if (!f.FcsOk) throw new HostLinkException("response FCS mismatch");
        if (f.Header == "IC") throw new HostLinkException("PLC replied IC (undefined command)");
        if (f.Unit != expectedUnit || f.Header != expectedHeader) throw new HostLinkException($"response for unit {f.Unit:00}/{f.Header}, expected {expectedUnit:00}/{expectedHeader}");
        if (f.EndCode != "00") throw new HostLinkException($"end code {f.EndCode}: {DescribeEndCode(f.EndCode)}");
        if (f.Words.Count != expectedWords) throw new HostLinkException($"got {f.Words.Count} words, expected {expectedWords}");
        return f.Words;
    }

    /// <summary>Splits a byte-stream (as text) into frames: '@' ... '*' CR. Bytes before the first '@' are returned as garbage.</summary>
    public static (IReadOnlyList<string> Frames, string Remainder, int GarbageChars) SplitFrames(string stream)
    {
        var frames = new List<string>(); int garbage = 0; var sb = new StringBuilder(); bool inFrame = false;
        foreach (var c in stream)
        {
            if (!inFrame) { if (c == '@') { inFrame = true; sb.Append(c); } else garbage++; continue; }
            if (c == '@' && sb.Length > 0 && sb[^1] != '*') { garbage += sb.Length; sb.Clear(); }
            sb.Append(c);
            if (c == '\r' && sb.Length >= 2 && sb[^2] == '*') { frames.Add(sb.ToString()); sb.Clear(); inFrame = false; }
        }
        return (frames, sb.ToString(), garbage);
    }

    // Names per the OMRON Host Link manual (from memory of the published table - verify against the manual before relying on wording).
    public static string DescribeEndCode(string code) => code switch
    {
        "00" => "normal", "01" => "not executable in RUN mode", "02" => "not executable in MONITOR mode", "03" => "UM write-protected",
        "04" => "address over (out of range)", "0B" => "not executable in PROGRAM mode", "13" => "FCS error", "14" => "format error",
        "15" => "entry number data error", "16" => "command not supported", "18" => "frame length error", "19" => "not executable",
        "20" => "could not read", "21" => "not executable (write protected)", "22" => "not executable (memory protected)", "23" => "write protected",
        "A3" => "aborted: FCS error in transmit data", "A4" => "aborted: format error in transmit data", "A5" => "aborted: entry number error in transmit data",
        "A8" => "aborted: frame length error in transmit data", _ => "unknown end code"
    };
}

public sealed class HostLinkException : Exception { public HostLinkException(string m) : base(m) { } }
