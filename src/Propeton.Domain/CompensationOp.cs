namespace Propeton.Domain;

/// <summary>One manual aggregate compensation. <c>BatchNo</c> is the batch whose excess it is; the one after it is cut short.
/// Status: Pending (recorded, not sent), Writing, Verified (read back), Unknown, Rejected, Cancelled.</summary>
public sealed record CompensationOp(string OperationId, string RunId, int? OrderId, int BatchNo, int Material, decimal DetectedKg, decimal RequestedKg, decimal? AppliedKg,
    int PreviousRaw, int ExpectedRaw, string Operator, DateTimeOffset CreatedUtc, DateTimeOffset UpdatedUtc, string Status, int? Cycle = null);
