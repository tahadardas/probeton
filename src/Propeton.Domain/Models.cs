namespace Propeton.Domain;

public enum PlcMode { Simulator, ReadOnly, Commissioned }
public enum ProductionPhase { Idle, Preparing, Weighing, Mixing, Discharging, Completed, Paused, Faulted, UnknownUntilReconciled }
public enum StageState { Waiting, Active, Done }
public enum VerificationStatus { Unknown, Candidate, VerifiedRead, VerifiedWriteTestOnly, Commissioned }

public sealed record PlantSnapshot(
    DateTimeOffset TimestampUtc,
    bool Connected,
    string Mode,
    ProductionPhase Phase,
    int AggregateKg,
    int CementKg,
    int WaterKg,
    int AdditiveGrams,
    int TargetKg,
    decimal ProgressPercent,
    string Message,
    IReadOnlyDictionary<string, StageState>? Stages = null,
    IReadOnlySet<string>? LitOutputs = null)
{
    /// <summary>Bit 0..3 (aggregates, cement, water, additive): the scale was not read and no reading of the same batch exists. Its number means nothing.</summary>
    public int Unavailable { get; init; }
    /// <summary>Scales (same bits) showing the last reading of this batch instead of a live one.</summary>
    public int Held { get; init; }
}

public sealed record Recipe(int Id, string Code, string Name, int AggregatesKgPerM3, int CementKgPerM3,
    int WaterKgPerM3, int AdditiveGramsPerM3, bool IsDemo);

public sealed record Batch(int Id, string Number, string RecipeCode, int CubicMetersMilli,
    string Status, DateTimeOffset CreatedAt, bool IsDemo);

