using System.IO;
using System.Media;
using System.Text;
using Propeton.Domain;

namespace Propeton.Desktop.Audio;

/// <summary>Deduplicates the operator success signal using the durable consumption row id.</summary>
public sealed class CompletionSignalGate
{
    private readonly HashSet<int> _seen = new();

    public bool TryAccept(ConsumptionRecord record) =>
        record.DbId > 0
        && record.EndedUtc is not null
        && record.Status.StartsWith("COMPLETE", StringComparison.Ordinal)
        && _seen.Add(record.DbId);
}

/// <summary>A short ascending success sound. It is deliberately different from the looping safety siren.</summary>
public static class CompletionChime
{
    public static void Play()
    {
        ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                using var stream = BuildWave();
                using var player = new SoundPlayer(stream);
                player.PlaySync();
            }
            catch
            {
                try { SystemSounds.Asterisk.Play(); } catch { }
            }
        });
    }

    private static MemoryStream BuildWave()
    {
        const int rate = 22050;
        (double Frequency, double Seconds)[] parts = { (660, .18), (0, .07), (880, .18), (0, .07), (1040, .28) };
        int sampleCount = parts.Sum(p => (int)(rate * p.Seconds));
        var pcm = new byte[sampleCount * 2]; int offset = 0;
        foreach (var part in parts)
        {
            int count = (int)(rate * part.Seconds);
            for (int i = 0; i < count; i++)
            {
                double envelope = Math.Min(1, Math.Min(i / (rate * .01), (count - i) / (rate * .02)));
                short sample = part.Frequency == 0 ? (short)0 : (short)(Math.Sin(2 * Math.PI * part.Frequency * i / rate) * 9000 * Math.Max(0, envelope));
                pcm[offset++] = (byte)(sample & 0xff); pcm[offset++] = (byte)((sample >> 8) & 0xff);
            }
        }
        var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, Encoding.ASCII, true))
        {
            writer.Write(Encoding.ASCII.GetBytes("RIFF")); writer.Write(36 + pcm.Length); writer.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
            writer.Write(16); writer.Write((short)1); writer.Write((short)1); writer.Write(rate); writer.Write(rate * 2); writer.Write((short)2); writer.Write((short)16);
            writer.Write(Encoding.ASCII.GetBytes("data")); writer.Write(pcm.Length); writer.Write(pcm);
        }
        stream.Position = 0; return stream;
    }
}
