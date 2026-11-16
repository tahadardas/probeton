using System.IO;
using System.Windows;
using Propeton.Desktop.Views;
using Propeton.Infrastructure.Database;
using Propeton.Infrastructure.Security;

namespace Propeton.Desktop;

/// <summary>Start-up hooks: signed admin recovery (replaces the old plain-text environment-variable reset) and the integrity alert.</summary>
internal static class RecoveryFlow
{
    /// <summary>Looks for a recovery token (env PROPETON_RECOVERY_TOKEN or the file recovery.token next to the database). Valid + unused: asks for the new password on this PC.</summary>
    public static void TryRun(UserService users, string dbPath)
    {
        string? token = Environment.GetEnvironmentVariable("PROPETON_RECOVERY_TOKEN");
        string file = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(dbPath))!, "recovery.token");
        if (string.IsNullOrWhiteSpace(token) && File.Exists(file)) { try { token = File.ReadAllText(file).Trim(); } catch (IOException) { } }
        if (string.IsNullOrWhiteSpace(token)) return;
        var (claims, err) = RecoveryToken.Verify(token.Trim(), MachineId.Get(), DateTimeOffset.UtcNow);
        if (claims is null) { MessageBox.Show(err ?? SecurityText.TokenInvalid, SecurityText.RecoveryTitle, MessageBoxButton.OK, MessageBoxImage.Warning); return; }
        var w = new PasswordPromptWindow(SecurityText.RecoveryPrompt + claims.User, false) { WindowStartupLocation = WindowStartupLocation.CenterScreen };
        if (w.ShowDialog() != true) return;
        var re = users.RecoverAdmin(claims.User, w.Password, claims.Nonce);
        if (re is null) { try { if (File.Exists(file)) File.Delete(file); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
        MessageBox.Show(re ?? SecurityText.RecoveryDone, SecurityText.RecoveryTitle, MessageBoxButton.OK, re is null ? MessageBoxImage.Information : MessageBoxImage.Warning);
    }

    /// <summary>Shows what failed verification (seals / audit chain) and records it. Live control and sign-in are already blocked by the store.</summary>
    public static void ShowProblems(SqlitePlantStore store)
    {
        var p = store.IntegrityProblems(); if (p.Count == 0) return;
        try { store.RecordConnectionEvent("INTEGRITY_ALERT", string.Join(" | ", p)); } catch (Microsoft.Data.Sqlite.SqliteException) { }
        MessageBox.Show(string.Join("\n\n", p) + "\n\nMachine ID: " + MachineId.Get(), SecurityText.AlertTitle, MessageBoxButton.OK, MessageBoxImage.Warning);
    }
}
