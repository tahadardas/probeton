namespace Propeton.Desktop.ViewModels;

/// <summary>A finished run as stored: which batches are in the database, which still wait in a file, and how good their weights are.</summary>
public sealed record RunSummary(IReadOnlyList<int> Saved, IReadOnlyList<int> Pending, string MeasurementQuality)
{
    /// <summary>Batches whose record contradicts the one already stored: the stored one stands, the other waits for review.</summary>
    public IReadOnlyList<int> Conflicts { get; init; } = Array.Empty<int>();
    public int Total => Saved.Count + Pending.Count + Conflicts.Count;
    public bool IsPartial => Pending.Count + Conflicts.Count > 0;
    /// <summary>Batch numbers as they are: a range only when they follow each other.</summary>
    public static string Numbers(IReadOnlyList<int> n) => n.Count > 2 && n[^1] - n[0] == n.Count - 1 ? $"{n[0]}–{n[^1]}" : string.Join("، ", n);
    public string Describe()
    {
        if (!IsPartial) return $"حُفظت {Saved.Count} من {Total}.";
        var parts = new List<string>();
        if (Conflicts.Count > 0) parts.Add($"اكتمل الإنتاج، لكن توجد بيانات متعارضة للجبلة رقم {Numbers(Conflicts)}. تم الاحتفاظ بالسجل الأصلي وتحتاج البيانات إلى المراجعة.");
        if (Pending.Count > 0) parts.Add($"تم إنتاج {Total} خلطات، حُفظت {Saved.Count}. بانتظار إعادة الحفظ: {Numbers(Pending)}. الأوزان المعروضة للمحفوظ فقط وليست إجمالي التشغيل.");
        return string.Join(" ", parts);
    }
}
