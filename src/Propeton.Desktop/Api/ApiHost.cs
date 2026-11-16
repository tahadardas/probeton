using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;
using Propeton.Domain;
using Propeton.Infrastructure.Api;
using Propeton.Infrastructure.Database;

namespace Propeton.Desktop.Api;

/// <summary>Owns the read-only status API: starts/stops it from the settings and builds the JSON from data the program already holds (never touches the PLC).</summary>
public sealed class ApiHost : IDisposable
{
    private readonly SqlitePlantStore _store; private readonly SettingsService _settings; private readonly Func<PlantSnapshot?> _snapshot;
    private readonly StatusApiServer _server; private string _token;
    public static string TokenPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PropetonNext", "api.token");
    public string LastError { get; private set; } = "";
    public string Token => _token;
    public bool Running => _server.Running; public int Port => _server.Port; public bool LanOpen => _server.LanOpen;
    public event Action? StateChanged;

    public ApiHost(SqlitePlantStore store, SettingsService settings, Func<PlantSnapshot?> snapshot)
    {
        _store = store; _settings = settings; _snapshot = snapshot; _token = ApiToken.LoadOrCreate(TokenPath);
        _server = new StatusApiServer(Route, () => _token);
    }

    /// <summary>Starts, stops or restarts the server to match the settings (off by default).</summary>
    public void Apply()
    {
        bool want = _settings.GetBool("api.enabled"); int port = _settings.GetInt("api.port"); bool lan = _settings.GetBool("api.allow_lan");
        LastError = "";
        try
        {
            if (!want) _server.Stop();
            else if (!_server.Running || _server.Port != port || _server.LanOpen != lan) _server.Start(port, lan);
        }
        catch (Exception ex) { _server.Stop(); LastError = ex.Message; }
        StateChanged?.Invoke();
    }

    public void RegenerateToken() { _token = ApiToken.Regenerate(TokenPath); StateChanged?.Invoke(); }

    public IReadOnlyList<string> Urls()
    {
        if (!Running) return Array.Empty<string>();
        var l = new List<string> { $"http://127.0.0.1:{Port}/m" };
        if (LanOpen)
            try
            {
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback))
                    foreach (var a in ni.GetIPProperties().UnicastAddresses.Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork)) l.Add($"http://{a.Address}:{Port}/m");
            }
            catch { }
        return l;
    }

    private static readonly JsonSerializerOptions Opt = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = false };
    private static ApiResponse Ok(object o) => new(200, "application/json; charset=utf-8", JsonSerializer.Serialize(o, Opt));

    private static string Q(string query, string name)
    {
        foreach (var kv in query.Split('&', StringSplitOptions.RemoveEmptyEntries)) { var p = kv.Split('=', 2); if (p.Length == 2 && p[0] == name) return Uri.UnescapeDataString(p[1]); }
        return "";
    }
    private static int QInt(string query, string name, int def, int min, int max) => int.TryParse(Q(query, name), out var v) ? Math.Clamp(v, min, max) : def;
    private static decimal R(decimal v, int d = 2) => Math.Round(v, d);

    /// <summary>Per-batch summary: totals, targets, mix grade (cement per m3, water/cement) and the largest deviation from target.</summary>
    private static object Summary(ConsumptionRecord r)
    {
        decimal vol = r.VolumeM3, cem = r.Actual("CEM"), wat = r.Actual("WAT"), cemT = r.Target("CEM") ?? 0;
        decimal? maxDev = null;
        foreach (var i in r.Items.Where(x => x.TargetKg is > 0)) { var d = Math.Abs((i.ActualKg - i.TargetKg!.Value) / i.TargetKg.Value * 100m); if (maxDev is null || d > maxDev) maxDev = d; }
        return new
        {
            id = r.DbId, batchNo = r.BatchNo, startedUtc = r.StartedUtc, endedUtc = r.EndedUtc, status = r.Status, recipe = r.Recipe, volumeM3 = R(vol), customer = r.Customer, site = r.Site, truck = r.Truck, driver = r.Driver, orderNo = r.OrderNo,
            actualKg = new { aggregates = R(r.Actual("AGG")), cement = R(cem), water = R(wat), additive = R(r.Actual("ADD")) },
            targetKg = new { aggregates = r.Target("AGG"), cement = r.Target("CEM"), water = r.Target("WAT"), additive = r.Target("ADD") },
            grade = new { cementKgPerM3 = vol > 0 ? R(cem / vol, 1) : (decimal?)null, targetCementKgPerM3 = vol > 0 && cemT > 0 ? R(cemT / vol, 1) : (decimal?)null, waterCementRatio = cem > 0 ? R(wat / cem, 3) : (decimal?)null },
            maxDeviationPct = maxDev is null ? (decimal?)null : R(maxDev.Value, 1)
        };
    }

    private ApiResponse? Route(string path, string query)
    {
        switch (path)
        {
            case "/m": return new ApiResponse(200, "text/html; charset=utf-8", ApiPage.Html);
            case "/api/v1/status":
                {
                    var p = _snapshot();
                    return Ok(new { time = DateTimeOffset.UtcNow, plcConnected = p?.Connected ?? false, mode = p?.Mode ?? "", phase = p?.Phase.ToString() ?? "", message = p?.Message ?? "", progressPercent = p?.ProgressPercent ?? 0, targetKg = p?.TargetKg ?? 0,
                        weights = new { aggregateKg = p?.AggregateKg ?? 0, cementKg = p?.CementKg ?? 0, waterKg = p?.WaterKg ?? 0, additiveGrams = p?.AdditiveGrams ?? 0 } });
                }
            case "/api/v1/silos":
                {
                    decimal cap = _settings.GetInt("silo.capacity_t");
                    return Ok(new { capacityTons = cap, note = "ledger estimate (opening + purchases - poured), not a sensor reading", silos = _store.GetCementForecast().Select(f => new { silo = f.Silo, balanceTons = Math.Round(f.BalanceKg / 1000m, 3), avgPerBatchTons = Math.Round(f.AvgPerBatchKg / 1000m, 3), batchesLeft = f.BatchesLeft }) });
                }
            case "/api/v1/notifications":
                {
                    bool all = Q(query, "all") == "1";
                    return Ok(new { items = _store.GetNotifications(!all, QInt(query, "limit", all ? 300 : 50, 1, 1000)).Select(n => new { code = n.Code, severity = n.Severity.ToString(), title = n.Title, message = n.Message, firstSeen = n.FirstSeen, lastSeen = n.LastSeen, occurrences = n.Occurrences, active = n.Active, acknowledged = n.AckedAt != null, ackedBy = n.AckedBy }) });
                }
            case "/api/v1/maintenance/due":
                return Ok(new
                {
                    items = _store.GetPlanStatuses(DateTime.Today, _settings.GetInt("maint.soon_percent") / 100m).Where(s => s.State != DueState.Ok)
                        .Select(s => new { equipment = s.EquipmentName, task = s.Plan.Task, state = s.State.ToString(), detail = s.Detail })
                });
            case "/api/v1/maintenance/log":
                return Ok(new
                {
                    items = _store.ListMaintEvents(null, null, null, false, QInt(query, "limit", 100, 1, 500)).Select(e => new
                    {
                        id = e.Id, equipment = e.EquipmentName, kind = e.Kind.ToString(), performedAt = e.PerformedAt, technician = e.Technician, description = e.Description, lubricant = e.Lubricant, lubePoint = e.LubePoint, downtimeMin = e.DowntimeMin,
                        parts = e.Parts.Select(x => new { name = x.Name, partNo = x.PartNo, qty = x.Qty, unit = x.Unit })
                    })
                });
            case "/api/v1/recipes":
                return Ok(new { items = _store.GetRecipeForms().Select(f => new { code = f.Code, name = f.Name, aggregatesKg = f.AggregatesKg, cementKg = f.CementKg, waterKg = f.WaterKg, additiveKg = f.AdditiveKg, yieldM3 = f.YieldM3, totalKg = f.TotalKg }) });
            case "/api/v1/batches/today":
                {
                    var from = new DateTimeOffset(DateTime.Today); var rows = _store.LoadConsumption(from.ToUniversalTime(), from.AddDays(1).ToUniversalTime()).Where(r => r.Status.StartsWith("COMPLETE", StringComparison.Ordinal)).ToList();
                    return Ok(new { batches = rows.Count, volumeM3 = Math.Round(rows.Sum(r => r.VolumeM3), 2), last = rows.OrderByDescending(r => r.StartedUtc).Select(r => new { batchNo = r.BatchNo, recipe = r.Recipe, startedUtc = r.StartedUtc }).FirstOrDefault() });
                }
            case "/api/v1/batches":
                {
                    // ?days=N (default 7) or ?from=yyyy-MM-dd&to=yyyy-MM-dd ; ?limit= (default 300)
                    DateTime to = DateTime.TryParse(Q(query, "to"), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var t) ? t.Date.AddDays(1) : DateTime.Today.AddDays(1);
                    DateTime from = DateTime.TryParse(Q(query, "from"), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var f) ? f.Date : to.AddDays(-QInt(query, "days", 7, 1, 3660));
                    var rows = _store.LoadConsumption(new DateTimeOffset(from).ToUniversalTime(), new DateTimeOffset(to).ToUniversalTime()).OrderByDescending(r => r.StartedUtc).Take(QInt(query, "limit", 300, 1, 2000)).ToList();
                    var done = rows.Where(r => r.Status.StartsWith("COMPLETE", StringComparison.Ordinal)).ToList();
                    return Ok(new { from, to = to.AddDays(-1), count = rows.Count, completed = done.Count, volumeM3 = R(done.Sum(r => r.VolumeM3)), items = rows.Select(Summary) });
                }
            default:
                if (path.StartsWith("/api/v1/batches/", StringComparison.Ordinal) && int.TryParse(path[16..], out var id))
                {
                    var r = _store.LoadConsumption(DateTimeOffset.MinValue.AddYears(1), DateTimeOffset.MaxValue.AddYears(-1)).FirstOrDefault(x => x.DbId == id);
                    if (r is null) return null;
                    return Ok(new
                    {
                        summary = Summary(r), weightDivisor = r.WeightDivisor,
                        items = r.Items.Select(i => new { group = i.Group, material = i.Material, targetKg = i.TargetKg, actualKg = R(i.ActualKg), deviationKg = i.TargetKg is null ? (decimal?)null : R(i.ActualKg - i.TargetKg.Value), deviationPct = i.TargetKg is > 0 ? R((i.ActualKg - i.TargetKg.Value) / i.TargetKg.Value * 100m, 1) : (decimal?)null })
                    });
                }
                return null;
        }
    }

    public void Dispose() => _server.Dispose();
}
