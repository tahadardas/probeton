using System.IO;

namespace Propeton.Infrastructure.Plc;

/// <summary>One material's words: SKIP (1 = stop feeding and accept what is on the scale), TOP (run total, moves when the ladder stores the weight),
/// HATA (last error) and INC (learned correction).</summary>
public sealed record CutTarget(string Key, int Skip, int Top, int Hata, int Inc);
/// <summary>A cut that was sent and still waits for the ladder to store the weight.</summary>
public sealed record PendingCut(CutTarget Target, ushort TopBefore, ushort IncBefore);

/// <summary>
/// The legacy program's «press the material to close its gate»: AGnSKIP / CMnSKIP / SU1SKIP / KTnSKIP (D637..D650). The ladder closes the gate (or stops
/// the screw), stores the weight and clears the word itself. It then treats the shortfall as an error and adds it to the next batch; because the operator cut
/// on purpose, that is undone once the weight is stored. SU2SKIP exists but no rung uses it.
/// </summary>
public static class GateCut
{
    public static readonly IReadOnlyList<CutTarget> All = new CutTarget[]
    {
        new("AGG1", 637, 32, 678, 368), new("AGG2", 638, 34, 679, 369), new("AGG3", 639, 36, 680, 370), new("AGG4", 640, 38, 681, 371),
        new("CEM1", 643, 44, 1057, 374), new("CEM2", 644, 46, 1058, 375), new("CEM3", 645, 48, 1059, 376), new("CEM4", 646, 50, 1060, 377),
        new("WAT", 647, 52, 865, 378), new("ADD1", 649, 56, 961, 380), new("ADD2", 650, 58, 962, 381)
    };
    public static CutTarget? For(string key) => All.FirstOrDefault(t => t.Key == key);

    /// <summary>Sends the cut once. No read-back of the word: the ladder may clear it within one scan. Never resends.</summary>
    public static async Task<(bool Ok, string Detail, PendingCut? Pending)> PressAsync(PlcLink link, CutTarget t, CancellationToken ct = default)
    {
        if (!link.WritesAllowed) return (false, "الوضع قراءة فقط", null);
        try
        {
            var top = (ushort)await link.ReadWordAsync(t.Top, ct); var inc = (ushort)await link.ReadWordAsync(t.Inc, ct);
            await link.WriteWordAsync(t.Skip, 1, ct);
            return (true, $"أُرسل أمر الإغلاق (D{t.Skip}=1)", new PendingCut(t, top, inc));
        }
        catch (Exception ex) when (ex is HostLinkException or TimeoutException or IOException or InvalidOperationException)
        { return (false, $"D{t.Skip}: {PlcErrorTranslator.Short(ex.Message)}", null); }
    }

    /// <summary>Null while the ladder has not stored the weight yet (or the read failed: try again on the next pass).</summary>
    public static async Task<(bool Ok, string Detail)?> SettleAsync(PlcLink link, PendingCut p, CancellationToken ct = default)
    {
        try
        {
            if ((ushort)await link.ReadWordAsync(p.Target.Top, ct) == p.TopBefore) return null;
            await link.WriteWordAsync(p.Target.Hata, 0, ct);
            await link.WriteWordAsync(p.Target.Inc, p.IncBefore, ct);
            bool ok = (ushort)await link.ReadWordAsync(p.Target.Hata, ct) == 0 && (ushort)await link.ReadWordAsync(p.Target.Inc, ct) == p.IncBefore;
            return (ok, ok ? "لن يُعوَّض النقص في الخلطة التالية" : "تعذّر التأكد من إلغاء التعويض: راقب وزن الخلطة التالية");
        }
        catch (Exception ex) when (ex is HostLinkException or TimeoutException or IOException or InvalidOperationException) { return null; }
    }
}
