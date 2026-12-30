namespace Propeton.Desktop.ViewModels;

/// <summary>A finished run as stored: which batches are in the database, which still wait in a file, and how good their weights are.</summary>
public sealed record RunSummary(IReadOnlyList<int> Saved, IReadOnlyList<int> Pending, string MeasurementQuality)
{
    public int Total => Saved.Count + Pending.Count;
    public bool IsPartial => Pending.Count > 0;
    /// <summary>Batch numbers as they are: a range only when they follow each other.</summary>
    public static string Numbers(IReadOnlyList<int> n) => n.Count > 2 && n[^1] - n[0] == n.Count - 1 ? $"{n[0]}–{n[^1]}" : string.Join("، ", n);
    public string Describe() => !IsPartial ? $"حُفظت {Saved.Count} من {Total}."
        : $"تم إنتاج {Total} خلطات، حُفظت {Saved.Count}. بانتظار إعادة الحفظ: {Numbers(Pending)}. الأوزان المعروضة للمحفوظ فقط وليست إجمالي التشغيل.";
}
