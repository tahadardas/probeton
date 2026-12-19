#pragma warning disable CA1416
using System.Security.Cryptography;
using System.Text;

namespace Propeton.Infrastructure.Security;

/// <summary>
/// Password-based encryption for the licence SIGNING key, so the private key never sits on disk as plaintext.
/// AES-256-GCM with a PBKDF2-SHA256 (200k iterations) key derived from the password. Blob layout (then Base64):
/// version(1) | salt(16) | nonce(12) | tag(16) | ciphertext. A wrong password or a tampered blob fails the GCM tag and returns null.
/// </summary>
public static class EncryptedKey
{
    private const int Iterations = 200_000, SaltLen = 16, NonceLen = 12, TagLen = 16;
    private const byte Version = 1;

    private static byte[] Derive(string password, byte[] salt) =>
        Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password ?? ""), salt, Iterations, HashAlgorithmName.SHA256, 32);

    public static string Encrypt(string plaintext, string password)
    {
        var salt = RandomNumberGenerator.GetBytes(SaltLen);
        var nonce = RandomNumberGenerator.GetBytes(NonceLen);
        var pt = Encoding.UTF8.GetBytes(plaintext);
        var ct = new byte[pt.Length]; var tag = new byte[TagLen];
        using (var aes = new AesGcm(Derive(password, salt), TagLen)) aes.Encrypt(nonce, pt, ct, tag);
        var outp = new byte[1 + SaltLen + NonceLen + TagLen + ct.Length];
        outp[0] = Version;
        Buffer.BlockCopy(salt, 0, outp, 1, SaltLen);
        Buffer.BlockCopy(nonce, 0, outp, 1 + SaltLen, NonceLen);
        Buffer.BlockCopy(tag, 0, outp, 1 + SaltLen + NonceLen, TagLen);
        Buffer.BlockCopy(ct, 0, outp, 1 + SaltLen + NonceLen + TagLen, ct.Length);
        return Convert.ToBase64String(outp);
    }

    /// <summary>Returns the decrypted text, or null when the password is wrong or the blob is malformed/tampered.</summary>
    public static string? Decrypt(string blobB64, string password)
    {
        try
        {
            var blob = Convert.FromBase64String((blobB64 ?? "").Trim());
            if (blob.Length < 1 + SaltLen + NonceLen + TagLen || blob[0] != Version) return null;
            int o = 1;
            var salt = blob[o..(o += SaltLen)];
            var nonce = blob[o..(o += NonceLen)];
            var tag = blob[o..(o += TagLen)];
            var ct = blob[o..];
            var pt = new byte[ct.Length];
            using var aes = new AesGcm(Derive(password, salt), TagLen);
            aes.Decrypt(nonce, ct, tag, pt);   // throws CryptographicException on a wrong password or tampered data
            return Encoding.UTF8.GetString(pt);
        }
        catch (Exception e) when (e is CryptographicException or FormatException or ArgumentException) { return null; }
    }

    public static bool LooksEncrypted(string text)
    {
        try { var b = Convert.FromBase64String((text ?? "").Trim()); return b.Length >= 1 + SaltLen + NonceLen + TagLen && b[0] == Version; }
        catch (FormatException) { return false; }
    }
}
