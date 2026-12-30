using System.Reflection;
using Microsoft.Data.Sqlite;
using Propeton.Desktop.ViewModels;
using Propeton.Domain;
using Propeton.Infrastructure.Database;
using Propeton.Infrastructure.Plc;
using Propeton.Infrastructure.Recovery;
using Propeton.TestSupport;

/// <summary>A temporary database, recovery folder and (when asked) a view model on a fake PLC.</summary>
sealed class Rig : IDisposable
{
    public readonly string Dir = Path.Combine(Path.GetTempPath(), "propeton-mt-" + Guid.NewGuid().ToString("N"));
    public readonly SqlitePlantStore Store;
    private MonitorViewModel? _vm; private TagCatalog? _cat;
    public readonly FakeHostLinkPlc Plc = new();
    public RecoveryFiles Files { get; }

    public Rig()
    {
        Directory.CreateDirectory(Dir);
        Store = new SqlitePlantStore(Path.Combine(Dir, "t.sqlite")); Store.Initialize();
        Files = new RecoveryFiles(Path.Combine(Dir, "recovery"));
    }
    public TagCatalog Catalog => _cat ??= TagCatalog.LoadEmbedded();
    public MonitorViewModel Vm => _vm ??= new MonitorViewModel(Catalog, Store, new SettingsService(Store), (_, a) => SerialTransportFactory.Wrap(Plc, a)) { LicenceCheck = () => true, Recovery = Files };

    public object? Query(string sql)
    {
        using var c = new SqliteConnection($"Data Source={Path.Combine(Dir, "t.sqlite")};Pooling=False"); c.Open();
        using var q = c.CreateCommand(); q.CommandText = sql; return q.ExecuteScalar();
    }
    public long Count(string sql) => Convert.ToInt64(Query(sql));
    public IReadOnlyList<ConsumptionRecord> Records => Store.LoadConsumption(DateTimeOffset.MinValue, DateTimeOffset.MaxValue);
    public void Dispose()
    {
        try { _vm?.Disconnect(); SqliteConnection.ClearAllPools(); Directory.Delete(Dir, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}

static class T
{
    private const BindingFlags All = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    public static object? Call(object on, string method, params object?[] args) =>
        (on.GetType().GetMethod(method, All) ?? throw new MissingMethodException(method)).Invoke(on, args);
    public static void Set(object on, string property, object value) =>
        (on.GetType().GetProperty(property, All) ?? throw new MissingMemberException(property)).SetValue(on, value);
    public static object? Get(object on, string property) =>
        (on.GetType().GetProperty(property, All) ?? throw new MissingMemberException(property)).GetValue(on);
    public static T2 Static<T2>(Type type, string field) => (T2)(type.GetField(field, All)?.GetValue(null) ?? throw new MissingFieldException(field));
    public static void True(bool ok, string what) { if (!ok) throw new Exception(what); }
    public static void Equal<V>(V expected, V actual, string what) { if (!Equals(expected, actual)) throw new Exception($"{what}: expected {expected}, got {actual}"); }
    public static void Wait(Task task) => task.GetAwaiter().GetResult();

    private static readonly DateTimeOffset Start = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);
    public static ConsumptionRecord Rec(int batch, decimal m3, decimal kg, string status = "COMPLETE", string run = "run-1") =>
        new(0, null, batch, Start.AddMinutes(batch), Start.AddMinutes(batch + 1), status, "R1", m3, "c", "s", "t", "d", "1", 1,
            new[] { new ConsumptionItem("AGG", "رمل 1", kg, kg) }) { RunKey = run };
}
