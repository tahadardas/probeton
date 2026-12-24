using Propeton.Domain;

namespace Propeton.Infrastructure.Plc;

public static class PlcWeightLimitsIo
{
    /// <summary>Reads D288..D295, D327..D329 and D566..D569 (read only, 3 frames). Raw words (the limits are signed INT in the ladder).</summary>
    public static async Task<Dictionary<int, ushort>> ReadAllAsync(PlcLink link, CancellationToken ct = default)
    {
        var d = new Dictionary<int, ushort>();
        foreach (var (start, n) in new[] { (288, 8), (327, 3), (566, 4) })
        {
            var w = await link.Reader.ReadRawAsync(HostLinkArea.Dm, start, n, ct);
            for (int i = 0; i < n; i++) d[start + i] = w[i];
        }
        return d;
    }
}
