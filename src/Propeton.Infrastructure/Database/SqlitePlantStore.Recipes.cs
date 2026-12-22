using System.Globalization;
using Microsoft.Data.Sqlite;
using Propeton.Domain;

namespace Propeton.Infrastructure.Database;

public sealed partial class SqlitePlantStore
{
    private const string RecipeCols = "id,number,name,code,agg1_kg,agg2_kg,agg3_kg,agg4_kg,cement1_kg,cement2_kg,cement3_kg,cement4_kg,water_kg,additive_kg,additive_pct,yield_m3";
    private static decimal D(SqliteDataReader r, int i) => Convert.ToDecimal(r.GetDouble(i), CultureInfo.InvariantCulture);

    public IReadOnlyList<RecipeForm> GetRecipeForms()
    {
        using var c = OpenConnection(); using var q = c.CreateCommand();
        q.CommandText = $"SELECT {RecipeCols} FROM recipe_forms ORDER BY number";
        using var r = q.ExecuteReader(); var l = new List<RecipeForm>();
        while (r.Read()) l.Add(new RecipeForm(r.GetInt32(0), r.GetInt32(1), r.GetString(2), r.GetString(3),
            new[] { D(r, 4), D(r, 5), D(r, 6), D(r, 7) }, new[] { D(r, 8), D(r, 9), D(r, 10), D(r, 11) }, D(r, 12), D(r, 13), D(r, 14), D(r, 15)));
        // Ascending by recipe code: numeric codes in numeric order (100 before 101 before 1000), non-numeric codes after them, text order.
        return l.OrderBy(x => long.TryParse(x.Code.Trim(), System.Globalization.NumberStyles.None, CultureInfo.InvariantCulture, out _) ? 0 : 1)
                .ThenBy(x => long.TryParse(x.Code.Trim(), System.Globalization.NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0)
                .ThenBy(x => x.Code, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.Number).ToList();
    }

    public int NextRecipeNumber() { using var c = OpenConnection(); using var q = c.CreateCommand(); q.CommandText = "SELECT COALESCE(MAX(number),0)+1 FROM recipe_forms"; return Convert.ToInt32(q.ExecuteScalar(), CultureInfo.InvariantCulture); }

    /// <summary>Insert (Id==0) or update. Returns an Arabic error, or null on success.</summary>
    public string? SaveRecipeForm(RecipeForm f)
    {
        var err = RecipeFormRules.Validate(f); if (err != null) return err;
        using var c = OpenConnection(); using var q = c.CreateCommand();
        q.CommandText = f.Id == 0
            ? "INSERT INTO recipe_forms(number,name,code,agg1_kg,agg2_kg,agg3_kg,agg4_kg,cement1_kg,cement2_kg,cement3_kg,cement4_kg,water_kg,additive_kg,additive_pct,yield_m3,updated_at) VALUES($n,$name,$code,$a1,$a2,$a3,$a4,$c1,$c2,$c3,$c4,$w,$ak,$ap,$y,$t)"
            : "UPDATE recipe_forms SET number=$n,name=$name,code=$code,agg1_kg=$a1,agg2_kg=$a2,agg3_kg=$a3,agg4_kg=$a4,cement1_kg=$c1,cement2_kg=$c2,cement3_kg=$c3,cement4_kg=$c4,water_kg=$w,additive_kg=$ak,additive_pct=$ap,yield_m3=$y,updated_at=$t WHERE id=$id";
        q.Parameters.AddWithValue("$id", f.Id); q.Parameters.AddWithValue("$n", f.Number); q.Parameters.AddWithValue("$name", f.Name.Trim()); q.Parameters.AddWithValue("$code", f.Code.Trim());
        for (int i = 0; i < 4; i++) { q.Parameters.AddWithValue("$a" + (i + 1), (double)f.AggregatesKg[i]); q.Parameters.AddWithValue("$c" + (i + 1), (double)f.CementKg[i]); }
        q.Parameters.AddWithValue("$w", (double)f.WaterKg); q.Parameters.AddWithValue("$ak", (double)f.AdditiveKg); q.Parameters.AddWithValue("$ap", (double)f.AdditivePct); q.Parameters.AddWithValue("$y", (double)f.YieldM3); q.Parameters.AddWithValue("$t", Now());
        try { q.ExecuteNonQuery(); return null; }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 19) { return "رقم الخلطة أو كودها مستخدم من قبل"; }
    }

    /// <summary>Refuses if an order still references the recipe. Returns an Arabic error or null.</summary>
    public string? DeleteRecipeForm(int id)
    {
        var rec = GetRecipeForms().FirstOrDefault(r => r.Id == id);
        if (rec != null && ListMaster("order").FirstOrDefault(o => o.Values.TryGetValue("recipe", out var v) && v == rec.Code) is { } used) return $"لا يمكن الحذف: الوصفة مستخدمة في طلبية (الكود {used.Code})";
        using var c = OpenConnection(); using var q = c.CreateCommand(); q.CommandText = "DELETE FROM recipe_forms WHERE id=$i"; q.Parameters.AddWithValue("$i", id); q.ExecuteNonQuery(); return null;
    }

    /// <summary>The screen asks for the selection on every redraw, so it is kept in memory; the two writers below clear it.</summary>
    private IReadOnlyList<SiloSlot>? _siloSlots;
    public IReadOnlyList<SiloSlot> GetSiloSlots()
    {
        if (_siloSlots is { } cached) return cached;
        using var c = OpenConnection(); using var q = c.CreateCommand(); q.CommandText = "SELECT silo,mode,selected FROM cement_silo_selection ORDER BY silo";
        using var r = q.ExecuteReader(); var l = new List<SiloSlot>(); while (r.Read()) l.Add(new SiloSlot(r.GetInt32(0), r.GetString(1), r.GetInt32(2) == 1)); return _siloSlots = l;
    }

    /// <summary>Local selection only (nothing is sent to the plant). silo 1..4, or 0 to clear.</summary>
    public void SelectSilo(int silo)
    {
        if (silo < 0 || silo > 4) throw new ArgumentOutOfRangeException(nameof(silo));
        using var c = OpenConnection(); using var tx = c.BeginTransaction(); using var q = c.CreateCommand(); q.Transaction = tx;
        q.CommandText = "UPDATE cement_silo_selection SET selected=(silo=$s), updated_at=$t"; q.Parameters.AddWithValue("$s", silo); q.Parameters.AddWithValue("$t", Now());
        q.ExecuteNonQuery(); tx.Commit(); _siloSlots = null;
    }

    /// <summary>Enables or disables one locally configured cement silo without clearing the other selections.</summary>
    public void SetSiloSelected(int silo, bool selected)
    {
        if (silo < 1 || silo > 4) throw new ArgumentOutOfRangeException(nameof(silo));
        using var c = OpenConnection(); using var q = c.CreateCommand();
        q.CommandText = "UPDATE cement_silo_selection SET selected=$v, updated_at=$t WHERE silo=$s";
        q.Parameters.AddWithValue("$v", selected ? 1 : 0); q.Parameters.AddWithValue("$s", silo); q.Parameters.AddWithValue("$t", Now());
        _siloSlots = null;
        if (q.ExecuteNonQuery() != 1) throw new InvalidOperationException("تعذر تحديث اختيار سايلو الإسمنت");
        _siloSlots = null;
    }
}
