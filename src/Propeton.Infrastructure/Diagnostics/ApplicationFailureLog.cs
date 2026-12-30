using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Propeton.Infrastructure.Diagnostics;

/// <summary>Append-only UTF-8 crash evidence. Logging is best-effort and must never become a second failure.</summary>
public static class ApplicationFailureLog
{
    private static readonly object Gate = new();
    private static readonly JsonSerializerOptions JsonOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    public static string DefaultFile => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PropetonNext", "logs", "application-errors.jsonl");

    public static void Write(string source, Exception exception, string? targetFile = null)
    {
        try
        {
            string file = targetFile ?? DefaultFile;
            string? directory = Path.GetDirectoryName(file);
            if (!string.IsNullOrWhiteSpace(directory)) Directory.CreateDirectory(directory);
            string line = JsonSerializer.Serialize(new
            {
                atUtc = DateTimeOffset.UtcNow,
                source,
                processId = Environment.ProcessId,
                machine = Environment.MachineName,
                exception = exception.ToString()
            }, JsonOptions);
            lock (Gate)
            {   // one earlier file is kept, as the serial log does
                if (new FileInfo(file) is { Exists: true, Length: > 5 * 1024 * 1024 }) File.Move(file, file + ".1", true);
                File.AppendAllText(file, line + Environment.NewLine, new UTF8Encoding(false));
            }
        }
        catch
        {
            // A diagnostic write must never hide or replace the original failure.
        }
    }
}
