using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace Propeton.Infrastructure.Api;

public sealed record ApiResponse(int Status, string ContentType, string Body, string? Allow = null);

/// <summary>Access token for the read-only status API. Lives in its own file (not in the settings table) so it never lands in the settings audit trail.</summary>
public static class ApiToken
{
    public static string LoadOrCreate(string path)
    {
        try { if (File.Exists(path)) { var t = File.ReadAllText(path).Trim(); if (t.Length >= 32) return t; } } catch { }
        return Regenerate(path);
    }
    public static string Regenerate(string path)
    {
        var t = Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, t); return t;
    }
}

/// <summary>
/// Minimal read-only HTTP server for showing plant state on a phone or another system. It cannot reach the PLC: it only calls the supplied route
/// function, which returns data the program already holds. GET only; every data route needs the token; no CORS; small request limits.
/// Plain HTTP: use it on a trusted network only.
/// </summary>
public sealed class StatusApiServer : IDisposable
{
    public const int MaxHeadBytes = 8192, MaxTargetChars = 1024, MaxConnections = 8, ReadTimeoutMs = 5000;
    private readonly Func<string, string, ApiResponse?> _routes; private readonly Func<string> _token; private TcpListener? _listener; private CancellationTokenSource? _cts; private int _active;
    public int Port { get; private set; } public bool Running => _listener != null; public bool LanOpen { get; private set; }

    public StatusApiServer(Func<string, string, ApiResponse?> routes, Func<string> token) { _routes = routes; _token = token; }

    public void Start(int port, bool allowLan)
    {
        Stop();
        var l = new TcpListener(allowLan ? IPAddress.Any : IPAddress.Loopback, port); l.Start(); _listener = l; Port = port; LanOpen = allowLan; _cts = new CancellationTokenSource();
        var ct = _cts.Token; _ = Task.Run(() => AcceptLoop(l, ct));
    }

    public void Stop() { try { _cts?.Cancel(); } catch { } try { _listener?.Stop(); } catch { } _listener = null; _cts = null; }
    public void Dispose() => Stop();

    private async Task AcceptLoop(TcpListener l, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient c;
            try { c = await l.AcceptTcpClientAsync(ct); } catch { return; }
            if (Interlocked.Increment(ref _active) > MaxConnections) { Interlocked.Decrement(ref _active); c.Dispose(); continue; }
            _ = Task.Run(async () => { try { await Serve(c, ct); } catch { } finally { c.Dispose(); Interlocked.Decrement(ref _active); } }, ct);
        }
    }

    private async Task Serve(TcpClient c, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct); cts.CancelAfter(ReadTimeoutMs);
        var s = c.GetStream(); var buf = new byte[MaxHeadBytes]; int n = 0; string head = "";
        while (n < buf.Length)
        {
            int r = await s.ReadAsync(buf.AsMemory(n), cts.Token); if (r <= 0) break; n += r;
            head = Encoding.ASCII.GetString(buf, 0, n); if (head.Contains("\r\n\r\n", StringComparison.Ordinal)) break;
        }
        var resp = head.Contains("\r\n\r\n", StringComparison.Ordinal) ? Dispatch(head, _token(), _routes) : new ApiResponse(431, "text/plain; charset=utf-8", "request too large or incomplete");
        var body = Encoding.UTF8.GetBytes(resp.Body);
        var h = $"HTTP/1.1 {resp.Status} {Reason(resp.Status)}\r\nContent-Type: {resp.ContentType}\r\nContent-Length: {body.Length}\r\nConnection: close\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\n"
            + (resp.ContentType.StartsWith("text/html", StringComparison.Ordinal) ? "Content-Security-Policy: default-src 'none'; style-src 'unsafe-inline'; script-src 'unsafe-inline'; connect-src 'self'\r\n" : "")
            + (resp.Allow is null ? "" : "Allow: " + resp.Allow + "\r\n") + "\r\n";
        await s.WriteAsync(Encoding.ASCII.GetBytes(h), cts.Token); await s.WriteAsync(body, cts.Token);
    }

    private static string Reason(int code) => code switch { 200 => "OK", 400 => "Bad Request", 401 => "Unauthorized", 404 => "Not Found", 405 => "Method Not Allowed", 431 => "Request Header Fields Too Large", _ => "Error" };

    /// <summary>Pure request handling (no sockets), so it can be tested. Public routes: /health and the static page /m. Everything else needs the token.</summary>
    public static ApiResponse Dispatch(string head, string token, Func<string, string, ApiResponse?> routes)
    {
        var lines = head.Split("\r\n"); var first = lines[0].Split(' ');
        if (first.Length != 3 || !first[2].StartsWith("HTTP/", StringComparison.Ordinal)) return Json(400, "{\"error\":\"bad request\"}");
        if (first[0] != "GET") return new ApiResponse(405, "application/json; charset=utf-8", "{\"error\":\"read only: GET only\"}", "GET");
        var target = first[1]; if (target.Length > MaxTargetChars || !target.StartsWith('/')) return Json(400, "{\"error\":\"bad request\"}");
        int q = target.IndexOf('?'); var path = q < 0 ? target : target[..q]; var query = q < 0 ? "" : target[(q + 1)..];
        if (path.Length > 1) path = path.TrimEnd('/');
        if (path == "/health") return Json(200, "{\"ok\":true}");
        if (path == "/m") { var page = routes(path, ""); return page ?? Json(404, "{\"error\":\"not found\"}"); }
        string? given = null;
        foreach (var l in lines.Skip(1)) if (l.StartsWith("Authorization:", StringComparison.OrdinalIgnoreCase)) { var v = l[14..].Trim(); if (v.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) given = v[7..].Trim(); }
        if (given is null) foreach (var kv in query.Split('&')) { var p = kv.Split('=', 2); if (p.Length == 2 && p[0] == "key") given = Uri.UnescapeDataString(p[1]); }
        if (given is null || token.Length == 0 || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(given), Encoding.UTF8.GetBytes(token))) return Json(401, "{\"error\":\"unauthorized\"}");
        try { return routes(path, query) ?? Json(404, "{\"error\":\"not found\"}"); } catch { return Json(500, "{\"error\":\"internal\"}"); }
    }

    private static ApiResponse Json(int status, string body) => new(status, "application/json; charset=utf-8", body);
}
