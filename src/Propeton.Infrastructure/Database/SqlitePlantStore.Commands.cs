using System.Globalization;
using Microsoft.Data.Sqlite;
using Propeton.Domain;

namespace Propeton.Infrastructure.Database;

public sealed partial class SqlitePlantStore : ICommandAudit
{
    public CommandReceipt? Find(string correlationId)
    {
        using var c = OpenConnection(); using var q = c.CreateCommand();
        q.CommandText = "SELECT command_id,outcome,COALESCE(detail,''),data_mode,requested_at FROM command_attempts WHERE correlation_id=$c";
        q.Parameters.AddWithValue("$c", correlationId);
        using var r = q.ExecuteReader();
        if (!r.Read()) return null;
        var outcome = r.GetString(1) switch { "ACKNOWLEDGED" => CommandOutcome.Acknowledged, "TIMEOUT_UNKNOWN" => CommandOutcome.TimeoutUnknown, "FAILED" => CommandOutcome.Failed, "SENT_UNVERIFIED" => CommandOutcome.SentUnverified, "PENDING" => CommandOutcome.TimeoutUnknown, _ => CommandOutcome.Rejected };
        return new(correlationId, r.GetString(0), outcome, r.GetString(2) is { Length: > 0 } d ? d : "previous attempt", false, r.GetString(3),
            DateTimeOffset.Parse(r.GetString(4), CultureInfo.InvariantCulture));
    }
    private void BeginCore(string correlationId, PlcCommandDefinition def, OperatorIdentity who, string dataMode, string plcStateBefore, DateTimeOffset atUtc)
        => Insert(correlationId, def.CommandId, def, who, dataMode, "PENDING", "sent once; waiting for acknowledgement", plcStateBefore, atUtc);
    private void RejectCore(string correlationId, PlcCommandDefinition? def, OperatorIdentity who, string dataMode, string reason, DateTimeOffset atUtc)
        => Insert(correlationId, def?.CommandId ?? "UNKNOWN", def, who, dataMode, "REJECTED", reason, null, atUtc);
    private void Insert(string corr, string commandId, PlcCommandDefinition? def, OperatorIdentity who, string mode, string outcome, string detail, string? before, DateTimeOffset at)
    {
        using var c = OpenConnection(); using var cmd = c.CreateCommand();
        cmd.CommandText = @"INSERT INTO command_attempts(command_id,requested_at,plc_state_before,correlation_id,outcome,data_mode,operator_name,detail,target_tag,written_value)
 VALUES($id,$at,$before,$corr,$out,$mode,$who,$detail,$tag,$val)";
        cmd.Parameters.AddWithValue("$id", commandId); cmd.Parameters.AddWithValue("$at", at.ToString("O", CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("$before", (object?)before ?? DBNull.Value); cmd.Parameters.AddWithValue("$corr", corr);
        cmd.Parameters.AddWithValue("$out", outcome); cmd.Parameters.AddWithValue("$mode", mode); cmd.Parameters.AddWithValue("$who", who.Name);
        cmd.Parameters.AddWithValue("$detail", detail); cmd.Parameters.AddWithValue("$tag", (object?)def?.TagName ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$val", def is null ? DBNull.Value : def.Value);
        cmd.ExecuteNonQuery();
    }
    private void CompleteCore(string correlationId, CommandOutcome outcome, string detail, string stateAfter, DateTimeOffset atUtc)
    {
        using var c = OpenConnection(); using var cmd = c.CreateCommand();
        cmd.CommandText = "UPDATE command_attempts SET outcome=$o,detail=$d,verified_after_state=$s,completed_at=$t WHERE correlation_id=$c AND outcome='PENDING'";
        cmd.Parameters.AddWithValue("$o", outcome switch { CommandOutcome.Acknowledged => "ACKNOWLEDGED", CommandOutcome.TimeoutUnknown => "TIMEOUT_UNKNOWN", CommandOutcome.Failed => "FAILED", CommandOutcome.SentUnverified => "SENT_UNVERIFIED", _ => "REJECTED" });
        cmd.Parameters.AddWithValue("$d", detail); cmd.Parameters.AddWithValue("$s", stateAfter);
        cmd.Parameters.AddWithValue("$t", atUtc.ToString("O", CultureInfo.InvariantCulture)); cmd.Parameters.AddWithValue("$c", correlationId);
        cmd.ExecuteNonQuery();
    }
}
