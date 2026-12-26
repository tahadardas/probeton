using System.IO;

namespace Propeton.Infrastructure.Plc;

/// <summary>
/// The silo air shock the ladder pulses while a cement screw runs (MCM1KAY -> QCMnKAY): on-time D264 (TIM0012), pause D265. There is no enable bit;
/// an on-time of 0 ends the pulse in the same scan, before the outputs are written, so «off» is D264 = 0. The time that was there is kept for «on».
/// </summary>
public static class CementAirShock
{
    public const int OnTimeWord = 264;

    /// <param name="saved">The on-time kept when it was switched off (0 = none).</param>
    /// <param name="fallback">Used when switching on and nothing was kept.</param>
    /// <param name="keep">Stores the on-time; called before D264 is cleared, so it cannot be lost.</param>
    public static async Task<(bool Ok, bool Changed, string Detail)> ApplyAsync(PlcLink link, bool on, int saved, int fallback, Action<int> keep, CancellationToken ct = default)
    {
        if (!link.WritesAllowed) return (false, false, "الوضع قراءة فقط");
        try
        {
            int current = await link.ReadWordAsync(OnTimeWord, ct);
            if (!on && current != 0 && current != saved) keep(current);
            if (!on && current == 0 && saved == 0) keep(fallback);
            if (on == (current != 0)) return (true, false, "");
            int value = on ? saved > 0 ? saved : fallback : 0;
            await link.WriteWordAsync(OnTimeWord, (ushort)value, ct);
            if (await link.ReadWordAsync(OnTimeWord, ct) != value) return (false, false, $"D{OnTimeWord}: القراءة لا تطابق المكتوب");
            return (true, true, on ? $"صدمة هواء الإسمنت تعمل (D{OnTimeWord}={value})" : $"صدمة هواء الإسمنت متوقفة (D{OnTimeWord}=0)");
        }
        catch (Exception ex) when (ex is HostLinkException or TimeoutException or IOException or InvalidOperationException)
        { return (false, false, $"D{OnTimeWord}: {PlcErrorTranslator.Short(ex.Message)}"); }
    }
}
