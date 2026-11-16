using System.Globalization;
using Microsoft.Data.Sqlite;
using Propeton.Infrastructure.Security;

namespace Propeton.Infrastructure.Database;

public sealed partial class SqlitePlantStore
{
    private static string UNow() => DateTimeOffset.Now.ToString("o", CultureInfo.InvariantCulture);
    private static AppUser ReadUser(SqliteDataReader r) => new(r.GetInt32(0), r.GetString(1), r.GetString(2), r.GetInt32(3) == 1, r.GetInt32(4) == 1, r.GetInt32(5) == 1,
        UserService.PagesFromJson(r.GetString(6)), r.IsDBNull(7) ? null : DateTimeOffset.Parse(r.GetString(7), CultureInfo.InvariantCulture));
    private const string UserCols = "id,username,display_name,is_admin,is_active,can_control,pages,last_login";

    public int UserCount() { using var c = OpenConnection(); using var q = c.CreateCommand(); q.CommandText = "SELECT COUNT(*) FROM app_users"; return Convert.ToInt32(q.ExecuteScalar(), CultureInfo.InvariantCulture); }

    public IReadOnlyList<AppUser> ListUsers()
    {
        using var c = OpenConnection(); using var q = c.CreateCommand(); q.CommandText = $"SELECT {UserCols} FROM app_users ORDER BY username COLLATE NOCASE";
        using var r = q.ExecuteReader(); var l = new List<AppUser>(); while (r.Read()) l.Add(ReadUser(r)); return l;
    }

    internal UserAuthRow? GetUserAuth(string username)
    {
        using var c = OpenConnection(); using var q = c.CreateCommand(); q.CommandText = $"SELECT {UserCols},password_hash,failed_count,locked_until FROM app_users WHERE username=$u COLLATE NOCASE";
        q.Parameters.AddWithValue("$u", username.Trim()); using var r = q.ExecuteReader(); if (!r.Read()) return null;
        return new(ReadUser(r), r.GetString(8), r.GetInt32(9), r.IsDBNull(10) ? null : DateTimeOffset.Parse(r.GetString(10), CultureInfo.InvariantCulture));
    }

    private int CreateUserCore(string username, string display, string hash, bool admin, bool control, string[] pages)
    {
        using var c = OpenConnection(); using var q = c.CreateCommand();
        q.CommandText = "INSERT INTO app_users(username,display_name,password_hash,is_admin,is_active,can_control,pages,created_at) VALUES($u,$d,$h,$a,1,$c,$p,$t); SELECT last_insert_rowid()";
        q.Parameters.AddWithValue("$u", username); q.Parameters.AddWithValue("$d", display); q.Parameters.AddWithValue("$h", hash); q.Parameters.AddWithValue("$a", admin ? 1 : 0);
        q.Parameters.AddWithValue("$c", control ? 1 : 0); q.Parameters.AddWithValue("$p", UserService.PagesToJson(pages)); q.Parameters.AddWithValue("$t", UNow());
        return Convert.ToInt32(q.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    private void UpdateUserCore(int id, string display, bool admin, bool active, bool control, string[] pages)
    {
        using var c = OpenConnection(); using var q = c.CreateCommand();
        q.CommandText = "UPDATE app_users SET display_name=$d,is_admin=$a,is_active=$i,can_control=$c,pages=$p WHERE id=$id";
        q.Parameters.AddWithValue("$d", display); q.Parameters.AddWithValue("$a", admin ? 1 : 0); q.Parameters.AddWithValue("$i", active ? 1 : 0); q.Parameters.AddWithValue("$c", control ? 1 : 0);
        q.Parameters.AddWithValue("$p", UserService.PagesToJson(pages)); q.Parameters.AddWithValue("$id", id); q.ExecuteNonQuery();
    }

    private void SetPasswordHashCore(int id, string hash)
    {
        using var c = OpenConnection(); using var q = c.CreateCommand(); q.CommandText = "UPDATE app_users SET password_hash=$h,failed_count=0,locked_until=NULL WHERE id=$id";
        q.Parameters.AddWithValue("$h", hash); q.Parameters.AddWithValue("$id", id); q.ExecuteNonQuery();
    }

    private void DeleteUserCore(int id) { using var c = OpenConnection(); using var q = c.CreateCommand(); q.CommandText = "DELETE FROM app_users WHERE id=$id"; q.Parameters.AddWithValue("$id", id); q.ExecuteNonQuery(); }

    internal void RecordLoginFailure(int id, int failed, DateTimeOffset? lockedUntil)
    {
        using var c = OpenConnection(); using var q = c.CreateCommand(); q.CommandText = "UPDATE app_users SET failed_count=$f,locked_until=$l WHERE id=$id";
        q.Parameters.AddWithValue("$f", failed); q.Parameters.AddWithValue("$l", lockedUntil is null ? DBNull.Value : lockedUntil.Value.ToString("o", CultureInfo.InvariantCulture)); q.Parameters.AddWithValue("$id", id); q.ExecuteNonQuery();
    }

    internal void RecordLoginOk(int id)
    {
        using var c = OpenConnection(); using var q = c.CreateCommand(); q.CommandText = "UPDATE app_users SET failed_count=0,locked_until=NULL,last_login=$t WHERE id=$id";
        q.Parameters.AddWithValue("$t", UNow()); q.Parameters.AddWithValue("$id", id); q.ExecuteNonQuery();
    }

    internal void LogUserEvent(string username, string ev, string detail)
    {
        try
        {
            using var c = OpenConnection(); using var q = c.CreateCommand(); q.CommandText = "INSERT INTO user_login_log(at,username,event,detail) VALUES($t,$u,$e,$d)";
            q.Parameters.AddWithValue("$t", UNow()); q.Parameters.AddWithValue("$u", username ?? ""); q.Parameters.AddWithValue("$e", ev); q.Parameters.AddWithValue("$d", detail ?? ""); q.ExecuteNonQuery();
        }
        catch (SqliteException) { /* auditing must never break sign-in */ }
    }

    internal IReadOnlyList<UserEvent> ListUserEvents(int n)
    {
        using var c = OpenConnection(); using var q = c.CreateCommand(); q.CommandText = "SELECT at,username,event,detail FROM user_login_log ORDER BY id DESC LIMIT $n"; q.Parameters.AddWithValue("$n", n);
        using var r = q.ExecuteReader(); var l = new List<UserEvent>();
        while (r.Read()) l.Add(new(DateTimeOffset.Parse(r.GetString(0), CultureInfo.InvariantCulture), r.GetString(1), r.GetString(2), r.GetString(3)));
        return l;
    }
}
