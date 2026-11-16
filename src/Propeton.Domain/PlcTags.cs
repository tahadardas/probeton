namespace Propeton.Domain;

public enum TagEvidence { CxtSymbol, CxtAndLegacyMatch, CxtLegacyAddressDiffers }

/// <summary>Where the value flows according to the PLC project comments. NOT a write approval.</summary>
public enum TagDirection { Unspecified, PcToPlcPerPlcComment }

public sealed record PlcTag(
    string Name, PlcAddress Address, string DataType, string Comment, string Scope,
    TagEvidence Evidence, string? LegacyReference, TagDirection Direction)
{
    /// <summary>Every tag is read-only in this software version.</summary>
    public bool WriteAllowed => false;
    public int WordCount => DataType is "DINT" or "UDINT" ? 2 : 1;
    public bool IsBcd => DataType.EndsWith("BCD", StringComparison.Ordinal);
}

public enum SignalQuality { Fresh, Stale, Unverified, Simulator }

public sealed record TagValue(string Name, long Value, SignalQuality Quality, DateTimeOffset TimestampUtc);

/// <summary>Read-only access to PLC tags. There is intentionally no write member.</summary>
public interface ITagReader
{
    PlcMode Mode { get; }
    Task<IReadOnlyDictionary<string, TagValue>> ReadAsync(IReadOnlyCollection<string> tagNames, CancellationToken ct = default);
}
