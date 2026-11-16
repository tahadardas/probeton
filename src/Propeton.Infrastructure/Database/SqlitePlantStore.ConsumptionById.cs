using System.Globalization;
using Propeton.Domain;

namespace Propeton.Infrastructure.Database;

public sealed partial class SqlitePlantStore
{
    /// <summary>One consumption record (with its items) by database id, without scanning the whole history.</summary>
    public ConsumptionRecord? LoadConsumptionById(int id)
    {
        string? started;
        using (var c = OpenConnection()) using (var q = c.CreateCommand()) { q.CommandText = "SELECT started_at FROM batch_consumption WHERE id=$i"; q.Parameters.AddWithValue("$i", id); started = q.ExecuteScalar() as string; }
        if (started is null) return null;
        var t = DateTimeOffset.Parse(started, CultureInfo.InvariantCulture);
        return LoadConsumption(t.AddSeconds(-1), t.AddSeconds(2)).FirstOrDefault(r => r.DbId == id);
    }
}
