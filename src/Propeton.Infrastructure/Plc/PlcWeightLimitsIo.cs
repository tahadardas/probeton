using Propeton.Domain;

namespace Propeton.Infrastructure.Plc;

public static class PlcWeightLimitsIo
{
    /// <summary>Reads D288..D295 and D327..D329 (read only, 2 frames). Raw words (the limits are signed INT in the ladder).</summary>
    public static async Task<Dictionary<int, ushort>> ReadAllAsync(PlcLink link, CancellationToken ct = default)
    {
        var d = new Dictionary<int, ushort>();
        foreach (var (start, n) in new[] { (288, 8), (327, 3) })
        {
            var w = await link.Reader.ReadRawAsync(HostLinkArea.Dm, start, n, ct);
            for (int i = 0; i < n; i++) d[start + i] = w[i];
        }
        return d;
    }
}
