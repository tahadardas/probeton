using System.Text;
using System.Text.Json;

namespace Propeton.Infrastructure.Plc;

/// <summary>
/// Persistent serial-link diagnostics (JSON lines, never throws). One file: %LOCALAPPDATA%\PropetonNext\logs\serial-diagnostics.jsonl.
/// Records every port open/close/reopen, the first failure of each outage in full (exception type, HResult, bytes received so far,
/// port state, time since the last good reply) and a summary when the link answers again, so a link loss can be explained afterwards.
/// </summary>
public static class SerialDiag
{
    private static readonly object Gate = new();
    private const long MaxBytes = 5 * 1024 * 1024;
    public static string Path { get; set; } = System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PropetonNext", "logs", "serial-diagnostics.jsonl");

    public static void Log(string kind, IDictionary<string, object?>? data = null)
    {
        try
        {
            var o = new Dictionary<string, object?> { ["atUtc"] = DateTimeOffset.UtcNow.ToString("O"), ["kind"] = kind, ["pid"] = Environment.ProcessId };
            if (data != null) foreach (var (k, v) in data) o[k] = v;
            string line = JsonSerializer.Serialize(o) + Environment.NewLine;
            lock (Gate)
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
                var fi = new FileInfo(Path);
                if (fi.Exists && fi.Length > MaxBytes) { var old = Path + ".1"; try { if (File.Exists(old)) File.Delete(old); File.Move(Path, old); } catch { } }
                File.AppendAllText(Path, line, new UTF8Encoding(false));
            }
        }
        catch { /* diagnostics must never disturb the plant link */ }
    }

    public static string Hex(string s) => string.Join(' ', Encoding.ASCII.GetBytes(s.Length > 160 ? s[..160] : s).Select(b => b.ToString("X2")));
    public static string Head(string frame) => frame.Length <= 14 ? frame.TrimEnd('\r') : frame[..14];
}
