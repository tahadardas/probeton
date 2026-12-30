using System.IO.Ports;
using System.Text;
using Propeton.Domain;

namespace Propeton.Infrastructure.Plc;

/// <summary>One request/response exchange. Implementations must never retry on their own.</summary>
public interface ISerialTransport : IAsyncDisposable
{
    Task<string> ExchangeAsync(string commandFrame, TimeSpan timeout, CancellationToken ct = default);
}

/// <summary>Wraps any transport and refuses every frame that is not an approved read command - the last line of defence.</summary>
public sealed class ReadOnlyGuardedTransport : ISerialTransport
{
    private readonly ISerialTransport _inner;
    public int Refused { get; private set; }
    public ReadOnlyGuardedTransport(ISerialTransport inner) => _inner = inner;
    public Task<string> ExchangeAsync(string commandFrame, TimeSpan timeout, CancellationToken ct = default)
    {
        if (!HostLink.IsReadOnlyCommandFrame(commandFrame, out var why)) { Refused++; throw new InvalidOperationException("Blocked by read-only guard: " + why); }
        return _inner.ExchangeAsync(commandFrame, timeout, ct);
    }
    public ValueTask DisposeAsync() => _inner.DisposeAsync();
}


/// <summary>Serialises every exchange: one outstanding frame on the port at any time (single port owner).</summary>
public sealed class SerializedTransport(ISerialTransport inner) : ISerialTransport
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    public async Task<string> ExchangeAsync(string commandFrame, TimeSpan timeout, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try { return await inner.ExchangeAsync(commandFrame, timeout, ct); } finally { _gate.Release(); }
    }
    public ValueTask DisposeAsync() => inner.DisposeAsync();
}

/// <summary>Passes read frames and ONLY those single-word writes that belong to a registered command (address AND value). Everything else is refused.</summary>
public sealed class RegisteredWriteGuardTransport(ISerialTransport inner, IReadOnlySet<(int Word, ushort Value)> allowedWrites, IReadOnlyDictionary<int, (ushort Min, ushort Max)>? ranges = null) : ISerialTransport
{
    public int Refused { get; private set; }
    public int Writes { get; private set; }
    public Task<string> ExchangeAsync(string commandFrame, TimeSpan timeout, CancellationToken ct = default)
    {
        if (HostLink.IsReadOnlyCommandFrame(commandFrame, out _)) return inner.ExchangeAsync(commandFrame, timeout, ct);
        if (HostLink.IsAllowedWriteFrame(commandFrame, allowedWrites, out var why, ranges)) { Writes++; return inner.ExchangeAsync(commandFrame, timeout, ct); }
        Refused++; throw new InvalidOperationException("Blocked by write guard: " + why);
    }
    public ValueTask DisposeAsync() => inner.DisposeAsync();
}

/// <summary>
/// One lost or cut-off reply (noise on the serial cable) is asked again once, READ frames only. A write is never sent twice: its outcome is
/// unknown and it may already have run. No retry while the link is already down, for a hung driver, or for a port that is closed or gone.
/// </summary>
public sealed class ReadRetryTransport(ISerialTransport inner) : ISerialTransport
{
    private int _healthy;   // 1 after a good reply
    public async Task<string> ExchangeAsync(string commandFrame, TimeSpan timeout, CancellationToken ct = default)
    {
        string reply;
        try { reply = await inner.ExchangeAsync(commandFrame, timeout, ct); }
        catch (TimeoutException ex) when (ex is not SerialHungException)
        {
            bool wasHealthy = Interlocked.Exchange(ref _healthy, 0) == 1;
            if (!wasHealthy || !HostLink.IsReadOnlyCommandFrame(commandFrame, out _)) throw;
            reply = await inner.ExchangeAsync(commandFrame, timeout, ct);
        }
        Interlocked.Exchange(ref _healthy, 1);
        return reply;
    }
    public ValueTask DisposeAsync() => inner.DisposeAsync();
}

/// <summary>Evidence that a site engineer approved read-only monitoring. Without it no real serial transport can be created.</summary>
public sealed record ReadOnlyApproval(string Engineer, string ProgramSha256, string FatSatReference, DateTimeOffset ApprovedAt)
{
    public bool IsComplete => !string.IsNullOrWhiteSpace(Engineer) && !string.IsNullOrWhiteSpace(FatSatReference)
        && ProgramSha256 is { Length: 64 } && ProgramSha256.All(Uri.IsHexDigit);
}

public sealed record SerialSettings(string Port, int Baud, char Parity, int DataBits, int StopBits);

/// <summary>A serial driver call that never came back; the port object must be replaced.</summary>
public sealed class SerialHungException(string message) : TimeoutException(message);

/// <summary>
/// Real serial transport. <see cref="CreateLive"/> is what the application uses; <see cref="CreateApprovedReadOnly"/> stays as the strict read-only variant.
/// </summary>
public static class SerialTransportFactory
{
    public static ISerialTransport CreateApprovedReadOnly(SerialSettings s, ReadOnlyApproval approval)
    {
        if (approval is null || !approval.IsComplete)
            throw new InvalidOperationException("Real serial transport refused: a complete ReadOnlyApproval (engineer, program SHA-256, FAT/SAT reference) is required.");
        return new ReadOnlyGuardedTransport(new SerialPortTransport(s));
    }
    /// <summary>Real port, serialised, guarded: reads + registered command writes only.</summary>
    public static ISerialTransport CreateLive(SerialSettings s, IReadOnlySet<(int Word, ushort Value)> allowedWrites)
        => Wrap(new SerialPortTransport(s), allowedWrites);
    public static ISerialTransport Wrap(ISerialTransport raw, IReadOnlySet<(int Word, ushort Value)> allowedWrites)
        => new RegisteredWriteGuardTransport(new SerializedTransport(raw), allowedWrites, allowedWrites.Count > 0 ? RecipeDownloadPlan.GuardRanges : null);
    /// <summary>
    /// Waits for one Host Link reply ending in "*\r", with a limit that holds even when a driver call never returns (seen with USB-serial
    /// adapters: the numbers froze while the link still looked connected). The blocking work runs on a thread that is abandoned on a hang.
    /// </summary>
    public static async Task ReceiveAsync(Func<int> bytesToRead, Func<int> readByte, StringBuilder reply, TimeSpan timeout, CancellationToken ct = default)
    {
        var got = new StringBuilder(); using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct); var token = stop.Token;
        var work = Task.Run(async () =>
        {
            var end = DateTime.UtcNow + timeout;
            while (DateTime.UtcNow < end)
            {
                token.ThrowIfCancellationRequested();
                while (bytesToRead() > 0)
                {
                    int b = readByte(); token.ThrowIfCancellationRequested();
                    lock (got) { got.Append((char)b); if (got.Length >= 2 && got[^1] == '\r' && got[^2] == '*') return true; }
                }
                await Task.Delay(5, token).ConfigureAwait(false);
            }
            return false;
        });
        try
        {
            if (!await work.WaitAsync(timeout + TimeSpan.FromSeconds(1), ct).ConfigureAwait(false))
                throw new TimeoutException("No complete response within " + timeout.TotalMilliseconds + " ms; the command may or may not have reached the PLC.");
        }
        catch (TimeoutException) when (!work.IsCompleted)
        {
            stop.Cancel();
            throw new SerialHungException("The serial driver did not return while reading; the command may or may not have reached the PLC.");
        }
        finally { lock (got) reply.Append(got); }
    }
    private sealed class SerialPortTransport : ISerialTransport
    {
        private SerialPort _port; private readonly SerialSettings _s;
        private int _fails, _total; private DateTime _lastGoodUtc = DateTime.MinValue, _outageStartUtc, _lastReopenUtc = DateTime.MinValue; private string _lastFailKind = "";
        private const int ReopenAfterFails = 3;
        private volatile bool _disposed;   // a read still queued behind a disconnect must not reopen the port and keep it busy
        private static SerialPort Make(SerialSettings s)
        {
            var parity = s.Parity switch { 'E' => Parity.Even, 'O' => Parity.Odd, _ => Parity.None };
            var stop = s.StopBits == 2 ? StopBits.Two : StopBits.One;
            return new SerialPort(s.Port, s.Baud, parity, s.DataBits, stop) { Handshake = Handshake.None, DtrEnable = false, RtsEnable = false, Encoding = Encoding.ASCII, ReadTimeout = 200, WriteTimeout = 500 };
        }
        public SerialPortTransport(SerialSettings s)
        {
            _s = s; _port = Make(s);
            SerialDiag.Log("TRANSPORT_CREATED", new Dictionary<string, object?> { ["port"] = s.Port, ["baud"] = s.Baud, ["parity"] = s.Parity.ToString(), ["data"] = s.DataBits, ["stop"] = s.StopBits });
        }
        private Dictionary<string, object?> State(bool hung = false)
        {
            var d = new Dictionary<string, object?>();
            if (hung) d["driver"] = "hung";   // asking a hung port anything could block as well
            else try { d["isOpen"] = _port.IsOpen; if (_port.IsOpen) { d["bytesToRead"] = _port.BytesToRead; d["cts"] = _port.CtsHolding; d["dsr"] = _port.DsrHolding; d["cd"] = _port.CDHolding; } } catch (Exception ex) { d["stateError"] = ex.GetType().Name + ": " + ex.Message; }
            d["consecutiveFails"] = _fails; d["totalExchanges"] = _total;
            d["secSinceLastGood"] = _lastGoodUtc == DateTime.MinValue ? null : Math.Round((DateTime.UtcNow - _lastGoodUtc).TotalSeconds, 1);
            return d;
        }
        private void Fail(string frame, string rx, TimeSpan timeout, double ms, Exception ex)
        {
            if (_fails == 0) _outageStartUtc = DateTime.UtcNow;
            _fails++;
            bool hung = ex is SerialHungException;
            if (hung) { _fails = Math.Max(_fails, ReopenAfterFails); _lastReopenUtc = DateTime.MinValue; }   // replace the port before the next exchange
            // full record for the first failure of an outage, then 2nd/3rd, then every 20th (keeps the file small during long outages)
            if (hung || _fails <= 3 || _fails % 20 == 0)
            {
                var d = State(hung); d["frame"] = SerialDiag.Head(frame); d["timeoutMs"] = timeout.TotalMilliseconds; d["elapsedMs"] = Math.Round(ms);
                d["exception"] = ex.GetType().Name; d["message"] = ex.Message; d["hresult"] = "0x" + ex.HResult.ToString("X8"); d["rxPartialHex"] = rx.Length == 0 ? "" : SerialDiag.Hex(rx);
                SerialDiag.Log(hung ? "READ_HUNG" : _fails == 1 ? "OUTAGE_START" : "EXCHANGE_FAIL", d);
            }
            _lastFailKind = ex.GetType().Name;
        }
        private async Task TryReopenAsync()
        {
            if ((DateTime.UtcNow - _lastReopenUtc).TotalSeconds < 5) return; _lastReopenUtc = DateTime.UtcNow;
            var old = _port; bool closed = false;
            try { var t = Task.Run(() => { try { if (old.IsOpen) old.Close(); } catch { } try { old.Dispose(); } catch { } }); closed = await Task.WhenAny(t, Task.Delay(1500)).ConfigureAwait(false) == t; } catch { }
            SerialDiag.Log("REOPEN_ATTEMPT", new Dictionary<string, object?> { ["oldClosedInTime"] = closed, ["consecutiveFails"] = _fails, ["lastFail"] = _lastFailKind });
            _port = Make(_s); // the next exchange opens it; if the driver still holds the old handle the open error is logged as an OPEN_FAIL
        }
        public async Task<string> ExchangeAsync(string frame, TimeSpan timeout, CancellationToken ct = default)
        {
            var bytes = OmronHostLinkCodec.ToAsciiBytes(frame); var sw = System.Diagnostics.Stopwatch.StartNew(); _total++;
            if (_fails >= ReopenAfterFails) await TryReopenAsync().ConfigureAwait(false);
            var port = _port; var sb = new StringBuilder();
            try
            {
                // Blocking driver calls never run on the caller (UI) thread: a stalled USB-serial driver froze the whole window (seen live 2026-11-09).
                await Task.Run(() =>
                {
                    ObjectDisposedException.ThrowIf(_disposed, this);
                    if (!port.IsOpen)
                    {
                        try { port.Open(); SerialDiag.Log("PORT_OPENED", new Dictionary<string, object?> { ["port"] = _s.Port, ["afterFails"] = _fails }); }
                        catch (Exception ox) { SerialDiag.Log("OPEN_FAIL", new Dictionary<string, object?> { ["exception"] = ox.GetType().Name, ["message"] = ox.Message, ["hresult"] = "0x" + ox.HResult.ToString("X8"), ["consecutiveFails"] = _fails }); throw; }
                    }
                    if (_disposed) { port.Dispose(); ObjectDisposedException.ThrowIf(true, this); }   // disconnected while it was opening
                    port.DiscardInBuffer(); port.Write(bytes, 0, bytes.Length);
                }, ct).WaitAsync(timeout + TimeSpan.FromSeconds(2), ct).ConfigureAwait(false);
                await ReceiveAsync(() => port.BytesToRead, port.ReadByte, sb, timeout, ct).ConfigureAwait(false);
                Good(sw.Elapsed.TotalMilliseconds); return sb.ToString();
            }
            catch (OperationCanceledException) { throw; }
            catch (ObjectDisposedException) when (_disposed) { throw; }
            catch (Exception ex) { Fail(frame, sb.ToString(), timeout, sw.Elapsed.TotalMilliseconds, ex); throw; }
        }
        private void Good(double ms)
        {
            if (_fails > 0)
                SerialDiag.Log("OUTAGE_END", new Dictionary<string, object?> { ["failedExchanges"] = _fails, ["outageSec"] = Math.Round((DateTime.UtcNow - _outageStartUtc).TotalSeconds, 1), ["lastFail"] = _lastFailKind });
            else if (ms > 600) SerialDiag.Log("SLOW_EXCHANGE", new Dictionary<string, object?> { ["elapsedMs"] = Math.Round(ms) });
            _fails = 0; _lastGoodUtc = DateTime.UtcNow;
        }
        public async ValueTask DisposeAsync()
        {
            _disposed = true;
            var p = _port; var t = Task.Run(() => { try { p.Dispose(); } catch { } });
            bool ok = await Task.WhenAny(t, Task.Delay(1500)).ConfigureAwait(false) == t; // never block the caller on a stuck driver
            SerialDiag.Log("TRANSPORT_DISPOSED", new Dictionary<string, object?> { ["closedInTime"] = ok, ["consecutiveFails"] = _fails });
        }
    }
}

/// <summary>Read-only tag reader over Host Link. Failure never auto-retries; stale values are labelled <see cref="SignalQuality.Stale"/>.</summary>
public sealed class HostLinkTagReader : ITagReader
{
    private readonly ISerialTransport _t; private readonly TagCatalog _catalog; private readonly int _unit; private readonly TimeSpan _timeout;
    private readonly Dictionary<string, TagValue> _last = new(StringComparer.OrdinalIgnoreCase);
    public PlcMode Mode => PlcMode.ReadOnly;
    public int Exchanges { get; private set; }
    public string? LastError { get; private set; }
    /// <summary>The port's settings, only to estimate how long the bytes spend on the wire. Null: unknown, so no estimate.</summary>
    public SerialSettings? Serial { get; init; }

    /// <summary>Theoretical time of this many characters on the line (start + data + parity + stop bits); null when it cannot be known.</summary>
    public static double? WireMs(int bytes, SerialSettings? s) =>
        s is null || s.Baud <= 0 || s.DataBits <= 0 || bytes < 0 ? null
            : bytes * (1 + s.DataBits + (s.Parity is 'E' or 'O' ? 1 : 0) + (s.StopBits == 2 ? 2 : 1)) * 1000.0 / s.Baud;

    public HostLinkTagReader(ISerialTransport transport, TagCatalog catalog, int unit, TimeSpan timeout)
    {
        _t = transport is ReadOnlyGuardedTransport ? transport : new ReadOnlyGuardedTransport(transport);
        _catalog = catalog; _unit = unit; _timeout = timeout;
    }

    public async Task<IReadOnlyDictionary<string, TagValue>> ReadAsync(IReadOnlyCollection<string> tagNames, CancellationToken ct = default)
    {
        var result = new Dictionary<string, TagValue>(StringComparer.OrdinalIgnoreCase); var cache = new Dictionary<(HostLinkArea, int), ushort>();
        var failed = new Dictionary<(HostLinkArea, int), Exception>();
        await PrefetchAsync(tagNames, cache, failed, ct);
        foreach (var name in tagNames)
        {
            var tag = _catalog.Get(name); var now = DateTimeOffset.UtcNow;
            HostLinkArea? area = tag.Address.Area switch { PlcArea.Cio => HostLinkArea.Cio, PlcArea.Dm => HostLinkArea.Dm, _ => null };
            if (area is null) { result[name] = new TagValue(name, 0, SignalQuality.Unverified, now); continue; }
            try
            {
                var words = new ushort[tag.WordCount];
                for (int i = 0; i < words.Length; i++) words[i] = await ReadWordAsync(area.Value, tag.Address.Word + i, cache, failed, ct);
                long v = tag.IsBcd ? words[0] : words.Length == 2 ? words[0] | ((long)words[1] << 16) : words[0];
                if (tag.Address.IsBit) v = (words[0] >> tag.Address.Bit) & 1;
                result[name] = _last[name] = new TagValue(name, v, SignalQuality.Fresh, now); LastError = null;
            }
            catch (Exception ex) when (ex is HostLinkException or TimeoutException or IOException or InvalidOperationException or UnauthorizedAccessException)
            {
                LastError = ex.Message; // no retry here: the caller decides, and a timed-out command is treated as "outcome unknown"
                result[name] = _last.TryGetValue(name, out var old) ? old with { Quality = SignalQuality.Stale } : new TagValue(name, 0, SignalQuality.Unverified, now);
            }
        }
        return result;
    }

    /// <summary>Read-only raw block (RR/RD) outside the catalog, e.g. the analog unit words CIO 2000-2009. One frame per call.</summary>
    public async Task<IReadOnlyList<ushort>> ReadRawAsync(HostLinkArea area, int start, int count, CancellationToken ct = default)
    {
        string cmd = HostLink.BuildRead(_unit, area, start, count); Exchanges++;
        string rsp = await _t.ExchangeAsync(cmd, _timeout, ct);
        return HostLink.ParseReadResponse(rsp, _unit, cmd.Substring(3, 2), count);
    }

    /// <summary>Max words per RD frame we use (protocol limit is <see cref="HostLink.MaxWords"/>; keep a margin under the 131-char frame limit).</summary>
    private const int BlockWords = 28;
    /// <summary>Two needed words closer than this are read in one frame (reading a few extra words is cheaper than another round trip).</summary>
    public const int MergeGap = 14;

    /// <summary>Reads every needed word with as few RD frames as possible (read-only). Failures are remembered per word, never retried word-by-word.</summary>
    private async Task PrefetchAsync(IReadOnlyCollection<string> tagNames, Dictionary<(HostLinkArea, int), ushort> cache, Dictionary<(HostLinkArea, int), Exception> failed, CancellationToken ct)
    {
        var need = new SortedSet<(int Area, int Word)>();
        foreach (var name in tagNames)
        {
            var tag = _catalog.Get(name);
            HostLinkArea? a = tag.Address.Area switch { PlcArea.Cio => HostLinkArea.Cio, PlcArea.Dm => HostLinkArea.Dm, _ => null };
            if (a is null) continue;
            for (int i = 0; i < tag.WordCount; i++) need.Add(((int)a.Value, tag.Address.Word + i));
        }
        var list = need.ToList(); int k = 0;
        while (k < list.Count)
        {
            var area = (HostLinkArea)list[k].Area; int start = list[k].Word, last = start; k++;
            while (k < list.Count && list[k].Area == (int)area && list[k].Word - last <= MergeGap && list[k].Word - start + 1 <= BlockWords) { last = list[k].Word; k++; }
            int count = last - start + 1;
            try
            {
                string cmd = HostLink.BuildRead(_unit, area, start, count); Exchanges++;
                long sent = Propeton.Infrastructure.Diagnostics.PerfStats.Now; Propeton.Infrastructure.Diagnostics.PerfStats.Frame();
                string rsp = await _t.ExchangeAsync(cmd, _timeout, ct);
                double rtt = Propeton.Infrastructure.Diagnostics.PerfStats.MsSince(sent); Propeton.Infrastructure.Diagnostics.PerfStats.Add(Propeton.Infrastructure.Diagnostics.PerfStats.RoundTrip, rtt);
                // what is left after the line's own time is the PLC's; without the port settings, or if it comes out negative, nothing is claimed
                if (WireMs(cmd.Length + rsp.Length, Serial) is { } wire && rtt >= wire) Propeton.Infrastructure.Diagnostics.PerfStats.Add(Propeton.Infrastructure.Diagnostics.PerfStats.PlcResponse, rtt - wire);
                var w = HostLink.ParseReadResponse(rsp, _unit, cmd.Substring(3, 2), count);
                for (int i = 0; i < count; i++) cache[(area, start + i)] = w[i];
            }
            catch (Exception ex) when (ex is HostLinkException or TimeoutException or IOException or InvalidOperationException or UnauthorizedAccessException or ArgumentOutOfRangeException)
            { if (ex is TimeoutException) Propeton.Infrastructure.Diagnostics.PerfStats.Timeout();
                for (int i = 0; i < count; i++) failed[(area, start + i)] = ex;
            }
        }
    }

    private Task<ushort> ReadWordAsync(HostLinkArea area, int word, Dictionary<(HostLinkArea, int), ushort> cache, Dictionary<(HostLinkArea, int), Exception> failed, CancellationToken ct)
    {
        if (cache.TryGetValue((area, word), out var c)) return Task.FromResult(c);
        if (failed.TryGetValue((area, word), out var ex)) throw ex;
        throw new InvalidOperationException($"word {area}:{word} was not prefetched");
    }
}
