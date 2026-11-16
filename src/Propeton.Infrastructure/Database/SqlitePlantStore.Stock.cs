using Propeton.Domain;

namespace Propeton.Infrastructure.Database;

public sealed partial class SqlitePlantStore
{
    /// <summary>Ledger balance of each cement silo plus "batches left" at the recent pace of use (estimate, not a sensor reading).</summary>
    public IReadOnlyList<SiloForecast> GetCementForecast()
    {
        var balances = GetCementBalances();
        var recent = LoadConsumption(DateTimeOffset.UtcNow.AddDays(-90), DateTimeOffset.UtcNow.AddDays(1));
        return StockForecast.Compute(balances, StockForecast.AveragePerBatch(recent));
    }
}
