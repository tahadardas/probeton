using Propeton.Domain;

namespace Propeton.Infrastructure.Plc;

/// <summary>Reads the batch handshake signals through a read-only <see cref="ITagReader"/>.</summary>
public sealed class BatchSignalReader
{
    // Names and addresses taken from the CXT symbol table (PI150-04T). The constructor refuses a catalog that disagrees.
    private static readonly (string Name, string Address)[] Expected =
    {
        ("MURTBAS","D576"),("MURTBEK","D577"),("MURTRES","D578"),
        ("MSTART","59.01"),("MPLCBAS","59.02"),("MPLCBEK","59.03"),("MURTBIT","59.04"),("MURTSON","59.00"),("MUPDATE","59.05"),
    };
    public static IReadOnlyList<string> TagNames { get; } = Expected.Select(e => e.Name).ToArray();
    private readonly ITagReader _reader;

    public BatchSignalReader(ITagReader reader, TagCatalog catalog)
    {
        _reader = reader;
        foreach (var (name, address) in Expected)
        {
            var tag = catalog.Get(name);
            if (tag.Address != PlcAddress.Parse(address))
                throw new InvalidOperationException($"Catalog address for {name} is {tag.Address}, expected {address}");
        }
    }

    public async Task<BatchSignals> ReadAsync(CancellationToken ct = default)
    {
        var v = await _reader.ReadAsync(TagNames, ct);
        var quality = v.Values.Select(x => x.Quality).Aggregate((a, b) => Worst(a, b));
        return new BatchSignals((int)v["MURTBAS"].Value, (int)v["MURTBEK"].Value, (int)v["MURTRES"].Value,
            v["MSTART"].Value != 0, v["MPLCBAS"].Value != 0, v["MPLCBEK"].Value != 0, v["MURTBIT"].Value != 0,
            v["MURTSON"].Value != 0, v["MUPDATE"].Value != 0, quality);
    }

    private static SignalQuality Worst(SignalQuality a, SignalQuality b) => Rank(a) >= Rank(b) ? a : b;
    private static int Rank(SignalQuality q) => q switch { SignalQuality.Fresh => 0, SignalQuality.Simulator => 1, SignalQuality.Unverified => 2, _ => 3 };
}
