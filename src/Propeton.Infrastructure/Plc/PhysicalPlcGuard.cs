using Propeton.Domain;

namespace Propeton.Infrastructure.Plc;

/// <summary>
/// Fail-closed protection. Production hardware writing is intentionally NOT implemented.
/// Never replace this guard solely because a tag is marked WRITE in a legacy DBF.
/// </summary>
public static class PhysicalPlcGuard
{
    public static void RejectUnverifiedCommand(string commandId, VerificationStatus status)
        => throw new InvalidOperationException(
            $"Live PLC write is unavailable: {commandId}, verified={status}. " +
            "Requires approved Ladder mapping, captured golden frames, site FAT/SAT and signed commissioning.");
}
