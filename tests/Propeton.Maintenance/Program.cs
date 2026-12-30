// Targeted checks for the 0.10.57 maintenance release. Only the selected cases are built and run.
//   dotnet run --project tests/Propeton.Maintenance -c Release -- --only <group>
// Temporary SQLite and a fake PLC only: no real port, no plant data.
using System.Diagnostics;

var groups = new Dictionary<string, (string Name, Action Run)[]>
{
    ["consumption-reconcile"] = [("T01", Cases.T01), ("T02", Cases.T02), ("T03", Cases.T03)],
    ["consumption-conflict"] = [("T04", Cases.T04), ("T05", Cases.T05), ("T06", Cases.T06), ("T07", Cases.T07)],
    ["scale-freshness"] = [("T08", Cases.T08), ("T09", Cases.T09), ("T10", Cases.T10)],
    ["materials-staleness"] = [("T11", Cases.T11), ("T12", Cases.T12)],
    ["serial-timing"] = [("T13", Cases.T13), ("T14", Cases.T14)],
    ["theme-resources"] = [("T15", Cases.T15), ("T16", Cases.T16)],
};
var all = groups.Values.SelectMany(x => x).ToArray();
(string Name, Action Run)[] chosen = all;
if (args.Length > 0)
{
    if (args.Length != 2 || args[0] != "--only") { Console.WriteLine("usage: --only <group>"); return 2; }
    if (args[1] == "maintenance-0.10.57") chosen = all;
    else if (groups.TryGetValue(args[1], out var g)) chosen = g;
    else { Console.WriteLine($"unknown test group: {args[1]}. Known: maintenance-0.10.57, {string.Join(", ", groups.Keys)}"); return 2; }
}

int passed = 0, failed = 0; var watch = Stopwatch.StartNew();
var thread = new Thread(() =>
{
    foreach (var (name, run) in chosen)
    {
        try { run(); Console.WriteLine("PASS " + name); passed++; }
        catch (Exception ex) { var e = ex is System.Reflection.TargetInvocationException t ? t.InnerException! : ex; Console.WriteLine($"FAIL {name}: {e.Message}"); failed++; }
    }
});
thread.SetApartmentState(ApartmentState.STA); thread.Start(); thread.Join();
Console.WriteLine($"{passed} passed, {failed} failed, {chosen.Length} selected, {watch.Elapsed.TotalSeconds:0.0} s");
return failed > 0 ? 1 : passed == 0 ? 3 : 0;
