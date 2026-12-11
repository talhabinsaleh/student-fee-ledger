using System.Text.Json;
using StackExchange.Redis;

namespace FeeLedger.Api.Infrastructure;

/// <summary>
/// Read-through cache on Redis. Redis is never the source of truth: every value can be rebuilt from PostgreSQL,
/// and when Redis is down or slow the app logs a warning and goes straight to the database (fail-open).
/// </summary>
public interface ICache
{
    Task<T> GetOrCreateAsync<T>(string key, TimeSpan ttl, Func<Task<T>> factory);
    Task RemoveAsync(params string[] keys);

    /// <summary>Current generation number of a group of keys (see <see cref="BumpGenerationAsync"/>).</summary>
    Task<long> GetGenerationAsync(string name);

    /// <summary>
    /// Invalidates every key built from the generation by moving to a new one. A reader that computed a value
    /// from old data and writes it after the bump writes it under the OLD generation key, which nobody reads
    /// anymore — so the classic "stale set after delete" race cannot serve stale money figures.
    /// </summary>
    Task BumpGenerationAsync(string name);
}

public static class CacheKeys
{
    // Logical names only; RedisCache adds the per-deployment prefix (Redis:KeyPrefix) in front.
    private const string P = "v1:";
    public const string Branches = P + "branches";
    public const string Programs = P + "programs";
    public static string CollectionGeneration(int branchId, DateOnly day) => $"{P}gen:collections:{branchId}:{day:yyyy-MM-dd}";
    public static string Collection(int branchId, DateOnly day, long gen) => $"{P}collections:{branchId}:{day:yyyy-MM-dd}:g{gen}";
    public static string DueGeneration(int branchId) => $"{P}gen:dues:{branchId}";
    public static string Dues(int branchId, long gen) => $"{P}dues:{branchId}:g{gen}";
}

/// <param name="redis">Shared multiplexer.</param>
/// <param name="log">Logger for fail-open warnings.</param>
/// <param name="prefix">Namespace for every key (config Redis:KeyPrefix), so several environments or test databases can
/// share one Redis without reading each other's data.</param>
public sealed class RedisCache(IConnectionMultiplexer redis, ILogger<RedisCache> log, string prefix) : ICache
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<T> GetOrCreateAsync<T>(string key, TimeSpan ttl, Func<Task<T>> factory)
    {
        try
        {
            var hit = await redis.GetDatabase().StringGetAsync(prefix + key);
            if (hit.HasValue) return JsonSerializer.Deserialize<T>(hit.ToString(), Json)!;
        }
        catch (Exception ex) when (ex is RedisException or TimeoutException or ObjectDisposedException)
        {
            log.LogWarning(ex, "Redis read failed for {Key}; serving from PostgreSQL", key);
            return await factory();
        }

        var value = await factory();
        try
        {
            await redis.GetDatabase().StringSetAsync(prefix + key, JsonSerializer.Serialize(value, Json), ttl);
        }
        catch (Exception ex) when (ex is RedisException or TimeoutException or ObjectDisposedException)
        {
            log.LogWarning(ex, "Redis write failed for {Key}", key);
        }
        return value;
    }

    public async Task RemoveAsync(params string[] keys)
    {
        try
        {
            await redis.GetDatabase().KeyDeleteAsync(keys.Select(k => (RedisKey)(prefix + k)).ToArray());
        }
        catch (Exception ex) when (ex is RedisException or TimeoutException or ObjectDisposedException)
        {
            // Short TTLs on catalogue keys bound how long a missed invalidation can live.
            log.LogWarning(ex, "Redis delete failed for {Keys}", string.Join(",", keys));
        }
    }

    public async Task<long> GetGenerationAsync(string name)
    {
        try
        {
            var v = await redis.GetDatabase().StringGetAsync(prefix + name);
            return v.HasValue ? (long)v : 0;
        }
        catch (Exception ex) when (ex is RedisException or TimeoutException or ObjectDisposedException)
        {
            log.LogWarning(ex, "Redis generation read failed for {Key}", name);
            return -1; // caller treats negative as "do not cache"
        }
    }

    public async Task BumpGenerationAsync(string name)
    {
        try
        {
            var db = redis.GetDatabase();
            await db.StringIncrementAsync(prefix + name);
            await db.KeyExpireAsync(prefix + name, TimeSpan.FromDays(3));
        }
        catch (Exception ex) when (ex is RedisException or TimeoutException or ObjectDisposedException)
        {
            log.LogWarning(ex, "Redis generation bump failed for {Key}", name);
        }
    }
}

/// <summary>Used when no Redis connection string is configured (tests, quick local runs).</summary>
public sealed class NoCache : ICache
{
    public Task<T> GetOrCreateAsync<T>(string key, TimeSpan ttl, Func<Task<T>> factory) => factory();
    public Task RemoveAsync(params string[] keys) => Task.CompletedTask;
    public Task<long> GetGenerationAsync(string name) => Task.FromResult(-1L);
    public Task BumpGenerationAsync(string name) => Task.CompletedTask;
}
