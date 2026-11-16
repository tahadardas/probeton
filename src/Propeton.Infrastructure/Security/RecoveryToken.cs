#pragma warning disable CA1416
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Propeton.Infrastructure.Security;

/// <summary>Stable id of this PC (hash of the Windows MachineGuid). Shown on the login window so the developer can issue a recovery token for it.</summary>
public static class MachineId
{
    public static string Get()
    {
        string g = "";
        try
        {
            using var b = Microsoft.Win32.RegistryKey.OpenBaseKey(Microsoft.Win32.RegistryHive.LocalMachine, Microsoft.Win32.RegistryView.Registry64);
            using var k = b.OpenSubKey(@"SOFTWARE\Microsoft\Cryptography");
            g = k?.GetValue("MachineGuid") as string ?? "";
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or PlatformNotSupportedException or IOException) { }
        if (g.Length == 0) g = Environment.MachineName;
        var h = SHA256.HashData(Encoding.UTF8.GetBytes("propeton-machine|" + g.ToLowerInvariant()));
        var hex = Convert.ToHexString(h, 0, 8);
        return $"{hex[..4]}-{hex[4..8]}-{hex[8..12]}-{hex[12..16]}";
    }
    public static string Normalize(string s) => new string((s ?? "").Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();
}

public sealed record RecoveryClaims(string User, string Machine, DateTimeOffset Expires, string Nonce);

/// <summary>
/// Signed, machine-bound, single-use admin recovery token: "PRT1.&lt;payload&gt;.&lt;ECDSA P-256 signature&gt;". The private key stays with the developer
/// (tools/RecoveryIssuer); only the public key is compiled into the program. The new password is typed on the PC, never carried by the token.
/// </summary>
public static class RecoveryToken
{
    public const string PublicKeyB64 = "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEwBtXIQv126zhesGf+iaDZgcSmzzRGClSbuN32zOiEvEMvC601OfF8tFjbajkn/VS67z2Y/V1NBcZi4IHudWMaA==";
    public static readonly TimeSpan MaxValidity = TimeSpan.FromDays(7);

    private static string B64(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    private static byte[] FromB64(string s)
    {
        s = s.Replace('-', '+').Replace('_', '/'); s = s.PadRight(s.Length + (4 - s.Length % 4) % 4, '=');
        return Convert.FromBase64String(s);
    }

    public static string Issue(string privatePkcs8B64, string user, string machine, TimeSpan valid, DateTimeOffset now)
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(new { u = user, m = MachineId.Normalize(machine), e = now.Add(valid).ToUnixTimeSeconds(), n = Guid.NewGuid().ToString("N") });
        using var ec = ECDsa.Create(); ec.ImportPkcs8PrivateKey(Convert.FromBase64String(privatePkcs8B64), out _);
        var sig = ec.SignData(payload, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        return "PRT1." + B64(payload) + "." + B64(sig);
    }

    public static (RecoveryClaims? Claims, string? Error) Verify(string token, string machineId, DateTimeOffset now, string? publicKeyB64 = null)
    {
        try
        {
            var p = (token ?? "").Trim().Split('.');
            if (p.Length != 3 || p[0] != "PRT1") return (null, SecurityText.TokenInvalid);
            var payload = FromB64(p[1]); var sig = FromB64(p[2]);
            using var ec = ECDsa.Create(); ec.ImportSubjectPublicKeyInfo(Convert.FromBase64String(publicKeyB64 ?? PublicKeyB64), out _);
            if (!ec.VerifyData(payload, sig, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation)) return (null, SecurityText.TokenInvalid);
            using var j = JsonDocument.Parse(payload); var r = j.RootElement;
            var c = new RecoveryClaims(r.GetProperty("u").GetString() ?? "", r.GetProperty("m").GetString() ?? "", DateTimeOffset.FromUnixTimeSeconds(r.GetProperty("e").GetInt64()), r.GetProperty("n").GetString() ?? "");
            if (c.User.Length == 0 || c.Nonce.Length < 16) return (null, SecurityText.TokenInvalid);
            if (MachineId.Normalize(c.Machine) != MachineId.Normalize(machineId)) return (null, SecurityText.TokenWrongMachine);
            if (c.Expires <= now || c.Expires - now > MaxValidity) return (null, SecurityText.TokenExpired);
            return (c, null);
        }
        catch (Exception e) when (e is FormatException or CryptographicException or JsonException or KeyNotFoundException or InvalidOperationException or ArgumentException)
        { return (null, SecurityText.TokenInvalid); }
    }
}
