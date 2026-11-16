namespace Propeton.Domain;

/// <summary>Evidence-based lifecycle of a PC→PLC command. Only <see cref="Commissioned"/> may ever reach live hardware.</summary>
public enum CommandStatus { OutOfService, NeedsOnsiteVerification, SimulatorOnly, Commissioned }
public enum CommandOutcome { Rejected, Acknowledged, TimeoutUnknown, Failed, SentUnverified }

/// <summary>
/// One approved-by-name PC command: a single known tag, a single known value. There is deliberately no "write any address" shape.
/// AckSignal==null means the ladder shows no proven acknowledgement, so the command cannot be executed even in the simulator.
/// </summary>
public sealed record PlcCommandDefinition(
    string CommandId, string DisplayNameAr, string TagName, long Value,
    IReadOnlyList<BatchState> AllowedStates, string? AckSignal, long AckValue, int AckTimeoutTicks,
    CommandStatus Status, string Evidence);

public sealed record OperatorIdentity(string Name, IReadOnlySet<string> Roles)
{
    public bool Has(string role) => Roles.Contains(role);
}

public sealed record CommandReceipt(string CorrelationId, string CommandId, CommandOutcome Outcome, string Detail,
    bool WasDuplicate, string DataMode, DateTimeOffset AtUtc);

/// <summary>Persistence port for command attempts (SQLite implements it).</summary>
public interface ICommandAudit
{
    CommandReceipt? Find(string correlationId);
    void Begin(string correlationId, PlcCommandDefinition def, OperatorIdentity who, string dataMode, string plcStateBefore, DateTimeOffset atUtc);
    void Complete(string correlationId, CommandOutcome outcome, string detail, string stateAfter, DateTimeOffset atUtc);
    void Reject(string correlationId, PlcCommandDefinition? def, OperatorIdentity who, string dataMode, string reason, DateTimeOffset atUtc);
}

/// <summary>The only way a command value reaches a PLC (simulated or real). Implementations receive an already-validated definition.</summary>
public interface IPlcCommandExecutor
{
    PlcMode Mode { get; }
    Task SendAsync(PlcCommandDefinition command, CancellationToken ct = default);
}
