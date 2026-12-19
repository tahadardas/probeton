namespace Propeton.Domain;

/// <summary>
/// Auto-tunes the per-aggregate fine-weighing value (AGnHAS, sent in D482..D487) from the last measured overshoot, so the PLC closes the fast gate
/// earlier and runs more of the final approach on the slow gate. Pure and bounded: the value tracks (baseline + recent overshoot), clamped so it can
/// never grow unbounded or exceed a fraction of the target. The PLC's own between-batch compensation (HATA/INC) still does the main correction; this
/// only shapes the pre-close. Aggregates only — cement and water have no fine-weigh stage in the ladder.
/// </summary>
public static class WeightAutoTune
{
    public const int Baseline = 250;       // default fine-weigh (kg) when there is no overshoot history
    public const int FloorKg = 80;
    private const decimal Step = 0.4m;     // move 40% of the way toward the new goal each batch (smooths noise, converges)

    /// <summary>Next fine-weigh value (kg). <paramref name="overshootKg"/> = measured − target for this aggregate this batch.</summary>
    public static int NextFine(int currentFine, decimal overshootKg, decimal targetKg)
    {
        int ceil = (int)System.Math.Min(600m, System.Math.Max(FloorKg, targetKg * 0.4m));   // never more than 40% of the dose, never above 600
        decimal goal = Baseline + System.Math.Max(0m, overshootKg);                           // raise by the overshoot above the baseline; under..  = baseline
        decimal moved = currentFine + Step * (goal - currentFine);
        int next = (int)System.Math.Round(moved, System.MidpointRounding.AwayFromZero);
        return System.Math.Clamp(next, FloorKg, System.Math.Max(FloorKg, ceil));
    }
}
