#pragma warning disable CA1416
using System.Security.Cryptography;
using System.Text.Json;

namespace Propeton.Infrastructure.Security;

/// <summary>What a verified license grants: the machine it is bound to and when it stops being valid.</summary>
public sealed record LicenseClaims(string Machine, DateTimeOffset Expires, DateTimeOffset Issued, string Nonce);

public enum LicenseState { Active, NeedsActivation, Expired, WrongMachine }

/// <summary>
/// Signed, machine-bound, expiring activation code: "PLIC1.&lt;payload&gt;.&lt;ECDSA P-256 signature&gt;". The private key stays with the developer
/// (tools/RecoveryIssuer license ...); only the public key is compiled in. A code issued for one PC never verifies on another, and it stops working
/// after its expiry, so the program must be re-activated by the developer. The code carries no password and no recoverable secret.
/// </summary>
public static class LicenseToken
{
    // Public key of the LICENSE signing pair (private half: secrets/license_private.key, never shipped). Distinct from the recovery key.
    public const string PublicKeyB64 = "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEITG00aFjoCHjW3iY1+BEre1vM09rdJyJyeQJ8LpWglUZkYFsSvLl+ohzUqCyw8bXHAzlPoCC3HHr0N9bMCDjFg==";
    public static readonly TimeSpan MaxValidity = TimeSpan.FromDays(2000);   // the developer chooses the real length when issuing (default one year)

    private static string B64(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    private static byte[] FromB64(string s)
    {
        s = s.Replace('-', '+').Replace('_', '/'); s = s.PadRight(s.Length + (4 - s.Length % 4) % 4, '=');
        return Convert.FromBase64String(s);
    }

    public static string Issue(string privatePkcs8B64, string machine, TimeSpan valid, DateTimeOffset now)
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(new { m = MachineId.Normalize(machine), e = now.Add(valid).ToUnixTimeSeconds(), i = now.ToUnixTimeSeconds(), n = Guid.NewGuid().ToString("N") });
        using var ec = ECDsa.Create(); ec.ImportPkcs8PrivateKey(Convert.FromBase64String(privatePkcs8B64), out _);
        var sig = ec.SignData(payload, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        return "PLIC1." + B64(payload) + "." + B64(sig);
    }

    /// <summary>Checks the signature and that the code belongs to THIS machine. Does NOT check expiry (the caller does, using a monotonic clock).</summary>
    public static (LicenseClaims? Claims, LicenseState State) Verify(string code, string machineId, string? publicKeyB64 = null)
    {
        try
        {
            var p = (code ?? "").Trim().Split('.');
            if (p.Length != 3 || p[0] != "PLIC1") return (null, LicenseState.NeedsActivation);
            var payload = FromB64(p[1]); var sig = FromB64(p[2]);
            using var ec = ECDsa.Create(); ec.ImportSubjectPublicKeyInfo(Convert.FromBase64String(publicKeyB64 ?? PublicKeyB64), out _);
            if (!ec.VerifyData(payload, sig, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation)) return (null, LicenseState.NeedsActivation);
            using var j = JsonDocument.Parse(payload); var r = j.RootElement;
            var c = new LicenseClaims(r.GetProperty("m").GetString() ?? "", DateTimeOffset.FromUnixTimeSeconds(r.GetProperty("e").GetInt64()),
                DateTimeOffset.FromUnixTimeSeconds(r.GetProperty("i").GetInt64()), r.GetProperty("n").GetString() ?? "");
            if (c.Nonce.Length < 16 || c.Expires - c.Issued > MaxValidity) return (null, LicenseState.NeedsActivation);
            if (MachineId.Normalize(c.Machine) != MachineId.Normalize(machineId)) return (null, LicenseState.WrongMachine);
            return (c, LicenseState.Active);
        }
        catch (Exception e) when (e is FormatException or CryptographicException or JsonException or KeyNotFoundException or InvalidOperationException or ArgumentException)
        { return (null, LicenseState.NeedsActivation); }
    }
}
