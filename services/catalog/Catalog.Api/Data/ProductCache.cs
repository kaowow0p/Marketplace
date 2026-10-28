using System.Diagnostics.Metrics;
using System.Text.Json;
using Catalog.Api.Endpoints;
using Marketplace.BuildingBlocks.Observability;
using StackExchange.Redis;

namespace Catalog.Api.Data;

/// <summary>
/// Cache-aside for single products. Redis is optional: any Redis error is
/// logged and treated as a cache miss, so Catalog keeps working from PostgreSQL.
/// </summary>
public sealed class ProductCache(IConnectionMultiplexer redis, ILogger<ProductCache> logger)
{
    private static readonly TimeSpan Ttl = TimeSpan.FromMinutes(5);

    private static readonly Counter<long> Requests =
        Telemetry.Meter.CreateCounter<long>("marketplace.cache.requests", description: "Product cache lookups by result");

    private static string Key(Guid id) => $"catalog:product:{id}";

    public async Task<ProductResponse?> GetAsync(Guid id)
    {
        try
        {
            var value = await redis.GetDatabase().StringGetAsync(Key(id));
            Requests.Add(1, new KeyValuePair<string, object?>("result", value.HasValue ? "hit" : "miss"));
            return value.HasValue ? JsonSerializer.Deserialize<ProductResponse>(value.ToString(), JsonSerializerOptions.Web) : null;
        }
        catch (Exception ex) when (ex is RedisException or TimeoutException)
        {
            Requests.Add(1, new KeyValuePair<string, object?>("result", "error"));
            logger.LogWarning(ex, "Redis unavailable, reading product {ProductId} from database", id);
            return null;
        }
    }

    public Task SetAsync(ProductResponse product) =>
        SafeAsync(db => db.StringSetAsync(Key(product.Id), JsonSerializer.Serialize(product, JsonSerializerOptions.Web), Ttl));

    public Task RemoveAsync(Guid id) => SafeAsync(db => db.KeyDeleteAsync(Key(id)));

    // shortcut: a failed invalidation leaves a stale entry for up to the 5 min TTL; add a retry/outbox-driven invalidation if that matters.
    private async Task SafeAsync(Func<IDatabase, Task> action)
    {
        try
        {
            await action(redis.GetDatabase());
        }
        catch (Exception ex) when (ex is RedisException or TimeoutException)
        {
            logger.LogWarning(ex, "Redis unavailable, cache write skipped");
        }
    }
}
