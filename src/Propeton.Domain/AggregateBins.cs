namespace Propeton.Domain;

/// <summary>The four aggregate bins by their material, in PLC order (AG1..AG4). Messages name them, never by number.</summary>
public static class AggregateBins
{
    public static readonly string[] Names = { "الرمل", "المازار", "الفولي", "العدسية" };
    public static string Bin(int index) => "بنكر " + Names[index];
}
