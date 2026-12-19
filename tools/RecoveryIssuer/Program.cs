using System.Security.Cryptography;
using Propeton.Infrastructure.Security;

// Developer tool (never shipped). Issues machine-bound, expiring recovery tokens.
//   RecoveryIssuer genkey <private-key-file>                     -> creates the key pair, prints the public key to compile into RecoveryToken.PublicKeyB64
//   RecoveryIssuer issue <private-key-file> <user> <machine-id> [hours]
//   RecoveryIssuer license <license-private-key-file> <machine-id> [days=365]   -> yearly activation code bound to that PC
//   RecoveryIssuer encryptkey <plain-key-file> <password> <out-.enc-file>         -> password-encrypt the signing key (never stores plaintext)
//   RecoveryIssuer checkenc   <.enc-file> <password>                              -> decrypt and confirm it matches the app public key
if (args.Length >= 1 && args[0] == "machineid") { Console.WriteLine(MachineId.Get()); return 0; }
if (args.Length < 2) { Console.WriteLine("usage: genkey <file> | issue <file> <user> <machine-id> [hours=48] | license <file> <machine-id> [days=365]"); return 1; }
if (args[0] == "genkey")
{
    using var ec = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(args[1]))!);
    File.WriteAllText(args[1], Convert.ToBase64String(ec.ExportPkcs8PrivateKey()));
    Console.WriteLine("PUBLIC=" + Convert.ToBase64String(ec.ExportSubjectPublicKeyInfo()));
    return 0;
}
if (args[0] == "issue" && args.Length >= 4)
{
    double hours = args.Length > 4 && double.TryParse(args[4], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var h) ? h : 48;
    Console.WriteLine(RecoveryToken.Issue(File.ReadAllText(args[1]).Trim(), args[2], args[3], TimeSpan.FromHours(hours), DateTimeOffset.UtcNow));
    return 0;
}
if (args[0] == "license" && args.Length >= 3)
{
    double days = args.Length > 3 && double.TryParse(args[3], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var dd) ? dd : 365;
    Console.WriteLine(LicenseToken.Issue(File.ReadAllText(args[1]).Trim(), args[2], TimeSpan.FromDays(days), DateTimeOffset.UtcNow));
    return 0;
}
if (args[0] == "liccheck" && args.Length >= 2) { var (_, st) = LicenseToken.Verify(args[1], MachineId.Get()); Console.WriteLine(st == LicenseState.Active ? "ACTIVE-THIS-MACHINE" : st.ToString()); return st == LicenseState.Active ? 0 : 2; }
if (args[0] == "encryptkey" && args.Length >= 4)
{
    File.WriteAllText(args[3], EncryptedKey.Encrypt(File.ReadAllText(args[1]).Trim(), args[2]));
    Console.WriteLine("ENCRYPTED -> " + args[3]);
    return 0;
}
if (args[0] == "checkenc" && args.Length >= 3)
{
    var plain = EncryptedKey.Decrypt(File.ReadAllText(args[1]).Trim(), args[2]);
    if (plain is null) { Console.WriteLine("BAD-PASSWORD-OR-FILE"); return 2; }
    var probe = LicenseToken.Issue(plain, "TEST-TEST-TEST-TEST", TimeSpan.FromDays(1), DateTimeOffset.UtcNow);
    var okk = LicenseToken.Verify(probe, "TEST-TEST-TEST-TEST").State == LicenseState.Active;
    Console.WriteLine(okk ? "OK-DECRYPTS-AND-MATCHES-APP" : "DECRYPTS-BUT-WRONG-KEY");
    return okk ? 0 : 2;
}
if (args[0] == "licverify" && args.Length >= 2)   // does this private key match the public key compiled into the app?
{
    var code = LicenseToken.Issue(File.ReadAllText(args[1]).Trim(), "TEST-TEST-TEST-TEST", TimeSpan.FromDays(1), DateTimeOffset.UtcNow);
    var (_, state) = LicenseToken.Verify(code, "TEST-TEST-TEST-TEST");
    Console.WriteLine(state == LicenseState.Active ? "MATCH" : "MISMATCH:" + state);
    return state == LicenseState.Active ? 0 : 2;
}
Console.WriteLine("bad arguments"); return 1;
