// Targeted checks for the 0.10.57 maintenance release. Only the selected cases are built and run.
//   dotnet run --project tests/Propeton.Maintenance -c Release -- --only <group or T01,T02…>
// Temporary SQLite and a fake PLC only: no real port, no plant data.
using System.Diagnostics;

var cases = Registry.All;
// the whole selection is settled before anything is built or run
IReadOnlyList<string> ids = cases.Keys.ToArray();
if (args.Length > 0)
{
    // PowerShell hands an unquoted T17,T18 over as separate arguments
    if (args.Length < 2 || args[0] != "--only") { Console.WriteLine("usage: --only <T01[,T02…] or group>"); return 2; }
    if (Selection.Resolve(string.Join(",", args.Skip(1)), cases.Keys, out var error) is not { } picked) { Console.WriteLine(error); return 2; }
    ids = picked;
}
var chosen = ids.Select(id => (Name: id, Run: cases[id])).ToArray();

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
Console.WriteLine($"Selected: {chosen.Length}  Passed: {passed}  Failed: {failed}  Elapsed Time: {watch.Elapsed.TotalSeconds:0.0} s");
return failed > 0 ? 1 : passed == 0 ? 3 : 0;

/// <summary>Every case there is, by number.</summary>
static class Registry
{
    public static readonly Dictionary<string, Action> All = new()
{
    ["T01"] = Cases.T01, ["T02"] = Cases.T02, ["T03"] = Cases.T03, ["T04"] = Cases.T04, ["T05"] = Cases.T05, ["T06"] = Cases.T06,
    ["T07"] = Cases.T07, ["T08"] = Cases.T08, ["T09"] = Cases.T09, ["T10"] = Cases.T10, ["T11"] = Cases.T11, ["T12"] = Cases.T12,
    ["T13"] = Cases.T13, ["T14"] = Cases.T14, ["T15"] = Cases.T15, ["T16"] = Cases.T16, ["T17"] = Cases.T17, ["T18"] = Cases.T18,
    ["T19"] = Cases.T19, ["T20"] = Cases.T20, ["T21"] = Cases.T21, ["T22"] = Cases.T22,
    ["T23"] = Cases.T23, ["T24"] = Cases.T24, ["T25"] = Cases.T25, ["T26"] = Cases.T26, ["T27"] = Cases.T27, ["T28"] = Cases.T28,
    ["T29"] = Cases.T29, ["T30"] = Cases.T30, ["T31"] = Cases.T31, ["T32"] = Cases.T32, ["T33"] = Cases.T33, ["T34"] = Cases.T34,
    ["T35"] = Cases.T35, ["T36"] = Cases.T36, ["T37"] = Cases.T37, ["T38"] = Cases.T38, ["T39"] = Cases.T39,
    ["T40"] = Cases.T40, ["T41"] = Cases.T41, ["T42"] = Cases.T42, ["T43"] = Cases.T43, ["T44"] = Cases.T44, ["T45"] = Cases.T45, ["T46"] = Cases.T46, ["T47"] = Cases.T47,
    ["T48"] = Cases.T48, ["T49"] = Cases.T49, ["T50"] = Cases.T50, ["T51"] = Cases.T51, ["T52"] = Cases.T52, ["T53"] = Cases.T53, ["T54"] = Cases.T54, ["T55"] = Cases.T55, ["T56"] = Cases.T56, ["T57"] = Cases.T57,
};
}
