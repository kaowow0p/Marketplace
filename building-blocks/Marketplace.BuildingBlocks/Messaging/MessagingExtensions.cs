using Marketplace.BuildingBlocks.Health;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Marketplace.BuildingBlocks.Messaging;

public static class MessagingExtensions
{
    /// <summary>
    /// Registers the producer and a Kafka health check. Kafka is reported as
    /// Degraded (not Unhealthy) when down: services keep serving requests and
    /// the outbox delivers events later.
    /// </summary>
    public static IServiceCollection AddKafka(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<KafkaOptions>(configuration.GetSection(KafkaOptions.SectionName));
        services.AddSingleton<IKafkaProducer, KafkaProducer>();
        services.AddHealthChecks().AddCheck<KafkaHealthCheck>(
            "kafka", failureStatus: HealthStatus.Degraded, tags: [HealthExtensions.ReadyTag]);
        return services;
    }

    public static IServiceCollection AddKafkaConsumer<THandler>(
        this IServiceCollection services, string groupId, params string[] topics)
        where THandler : class, IIntegrationEventHandler
    {
        services.AddScoped<THandler>();
        services.AddHostedService(sp => new KafkaConsumerService<THandler>(
            sp.GetRequiredService<IServiceScopeFactory>(),
            sp.GetRequiredService<IKafkaProducer>(),
            sp.GetRequiredService<IOptions<KafkaOptions>>().Value,
            groupId,
            topics,
            sp.GetRequiredService<ILogger<KafkaConsumerService<THandler>>>()));
        return services;
    }
}
