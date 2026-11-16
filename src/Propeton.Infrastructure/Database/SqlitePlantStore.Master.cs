using System.Globalization;
using System.Text.Json;
using Propeton.Domain;

namespace Propeton.Infrastructure.Database;

public sealed record MasterRecord(string Code, IReadOnlyDictionary<string, string> Values);

public sealed partial class SqlitePlantStore
{
    public IReadOnlyList<MasterRecord> ListMaster(string entity)
    {
        using var c = OpenConnection(); using var q = c.CreateCommand();
        q.CommandText = "SELECT code,data FROM master_records WHERE entity=$e ORDER BY CASE WHEN code GLOB '[0-9]*' THEN CAST(code AS INTEGER) END, code"; q.Parameters.AddWithValue("$e", entity);
        using var r = q.ExecuteReader(); var l = new List<MasterRecord>();
        while (r.Read()) l.Add(new MasterRecord(r.GetString(0), JsonSerializer.Deserialize<Dictionary<string, string>>(r.GetString(1)) ?? new()));
        return l;
    }

    /// <summary>Items for a reference field: (code, label). "recipe" reads the recipe forms.</summary>
    public IReadOnlyList<(string Code, string Label)> Lookup(string entity)
    {
        if (entity == "recipe") return GetRecipeForms().Select(r => (r.Code, $"{r.Code} — {r.Name}")).ToList();
        var d = MasterCatalog.Get(entity);
        return ListMaster(entity).Select(m => (m.Code, m.Values.TryGetValue(d.NameKey, out var n) && n.Length > 0 ? $"{m.Code} — {n}" : m.Code)).ToList();
    }

    private bool RefExists(string entity, string code) => entity == "recipe" ? GetRecipeForms().Any(r => r.Code == code) : ListMaster(entity).Any(m => m.Code == code);

    /// <summary>Insert or update. <paramref name="originalCode"/> null = insert. Returns the saved code, or an Arabic error in <paramref name="error"/>.</summary>
    public string? SaveMaster(string entity, string? originalCode, IReadOnlyDictionary<string, string> values, out string? error)
    {
        var d = MasterCatalog.Get(entity); error = MasterCatalog.Validate(d, values, RefExists); if (error != null) return null;
        var clean = d.Fields.ToDictionary(f => f.Key, f => values.TryGetValue(f.Key, out var s) ? s.Trim() : "");
        var existing = ListMaster(entity);
        string code;
        if (d.AutoCode) code = originalCode ?? (existing.Select(m => int.TryParse(m.Code, out var n) ? n : 0).DefaultIfEmpty(0).Max() + 1).ToString(CultureInfo.InvariantCulture);
        else code = clean["code"];
        if (code.Length == 0) { error = "الكود مطلوب"; return null; }
        clean["code"] = code;
        if (originalCode == null && existing.Any(m => m.Code == code)) { error = "الكود مستخدم من قبل"; return null; }
        if (originalCode != null && originalCode != code) { error = "لا يمكن تغيير الكود بعد الحفظ"; return null; }
        var prev = originalCode == null ? null : existing.FirstOrDefault(m => m.Code == originalCode);
        foreach (var ro in d.Fields.Where(f => f.ReadOnly)) clean[ro.Key] = prev != null && prev.Values.TryGetValue(ro.Key, out var ov) ? ov : "";
        using var c = OpenConnection(); using var q = c.CreateCommand();
        q.CommandText = "INSERT INTO master_records(entity,code,data,updated_at) VALUES($e,$c,$d,$t) ON CONFLICT(entity,code) DO UPDATE SET data=excluded.data,updated_at=excluded.updated_at";
        q.Parameters.AddWithValue("$e", entity); q.Parameters.AddWithValue("$c", code); q.Parameters.AddWithValue("$d", JsonSerializer.Serialize(clean)); q.Parameters.AddWithValue("$t", Now());
        q.ExecuteNonQuery(); return code;
    }

    /// <summary>Refuses to delete a record that other records still reference. Returns an Arabic error or null.</summary>
    public string? DeleteMaster(string entity, string code)
    {
        foreach (var other in MasterCatalog.All)
        {
            var refs = other.Fields.Where(f => f.Kind == FieldKind.Ref && f.RefEntity == entity).ToList(); if (refs.Count == 0) continue;
            foreach (var m in ListMaster(other.Key)) foreach (var f in refs) if (m.Values.TryGetValue(f.Key, out var v) && v == code) return $"لا يمكن الحذف: مستخدم في «{other.Title}» (الكود {m.Code})";
        }
        using var c = OpenConnection(); using var q = c.CreateCommand(); q.CommandText = "DELETE FROM master_records WHERE entity=$e AND code=$c"; q.Parameters.AddWithValue("$e", entity); q.Parameters.AddWithValue("$c", code); q.ExecuteNonQuery(); return null;
    }
}
