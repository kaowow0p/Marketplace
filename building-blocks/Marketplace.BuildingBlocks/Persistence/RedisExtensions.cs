using Marketplace.BuildingBlocks.Health;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using StackExchange.Redis;

namespace Marketplace.BuildingBlocks.Persistence;

public static class RedisExtensions
{
    /// <summary>
    /// Shared multiplexer that does not fail startup when Redis is down
    /// (AbortOnConnectFail=false) and reconnects on its own.
    /// <paramref name="failureStatus"/>: Degraded where Redis is optional (cache), Unhealthy where it is the store.
    /// </summary>
    public static IServiceCollection AddRedis(
        this IServiceCollection services, IConfiguration configuration, HealthStatus failureStatus)
    {
        var options = ConfigurationOptions.Parse(configuration.GetConnectionString("Redis")
            ?? throw new InvalidOperationException("ConnectionStrings:Redis is not configured."));
        options.AbortOnConnectFail = false;

        services.AddSingleton<IConnectionMultiplexer>(_ => ConnectionMultiplexer.Connect(options));
        services.AddHealthChecks().AddRedis(sp => sp.GetRequiredService<IConnectionMultiplexer>(),
            name: "redis", failureStatus: failureStatus, tags: [HealthExtensions.ReadyTag]);
        return services;
    }
}
