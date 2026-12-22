namespace Propeton.Infrastructure.Plc;

/// <summary>
/// «Change silo» while cement is being weighed, as the legacy program did it: the words MCM1AL..MCM4AL (D598..D601, "M TO PLC" in SYSBIT.DBF).
/// Ladder: MCMnAL=1 lets screw n run for whichever silo is being weighed and blocks the other screws; the target and the weighed amount are untouched,
/// so weighing continues where it stopped. The ladder clears the four words itself on reset (MAIN#47). Only one of them may be 1 at a time.
/// </summary>
public static class CementRedirect
{
    public const int FirstWord = 598;

    /// <summary>Writes the other three words to 0 first and the wanted one to 1 last, reading each back. Never resends after a failure.</summary>
    public static async Task<(bool Ok, string Detail)> RunAsync(PlcLink link, int silo, CancellationToken ct = default)
    {
        if (silo is < 1 or > 4) return (false, "سايلو غير صالح");
        if (!link.WritesAllowed) return (false, "الوضع قراءة فقط");
        foreach (var n in Enumerable.Range(1, 4).Where(n => n != silo).Append(silo))
        {
            int word = FirstWord + n - 1; ushort value = (ushort)(n == silo ? 1 : 0);
            try
            {
                await link.WriteWordAsync(word, value, ct);
                if (await link.ReadWordAsync(word, ct) != value) return (false, $"D{word}: القراءة لا تطابق المكتوب");
            }
            catch (Exception ex) when (ex is HostLinkException or TimeoutException or IOException or InvalidOperationException)
            { return (false, $"D{word}: {PlcErrorTranslator.Short(ex.Message)}"); }
        }
        return (true, $"حُوّل سحب الإسمنت إلى سايلو {silo}");
    }

    /// <summary>What the PLC really holds now (null = could not be read).</summary>
    public static async Task<string?> DescribeAsync(PlcLink link, CancellationToken ct = default)
    {
        try
        {
            var on = new List<int>();
            for (int n = 1; n <= 4; n++) if (await link.ReadWordAsync(FirstWord + n - 1, ct) != 0) on.Add(n);
            return on.Count == 0 ? "لا يوجد تحويل فعال في الـPLC" : "الـPLC يسحب بالتحويل من سايلو " + string.Join("، ", on);
        }
        catch (Exception ex) when (ex is HostLinkException or TimeoutException or IOException or InvalidOperationException) { return null; }
    }

    /// <summary>Removes a redirect this program set, so it cannot act on a later batch.</summary>
    public static async Task<bool> ClearAsync(PlcLink link, CancellationToken ct = default)
    {
        if (!link.WritesAllowed) return false;
        try
        {
            for (int word = FirstWord; word < FirstWord + 4; word++)
            {
                await link.WriteWordAsync(word, 0, ct);
                if (await link.ReadWordAsync(word, ct) != 0) return false;
            }
            return true;
        }
        catch (Exception ex) when (ex is HostLinkException or TimeoutException or IOException or InvalidOperationException) { return false; }
    }
}
