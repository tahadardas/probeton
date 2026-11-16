using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Propeton.Infrastructure.Security;

/// <summary>A program user. Admins can open everything and manage users; other users open only the pages listed in <see cref="Pages"/>.</summary>
public sealed record AppUser(int Id, string Username, string DisplayName, bool IsAdmin, bool IsActive, bool CanControl, IReadOnlySet<string> Pages, DateTimeOffset? LastLogin)
{
    public string Shown => string.IsNullOrWhiteSpace(DisplayName) ? Username : DisplayName;
}
public sealed record UserEvent(DateTimeOffset At, string Username, string Event, string Detail);
public sealed record UserAuthRow(AppUser User, string Hash, int Failed, DateTimeOffset? LockedUntil);

/// <summary>PBKDF2-SHA256 with a random salt; format: pbkdf2-sha256$iterations$salt$hash (Base64). No default or hard-coded passwords anywhere.</summary>
public static class PasswordHasher
{
    private const int Iterations = 210_000, SaltBytes = 16, HashBytes = 32;
    public static string Hash(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(SaltBytes);
        var h = Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, HashBytes);
        return $"pbkdf2-sha256${Iterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(h)}";
    }
    public static bool Verify(string password, string stored)
    {
        var p = stored.Split('$'); if (p.Length != 4 || p[0] != "pbkdf2-sha256" || !int.TryParse(p[1], NumberStyles.None, CultureInfo.InvariantCulture, out int it) || it < 10_000) return false;
        try
        {
            var salt = Convert.FromBase64String(p[2]); var want = Convert.FromBase64String(p[3]);
            return CryptographicOperations.FixedTimeEquals(Rfc2898DeriveBytes.Pbkdf2(password, salt, it, HashAlgorithmName.SHA256, want.Length), want);
        }
        catch (FormatException) { return false; }
    }
}

/// <summary>User rules: validation, last-admin protection, sign-in with temporary lock-out, and an audit trail of every event.</summary>
public sealed class UserService
{
    public const int MaxFailures = 5; public static readonly TimeSpan LockFor = TimeSpan.FromMinutes(2);
    private readonly Database.SqlitePlantStore _store;
    public UserService(Database.SqlitePlantStore store) { _store = store; }

    public int Count => _store.UserCount();
    public IReadOnlyList<AppUser> List() => _store.ListUsers();
    public IReadOnlyList<UserEvent> Events(int n = 200) => _store.ListUserEvents(n);

    public static string? ValidateUsername(string u)
    {
        u = u.Trim(); if (u.Length is < 3 or > 30) return "اسم الدخول من 3 إلى 30 حرفاً";
        if (!u.All(c => char.IsLetterOrDigit(c) || c is '_' or '.' or '-')) return "اسم الدخول: حروف وأرقام و _ . - فقط (بدون مسافات)";
        return null;
    }
    public static string? ValidatePassword(string p, string? username = null)
    {
        if (p.Length < 8) return SecurityText.PwTooShort;
        if (p.Distinct().Count() == 1) return SecurityText.PwSame;
        int classes = (p.Any(char.IsLetter) ? 1 : 0) + (p.Any(char.IsDigit) ? 1 : 0) + (p.Any(ch => !char.IsLetterOrDigit(ch)) ? 1 : 0);
        if (classes < 2) return SecurityText.PwMix;
        if (CommonPasswords.Contains(p.ToLowerInvariant())) return SecurityText.PwCommon;
        if (!string.IsNullOrWhiteSpace(username) && username.Trim().Length >= 3 && p.Contains(username.Trim(), StringComparison.OrdinalIgnoreCase)) return SecurityText.PwUser;
        return null;
    }
    private static readonly string[] CommonPasswords = { "12345678", "123456789", "1234567890", "password", "password1", "qwerty123", "11111111", "00000000", "admin123", "admin1234", "propeton", "propeton123", "iloveyou", "abc12345", "qwertyui" };
    private static readonly Lazy<string> TimingDummy = new(() => PasswordHasher.Hash("timing-dummy-password-only"));

    public string? Create(string username, string displayName, string password, bool isAdmin, bool canControl, IEnumerable<string> pages, string actor)
    {
        username = username.Trim();
        if (ValidateUsername(username) is { } e1) return e1;
        if (ValidatePassword(password, username) is { } e2) return e2;
        if (_store.GetUserAuth(username) is not null) return "اسم الدخول مستخدم بالفعل";
        _store.CreateUser(username, displayName.Trim(), PasswordHasher.Hash(password), isAdmin, canControl, pages.Distinct().ToArray());
        _store.LogUserEvent(actor, "USER_CREATED", $"{username}; admin={isAdmin}; control={canControl}");
        return null;
    }

    public string? Update(int id, string displayName, bool isAdmin, bool isActive, bool canControl, IEnumerable<string> pages, string actor)
    {
        var all = _store.ListUsers(); var u = all.FirstOrDefault(x => x.Id == id); if (u is null) return "المستخدم غير موجود";
        if (u.IsAdmin && u.IsActive && (!isAdmin || !isActive) && all.Count(x => x.IsAdmin && x.IsActive) <= 1) return "لا يمكن تعطيل أو تخفيض آخر مدير";
        _store.UpdateUser(id, displayName.Trim(), isAdmin, isActive, canControl, pages.Distinct().ToArray());
        _store.LogUserEvent(actor, "USER_UPDATED", $"{u.Username}; admin={isAdmin}; active={isActive}; control={canControl}; pages={pages.Count()}");
        return null;
    }

    public string? ResetPassword(int id, string newPassword, string actor)
    {
        var u = _store.ListUsers().FirstOrDefault(x => x.Id == id); if (u is null) return "المستخدم غير موجود";
        if (ValidatePassword(newPassword, u.Username) is { } e) return e;
        _store.SetPasswordHash(id, PasswordHasher.Hash(newPassword));
        _store.LogUserEvent(actor, "PASSWORD_CHANGED", u.Username); return null;
    }

    public string? ChangeOwnPassword(string username, string oldPassword, string newPassword)
    {
        var row = _store.GetUserAuth(username); if (row is null || !PasswordHasher.Verify(oldPassword, row.Hash)) return "كلمة المرور الحالية غير صحيحة";
        return ResetPassword(row.User.Id, newPassword, username);
    }

    public string? Delete(int id, string actor)
    {
        var all = _store.ListUsers(); var u = all.FirstOrDefault(x => x.Id == id); if (u is null) return "المستخدم غير موجود";
        if (u.Username.Equals(actor, StringComparison.OrdinalIgnoreCase)) return "لا يمكنك حذف حسابك الحالي";
        if (u.IsAdmin && u.IsActive && all.Count(x => x.IsAdmin && x.IsActive) <= 1) return "لا يمكن حذف آخر مدير";
        _store.DeleteUser(id); _store.LogUserEvent(actor, "USER_DELETED", u.Username); return null;
    }

    /// <summary>Sign-in. The error text never says whether the user name or the password was wrong.</summary>
    public (AppUser? User, string? Error) Authenticate(string username, string password, DateTimeOffset? now = null)
    {
        var t = now ?? DateTimeOffset.Now; username = username.Trim();
        if (_store.UsersTampered) return (null, SecurityText.UsersTampered + " Machine ID: " + MachineId.Get());
        var row = _store.GetUserAuth(username);
        if (row is null) { PasswordHasher.Verify(password, TimingDummy.Value); _store.LogUserEvent(username, "LOGIN_FAILED", "unknown user"); return (null, "اسم الدخول أو كلمة المرور غير صحيحة"); }
        if (row.LockedUntil is { } lu && lu > t) return (null, $"الحساب مقفل مؤقتاً بعد محاولات فاشلة — حاول بعد {Math.Max(1, (int)Math.Ceiling((lu - t).TotalSeconds))} ثانية");
        if (!row.User.IsActive) { _store.LogUserEvent(row.User.Username, "LOGIN_FAILED", "inactive"); return (null, "هذا الحساب معطّل — راجع المدير"); }
        if (!PasswordHasher.Verify(password, row.Hash))
        {
            int f = row.Failed + 1; DateTimeOffset? lockUntil = f >= MaxFailures ? t + LockFor : null;
            _store.RecordLoginFailure(row.User.Id, lockUntil is null ? f : 0, lockUntil);
            _store.LogUserEvent(row.User.Username, lockUntil is null ? "LOGIN_FAILED" : "ACCOUNT_LOCKED", $"attempt {f}");
            return (null, lockUntil is null ? $"اسم الدخول أو كلمة المرور غير صحيحة (محاولة {f} من {MaxFailures})" : "تجاوزت عدد المحاولات — قُفل الحساب دقيقتين");
        }
        _store.RecordLoginOk(row.User.Id); _store.LogUserEvent(row.User.Username, "LOGIN_OK", "");
        return (row.User with { LastLogin = t }, null);
    }

    /// <summary>Signed-token recovery: single-use nonce, admin password reset, then every integrity seal is re-created (live control returns to UNVERIFIED).</summary>
    public string? RecoverAdmin(string username, string newPassword, string nonce)
    {
        var row = _store.GetUserAuth(username); if (row is null || !row.User.IsAdmin) return SecurityText.RecoveryNoAdmin;
        if (ValidatePassword(newPassword, username) is { } e) return e;
        if (!_store.TryUseRecoveryNonce(nonce)) return SecurityText.TokenUsed;
        _store.SetPasswordHash(row.User.Id, PasswordHasher.Hash(newPassword));
        _store.UpdateUser(row.User.Id, row.User.DisplayName, true, true, row.User.CanControl, row.User.Pages.ToArray());
        _store.ReadoptAfterRecovery();
        _store.LogUserEvent(username, "RECOVERY_TOKEN_USED", "signed token; seals re-created"); return null;
    }

    public void Logout(string username) => _store.LogUserEvent(username, "LOGOUT", "");
    public void LogDenied(string username, string page) => _store.LogUserEvent(username, "ACCESS_DENIED", page);

    /// <summary>Emergency recovery for a lost admin password; needs access to the machine (environment variable at start-up). Logged.</summary>
    public string? EmergencyReset(string username, string newPassword)
    {
        var row = _store.GetUserAuth(username); if (row is null || !row.User.IsAdmin) return "لا يوجد مدير بهذا الاسم";
        if (ValidatePassword(newPassword, username) is { } e) return e;
        _store.SetPasswordHash(row.User.Id, PasswordHasher.Hash(newPassword));
        _store.UpdateUser(row.User.Id, row.User.DisplayName, true, true, row.User.CanControl, row.User.Pages.ToArray());
        _store.LogUserEvent(username, "EMERGENCY_PASSWORD_RESET", "via environment variable"); return null;
    }

    public static string PagesToJson(IEnumerable<string> pages) => JsonSerializer.Serialize(pages.Distinct().OrderBy(x => x, StringComparer.Ordinal));
    public static IReadOnlySet<string> PagesFromJson(string? json)
    {
        try { return (JsonSerializer.Deserialize<string[]>(json ?? "[]") ?? Array.Empty<string>()).ToHashSet(StringComparer.Ordinal); }
        catch (JsonException) { return new HashSet<string>(); }
    }
}
