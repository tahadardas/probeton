using Propeton.Infrastructure.Diagnostics;

namespace Propeton.Infrastructure.Database;

public sealed partial class SqlitePlantStore
{
    public void RecordOfflineDiagnostic(DiagnosticCheck result, string? note = null)
    {
        if (result.PhysicalTestPerformed)
            throw new InvalidOperationException("This screen records offline checks only. Physical commissioning has a separate process.");
        using var c = OpenConnection();
        using var cmd = c.CreateCommand();
        cmd.CommandText = @"INSERT INTO equipment_diagnostic_runs(
 occurred_at_utc,diagnostic_id,verdict,details,reference_source,is_physical_test,operator_note)
 VALUES ($at,$id,$verdict,$details,$source,0,$note)";
        cmd.Parameters.AddWithValue("$at", result.CheckedAt.ToUniversalTime().ToString("O"));
        cmd.Parameters.AddWithValue("$id", result.ItemId);
        cmd.Parameters.AddWithValue("$verdict", result.Verdict.ToString());
        cmd.Parameters.AddWithValue("$details", result.Details);
        cmd.Parameters.AddWithValue("$source", result.Reference);
        cmd.Parameters.AddWithValue("$note", note ?? "");
        cmd.ExecuteNonQuery();
    }
}

public sealed partial class SqlitePlantStore
{
    public void RecordEquipmentTestRun(Propeton.Infrastructure.Diagnostics.EquipmentTestRun r, string profile)
    {
        using var c = OpenConnection(); using var cmd = c.CreateCommand();
        cmd.CommandText = @"INSERT INTO equipment_test_runs(run_id,started_at,elapsed_ms,test_type,data_mode,engineer,source_profile,group_id,test_id,target,observed_state,command_id,preconditions,plc_ack,outcome,evidence,notes)
 VALUES($rid,$st,$el,$tt,$dm,$en,$pf,$g,$t,$tg,$ob,$cm,$pr,$ack,$out,$ev,$nt)";
        var ci = System.Globalization.CultureInfo.InvariantCulture;
        cmd.Parameters.AddWithValue("$rid", r.RunId); cmd.Parameters.AddWithValue("$st", r.StartedAtUtc.ToString("O", ci)); cmd.Parameters.AddWithValue("$el", r.ElapsedMs);
        cmd.Parameters.AddWithValue("$tt", r.TypeCode); cmd.Parameters.AddWithValue("$dm", r.DataMode); cmd.Parameters.AddWithValue("$en", r.Engineer);
        cmd.Parameters.AddWithValue("$pf", profile); cmd.Parameters.AddWithValue("$g", r.GroupId); cmd.Parameters.AddWithValue("$t", r.TestId); cmd.Parameters.AddWithValue("$tg", r.Target);
        cmd.Parameters.AddWithValue("$ob", r.ObservedState); cmd.Parameters.AddWithValue("$cm", (object?)r.CommandId ?? DBNull.Value); cmd.Parameters.AddWithValue("$pr", r.Preconditions);
        cmd.Parameters.AddWithValue("$ack", r.PlcAck); cmd.Parameters.AddWithValue("$out", r.OutcomeCode); cmd.Parameters.AddWithValue("$ev", r.Evidence); cmd.Parameters.AddWithValue("$nt", r.Notes);
        cmd.ExecuteNonQuery();
    }
}
