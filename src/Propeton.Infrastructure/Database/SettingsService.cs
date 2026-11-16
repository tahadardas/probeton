using System.Globalization;
using System.Text.Json;
using Propeton.Domain;

namespace Propeton.Infrastructure.Database;

/// <summary>Typed, validated, audited access to user settings. Locked settings can never be changed (not even by import).</summary>
public sealed class SettingsService
{
    private readonly SqlitePlantStore _store;
    private Dictionary<string, string> _values;
    public event Action? Changed;
    public SettingsService(SqlitePlantStore store) { _store = store; _values = store.LoadSettingValues(); }

    public string Get(string key)
    {
        var d = SettingsCatalog.Find(key) ?? throw new KeyNotFoundException(key);
        if (d.Risk == SettingRisk.Locked) return d.Default;
        return _values.TryGetValue(key, out var v) ? v : d.Default;
    }
    public bool GetBool(string key) => Get(key) == "true";
    public int GetInt(string key) => int.Parse(Get(key), CultureInfo.InvariantCulture);
    public decimal GetDecimal(string key) => decimal.Parse(Get(key), CultureInfo.InvariantCulture);
    public bool IsDefault(string key) => Get(key) == SettingsCatalog.Find(key)!.Default;

    /// <summary>Returns null on success, otherwise an Arabic error message. Nothing is stored on error.</summary>
    public string? Set(string key, string value, string actor = "local", string action = "SET")
    {
        var d = SettingsCatalog.Find(key); if (d == null) return "إعداد غير معروف";
        if (d.Risk == SettingRisk.Locked) return d.LockReason ?? "الإعداد مقفل";
        value = d.Kind == SettingKind.Bool ? value.ToLowerInvariant() : value.Trim();
        var err = SettingsCatalog.Validate(d, value); if (err != null) return err;
        var old = Get(key); if (old == value) return null;
        _store.SaveSetting(key, old, value, actor, action);
        _values[key] = value; Changed?.Invoke(); return null;
    }
    public void Reset(string key, string actor = "local")
    {
        var d = SettingsCatalog.Find(key); if (d == null || d.Risk == SettingRisk.Locked || IsDefault(key)) return;
        _store.SaveSetting(key, Get(key), d.Default, actor, "RESET"); _values.Remove(key); Changed?.Invoke();
    }
    public string ExportJson() => JsonSerializer.Serialize(new { format = "propeton-settings-v1", exported_at = DateTimeOffset.UtcNow,
        values = SettingsCatalog.All.Where(s => s.Risk != SettingRisk.Locked).ToDictionary(s => s.Key, s => Get(s.Key)) }, new JsonSerializerOptions { WriteIndented = true });

    /// <summary>All-or-nothing: every entry is validated first; any error rejects the whole file.</summary>
    public IReadOnlyList<string> ImportJson(string json, string actor = "local")
    {
        var errors = new List<string>(); Dictionary<string, string> incoming;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.GetProperty("format").GetString() != "propeton-settings-v1") return new[] { "صيغة الملف غير مدعومة" };
            incoming = doc.RootElement.GetProperty("values").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString()! : p.Value.GetRawText());
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException) { return new[] { "ملف غير صالح: " + ex.Message }; }
        foreach (var (k, v) in incoming)
        {
            var d = SettingsCatalog.Find(k);
            if (d == null) { errors.Add(k + ": إعداد غير معروف"); continue; }
            if (d.Risk == SettingRisk.Locked) { errors.Add(k + ": مقفل"); continue; }
            var e = SettingsCatalog.Validate(d, d.Kind == SettingKind.Bool ? v.ToLowerInvariant() : v.Trim()); if (e != null) errors.Add(k + ": " + e);
        }
        if (errors.Count > 0) return errors;
        foreach (var (k, v) in incoming) Set(k, v, actor, "IMPORT");
        return errors;
    }
}
