using System.IO;
using System.Media;
using System.Text;
using System.Windows.Threading;
using Propeton.Domain;

namespace Propeton.Desktop.Audio;

/// <summary>Arabic texts of the sound/mute controls.</summary>
public static class AlertSoundText
{
    public const string MuteTip = "كتم الصوت مؤقتاً";
    public const string MutedUntil = "الصوت مكتوم حتى ";
    public const string Mute15 = "كتم 15 دقيقة";
    public const string Mute30 = "كتم 30 دقيقة";
    public const string Mute60 = "كتم ساعة (الحد الأقصى)";
    public const string Unmute = "إلغاء الكتم";
    public const string Note = "الكتم يُسكت النغمات والصفارة فقط؛ الإشعارات والشريط الأحمر تبقى ظاهرة، وينتهي تلقائياً.";
}

/// <summary>
/// Distinct tones per severity (info = one soft beep, warning = two beeps, critical = three rising/falling alarm pulses) and a temporary mute.
/// The mute lives in memory only (it never survives a restart) and is capped at one hour so an alarm can never stay silent unnoticed.
/// </summary>
public static class AlertSound
{
    public const int MaxMuteMinutes = 60;
    private static DateTime _mutedUntil = DateTime.MinValue; private static DispatcherTimer? _expiry;
    private static readonly Dictionary<Severity, DateTime> LastPlayed = new(); private static readonly object Gate = new();
    /// <summary>0..1, set from the "sound.volume" setting.</summary>
    public static double Volume { get; set; } = 0.7;
    public static event Action? MuteChanged;

    public static bool IsMuted => DateTime.Now < _mutedUntil;
    public static DateTime MutedUntil => _mutedUntil;

    /// <summary>Pure: clamps a requested mute length to 1..60 minutes.</summary>
    public static int ClampMinutes(int minutes) => Math.Clamp(minutes, 1, MaxMuteMinutes);

    public static void Mute(int minutes)
    {
        _mutedUntil = DateTime.Now.AddMinutes(ClampMinutes(minutes));
        _expiry ??= new DispatcherTimer(DispatcherPriority.Background); _expiry.Stop();
        _expiry.Interval = _mutedUntil - DateTime.Now + TimeSpan.FromMilliseconds(300);
        _expiry.Tick -= OnExpired; _expiry.Tick += OnExpired; _expiry.Start();
        MuteChanged?.Invoke();
    }
    public static void Unmute() { _mutedUntil = DateTime.MinValue; _expiry?.Stop(); MuteChanged?.Invoke(); }
    private static void OnExpired(object? s, EventArgs e) { _expiry?.Stop(); _mutedUntil = DateTime.MinValue; MuteChanged?.Invoke(); }

    /// <summary>Plays the tone of <paramref name="severity"/> unless muted; the same severity is not repeated within 1.5 s.</summary>
    public static void Play(Severity severity)
    {
        if (IsMuted) return;
        lock (Gate)
        {
            if (LastPlayed.TryGetValue(severity, out var t) && (DateTime.Now - t).TotalSeconds < 1.5) return;
            LastPlayed[severity] = DateTime.Now;
        }
        double volume = Volume;
        ThreadPool.QueueUserWorkItem(_ =>
        {
            try { using var wav = BuildWave(Pattern(severity), volume); using var p = new SoundPlayer(wav); p.PlaySync(); }
            catch { try { (severity == Severity.Info ? SystemSounds.Asterisk : SystemSounds.Exclamation).Play(); } catch { } }
        });
    }

    /// <summary>(frequency Hz or 0 = silence, seconds) steps.</summary>
    public static (double Hz, double Sec)[] Pattern(Severity s) => s switch
    {
        Severity.Critical => new[] { (1100d, .16), (0d, .05), (800d, .16), (0d, .05), (1100d, .16), (0d, .05), (800d, .16), (0d, .05), (1100d, .24) },
        Severity.Warning => new[] { (740d, .14), (0d, .07), (740d, .20) },
        _ => new[] { (988d, .12) }
    };

    public static MemoryStream BuildWave((double Hz, double Sec)[] parts, double volume)
    {
        const int rate = 22050; volume = Math.Clamp(volume, 0.05, 1.0);
        int total = parts.Sum(p => (int)(rate * p.Sec)); var pcm = new byte[total * 2]; int o = 0;
        foreach (var (hz, sec) in parts)
        {
            int n = (int)(rate * sec);
            for (int i = 0; i < n; i++)
            {
                double env = Math.Min(1, Math.Min(i / (rate * .008), (n - i) / (rate * .015)));
                short v = hz == 0 ? (short)0 : (short)(Math.Sin(2 * Math.PI * hz * i / rate) * 14000 * volume * Math.Max(0, env));
                pcm[o++] = (byte)(v & 0xff); pcm[o++] = (byte)((v >> 8) & 0xff);
            }
        }
        var ms = new MemoryStream();
        using (var w = new BinaryWriter(ms, Encoding.ASCII, true))
        {
            w.Write(Encoding.ASCII.GetBytes("RIFF")); w.Write(36 + pcm.Length); w.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
            w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(rate); w.Write(rate * 2); w.Write((short)2); w.Write((short)16);
            w.Write(Encoding.ASCII.GetBytes("data")); w.Write(pcm.Length); w.Write(pcm);
        }
        ms.Position = 0; return ms;
    }
}
