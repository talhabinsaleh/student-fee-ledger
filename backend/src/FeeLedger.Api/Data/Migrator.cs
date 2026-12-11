using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace FeeLedger.Api.Data;

public static class Migrator
{
    /// <summary>
    /// Applies EF Core migrations on startup. Several app instances may boot at the same moment, so the work is
    /// wrapped in a PostgreSQL session advisory lock: one instance migrates, the others wait and then find nothing to do.
    /// </summary>
    public static async Task MigrateAsync(IServiceProvider services, ILogger log)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<LedgerDbContext>();

        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await db.Database.OpenConnectionAsync();
                break;
            }
            catch (NpgsqlException ex) when (attempt < 10)
            {
                log.LogWarning("PostgreSQL not reachable yet ({Message}); retry {Attempt}/10", ex.Message, attempt);
                await Task.Delay(TimeSpan.FromSeconds(2));
            }
        }

        const long lockId = 727_272_001;
        await db.Database.ExecuteSqlRawAsync($"SELECT pg_advisory_lock({lockId})");
        try
        {
            var pending = (await db.Database.GetPendingMigrationsAsync()).ToList();
            if (pending.Count > 0)
            {
                log.LogInformation("Applying {Count} migration(s): {Names}", pending.Count, string.Join(", ", pending));
                await db.Database.MigrateAsync();
            }
        }
        finally
        {
            await db.Database.ExecuteSqlRawAsync($"SELECT pg_advisory_unlock({lockId})");
            await db.Database.CloseConnectionAsync();
        }
    }
}
