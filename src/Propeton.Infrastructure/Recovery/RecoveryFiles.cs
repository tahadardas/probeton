using System.Text.Json;
using Propeton.Domain;
namespace Propeton.Infrastructure.Recovery;

/// <summary>
/// Small durable JSON files next to the database: the in-flight batch checkpoint (survives a crash/power loss) and the pending completion offer
/// (survives closing the program). Writes are atomic (temp + move). Files hold weights only — no PLC access.
/// </summary>
public sealed class RecoveryFiles
{
    private readonly string _dir;
    public RecoveryFiles(string dir) { _dir = dir; Directory.CreateDirectory(dir); }
    public string InflightPath => Path.Combine(_dir, "recovery_inflight.json");
    public string PendingPath => Path.Combine(_dir, "recovery_pending.json");

    public void Save(string path, ConsumptionRecord r)
    {
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(r));
        File.Move(tmp, path, true);
    }
    public ConsumptionRecord? Load(string path)
    {
        try { return File.Exists(path) ? JsonSerializer.Deserialize<ConsumptionRecord>(File.ReadAllText(path)) : null; }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { return null; }
    }
    public void Delete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
