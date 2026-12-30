/// <summary>Which cases a «--only» value asks for. Pure: it runs nothing and builds nothing.</summary>
static class Selection
{
    private static string[] Range(int from, int to) => Enumerable.Range(from, to - from + 1).Select(n => $"T{n:00}").ToArray();
    public static readonly IReadOnlyDictionary<string, string[]> Groups = new Dictionary<string, string[]>
    {
        ["consumption-reconcile"] = Range(1, 3), ["consumption-conflict"] = Range(4, 7), ["scale-freshness"] = Range(8, 10),
        ["materials-staleness"] = Range(11, 12), ["serial-timing"] = Range(13, 14), ["theme-resources"] = Range(15, 16),
        ["maintenance-0.10.57"] = Range(1, 16), ["maintenance-0.10.58"] = Range(17, 22), ["maintenance-0.10.59"] = Range(23, 39), ["maintenance-0.10.60"] = Range(40, 47), ["maintenance-0.10.61"] = Range(48, 57),
    };

    /// <summary>Numbers and group names separated by commas, each case once; null when any part is empty or unknown.</summary>
    public static IReadOnlyList<string>? Resolve(string value, IEnumerable<string> known, out string error)
    {
        var all = known.ToHashSet(StringComparer.Ordinal); var picked = new List<string>(); error = "";
        foreach (var part in value.Split(',').Select(x => x.Trim()))
        {
            if (Groups.TryGetValue(part, out var group)) picked.AddRange(group);
            else if (all.Contains(part)) picked.Add(part);
            else { error = $"unknown or empty test: «{part}». Known: T01…, {string.Join(", ", Groups.Keys)}"; return null; }
        }
        return picked.Distinct().ToArray();
    }
}
