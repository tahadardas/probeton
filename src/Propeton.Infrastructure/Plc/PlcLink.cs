using System.Diagnostics;
using Propeton.Domain;

namespace Propeton.Infrastructure.Plc;

public sealed record ConnectionTestResult(bool Ok, string Detail, long ElapsedMs, int? Word);

/// <summary>Sends exactly one registered command as one DM word write. Never retries; a timeout surfaces as TimeoutException (outcome unknown).</summary>
public sealed class HostLinkCommandExecutor(ISerialTransport transport, TagCatalog catalog, int unit, TimeSpan timeout, bool writesAllowed = true) : IPlcCommandExecutor
{
    public PlcMode Mode => writesAllowed ? PlcMode.Commissioned : PlcMode.ReadOnly;
    public async Task SendAsync(PlcCommandDefinition command, CancellationToken ct = default)
    {
        var tag = catalog.Get(command.TagName);
        if (tag.Address.Area != PlcArea.Dm || tag.Address.IsBit) throw new InvalidOperationException($"{command.TagName} is not a DM word; unsupported command target");
        if (command.Value is < 0 or > ushort.MaxValue) throw new InvalidOperationException("command value out of range");
        string frame = HostLink.BuildWriteDm(unit, tag.Address.Word, (ushort)command.Value);
        string rsp = await transport.ExchangeAsync(frame, timeout, ct);
        HostLink.ParseWriteResponse(rsp, unit);
    }
}

/// <summary>One real Host Link session over a serial port: reader, command executor and a connection test. No simulator involved.</summary>
public sealed class PlcLink : IAsyncDisposable
{
    private readonly ISerialTransport _transport; private readonly int _unit; private readonly TimeSpan _timeout;
    public SerialSettings Serial { get; }
    public bool WritesAllowed { get; }
    public HostLinkTagReader Reader { get; }
    public HostLinkCommandExecutor Executor { get; }

    /// <summary>The ONLY writes this session can ever perform: (DM word, value) pairs of registered, non-out-of-service commands.</summary>
    public static IReadOnlySet<(int Word, ushort Value)> AllowedWrites(CommandRegistry registry, TagCatalog catalog)
    {
        var set = new HashSet<(int, ushort)>();
        foreach (var c in registry.All)
        {
            if (c.Status == CommandStatus.OutOfService) continue;
            var a = catalog.Get(c.TagName).Address;
            if (a.Area == PlcArea.Dm && !a.IsBit && c.Value is >= 0 and <= ushort.MaxValue) set.Add((a.Word, (ushort)c.Value));
        }
        return set;
    }

    public PlcLink(SerialSettings serial, int unit, TimeSpan timeout, TagCatalog catalog, CommandRegistry registry, bool allowWrites,
        Func<SerialSettings, IReadOnlySet<(int Word, ushort Value)>, ISerialTransport>? transportFactory = null)
    {
        Serial = serial; _unit = unit; _timeout = timeout; WritesAllowed = allowWrites;
        IReadOnlySet<(int, ushort)> allowed = allowWrites ? AllowedWrites(registry, catalog) : new HashSet<(int, ushort)>();
        _transport = new ReadRetryTransport((transportFactory ?? SerialTransportFactory.CreateLive)(serial, allowed));
        Reader = new HostLinkTagReader(_transport, catalog, unit, timeout) { Serial = serial };
        Executor = new HostLinkCommandExecutor(_transport, catalog, unit, timeout, allowWrites);
    }

    /// <summary>Reads one word (D576) and checks framing, FCS and end code. Opens the port if needed. Read-only.</summary>
    public async Task<ConnectionTestResult> TestAsync(CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            string cmd = HostLink.BuildRead(_unit, HostLinkArea.Dm, 576, 1);
            string rsp = await _transport.ExchangeAsync(cmd, _timeout, ct);
            var w = HostLink.ParseReadResponse(rsp, _unit, cmd.Substring(3, 2), 1);
            return new(true, $"رد صحيح من PLC (FCS سليم، EndCode=00): D576={w[0]}", sw.ElapsedMilliseconds, w[0]);
        }
        catch (Exception ex) when (ex is HostLinkException or TimeoutException or IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            return new(false, PlcErrorTranslator.Full(ex.GetType().Name + ": " + ex.Message), sw.ElapsedMilliseconds, null);
        }
    }
    /// <summary>Single-word DM write; the transport guard still refuses anything outside the registry / recipe allowlist.</summary>
    public async Task WriteWordAsync(int word, ushort value, CancellationToken ct = default)
    {
        if (!WritesAllowed) throw new InvalidOperationException("الوضع قراءة فقط");
        string rsp = await _transport.ExchangeAsync(HostLink.BuildWriteDm(_unit, word, value), _timeout, ct);
        HostLink.ParseWriteResponse(rsp, _unit);
    }
    public async Task<int> ReadWordAsync(int word, CancellationToken ct = default)
    {
        string cmd = HostLink.BuildRead(_unit, HostLinkArea.Dm, word, 1);
        string rsp = await _transport.ExchangeAsync(cmd, _timeout, ct);
        return HostLink.ParseReadResponse(rsp, _unit, cmd.Substring(3, 2), 1)[0];
    }
    public ValueTask DisposeAsync() => _transport.DisposeAsync();
}

/// <summary>Lets long-lived consumers (coordinator, tests) keep one reader while the underlying link is (re)connected. Not connected => Unverified values.</summary>
public sealed class SwitchableReader : ITagReader
{
    public ITagReader? Inner { get; set; }
    public PlcMode Mode => Inner?.Mode ?? PlcMode.ReadOnly;
    public async Task<IReadOnlyDictionary<string, TagValue>> ReadAsync(IReadOnlyCollection<string> tagNames, CancellationToken ct = default)
    {
        if (Inner is not null) return await Inner.ReadAsync(tagNames, ct);
        var now = DateTimeOffset.UtcNow;
        return tagNames.ToDictionary(n => n, n => new TagValue(n, 0, SignalQuality.Unverified, now), StringComparer.OrdinalIgnoreCase);
    }
}

public sealed class SwitchableExecutor : IPlcCommandExecutor
{
    public PlcLink? Link { get; set; }
    public PlcMode Mode => Link is { WritesAllowed: true } ? PlcMode.Commissioned : PlcMode.ReadOnly;
    public Task SendAsync(PlcCommandDefinition command, CancellationToken ct = default)
        => Link is { WritesAllowed: true } l ? l.Executor.SendAsync(command, ct) : throw new InvalidOperationException("غير متصل بالـPLC أو الوضع قراءة فقط");
}
