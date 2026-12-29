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
    public string RunStatePath => Path.Combine(_dir, "run_state.json");
    public string? ReadText(string path) { try { return File.Exists(path) ? File.ReadAllText(path) : null; } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; } }
    public void WriteText(string path, string text) { string tmp = path + ".tmp"; File.WriteAllText(tmp, text); File.Move(tmp, path, true); }

    public void Save(string path, ConsumptionRecord r)
    {
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(r));
        File.Move(tmp, path, true);
    }
    public ConsumptionRecord? Load(string path)
    {
        try { return File.Exists(path) ? JsonSerializer.Deserialize<ConsumptionRecord>(File.ReadAllText(path)) : null; }
        catch (JsonException) { KeepDamaged(path); return null; }   // moved aside: the next save must not write over it
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }
    /// <summary>A file that cannot be read is set aside under a name of its own, for review.</summary>
    public void KeepDamaged(string path)
    {
        try { if (File.Exists(path)) File.Move(path, $"{path}.damaged-{DateTime.UtcNow:yyyyMMddHHmmssfff}"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
    /// <summary>Records the database refused: kept one file each until they are saved.</summary>
    public string UnsavedPath(ConsumptionRecord r) => Path.Combine(_dir, $"unsaved_{r.StartedUtc.UtcTicks}_{r.LiveBatchId ?? 0}_{r.BatchNo}.json");
    public IReadOnlyList<string> Unsaved => Directory.GetFiles(_dir, "unsaved_*.json").OrderBy(x => x).ToList();
    public void Delete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
