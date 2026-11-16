#pragma warning disable CA1416
using System.Text;

namespace Propeton.Infrastructure.Security;

public sealed record LicenseStatus(LicenseState State, string MachineId, DateTimeOffset? Expires)
{
    public bool Ok => State == LicenseState.Active;
}

/// <summary>
/// Startup licence check. The activation code is kept next to the database (%LOCALAPPDATA%\PropetonNext\license.key). A "seen" high-water file keeps the
/// latest date the program has ever observed, so turning the PC clock back cannot extend an expired licence (expiry is tested against max(now, seen)).
/// Nothing here can be bypassed by editing these files: a forged or machine-mismatched code fails the signature/machine check in <see cref="LicenseToken"/>.
/// </summary>
public sealed class LicenseGate
{
    private readonly string _dir, _keyFile, _seenFile;
    private readonly string? _publicKeyOverride;

    public LicenseGate(string? dataDir = null, string? publicKeyOverride = null)
    {
        _dir = dataDir ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PropetonNext");
        _keyFile = Path.Combine(_dir, "license.key");
        _seenFile = Path.Combine(_dir, "license.seen");
        _publicKeyOverride = publicKeyOverride;
    }

    public string MachineId => Security.MachineId.Get();

    /// <summary>Latest instant the program has ever run at, so expiry survives a clock set backwards. Advanced on every evaluation.</summary>
    private DateTimeOffset Monotonic(DateTimeOffset now)
    {
        DateTimeOffset seen = now;
        try { if (File.Exists(_seenFile) && long.TryParse(File.ReadAllText(_seenFile).Trim(), out var s)) seen = DateTimeOffset.FromUnixTimeSeconds(s); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        var eff = now > seen ? now : seen;
        try { Directory.CreateDirectory(_dir); File.WriteAllText(_seenFile, eff.ToUnixTimeSeconds().ToString()); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        return eff;
    }

    public LicenseStatus Evaluate(DateTimeOffset now)
    {
        var eff = Monotonic(now);
        string machine = MachineId;
        string code = "";
        try { if (File.Exists(_keyFile)) code = File.ReadAllText(_keyFile, Encoding.UTF8).Trim(); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        if (code.Length == 0) return new(LicenseState.NeedsActivation, machine, null);
        var (claims, state) = LicenseToken.Verify(code, machine, _publicKeyOverride);
        if (state != LicenseState.Active || claims is null) return new(state, machine, null);
        if (claims.Expires <= eff) return new(LicenseState.Expired, machine, claims.Expires);
        return new(LicenseState.Active, machine, claims.Expires);
    }

    /// <summary>Validates an activation code typed by the developer and, if good for this machine and not expired, stores it. Returns the resulting status.</summary>
    public LicenseStatus Activate(string code, DateTimeOffset now)
    {
        var eff = Monotonic(now);
        string machine = MachineId;
        var (claims, state) = LicenseToken.Verify(code, machine, _publicKeyOverride);
        if (state != LicenseState.Active || claims is null) return new(state, machine, null);
        if (claims.Expires <= eff) return new(LicenseState.Expired, machine, claims.Expires);
        try { Directory.CreateDirectory(_dir); File.WriteAllText(_keyFile, code.Trim(), Encoding.UTF8); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return new(LicenseState.NeedsActivation, machine, null); }
        return new(LicenseState.Active, machine, claims.Expires);
    }
}
