using System.Diagnostics.Metrics;
using Marketplace.BuildingBlocks.Messaging;
using Marketplace.BuildingBlocks.Observability;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Marketplace.BuildingBlocks.Outbox;

public sealed class OutboxOptions
{
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromMilliseconds(500);
    public int BatchSize { get; set; } = 100;
    public TimeSpan MaxBackoff { get; set; } = TimeSpan.FromSeconds(30);
}

/// <summary>
/// Polls unprocessed outbox rows and produces them to Kafka. Rows are locked
/// with FOR UPDATE SKIP LOCKED, so several service instances can run this in
/// parallel without sending the same row concurrently. Delivery is
/// at-least-once: a crash between produce and UPDATE re-sends the message.
/// </summary>
public sealed class OutboxPublisher<TDbContext>(
    IServiceScopeFactory scopeFactory,
    IKafkaProducer producer,
    OutboxOptions options,
    TimeProvider clock,
    ILogger<OutboxPublisher<TDbContext>> logger) : BackgroundService
    where TDbContext : DbContext, IOutboxDbContext
{
    private static readonly Counter<long> Published =
        Telemetry.Meter.CreateCounter<long>("marketplace.outbox.published", description: "Outbox messages produced to Kafka");

    private static readonly Counter<long> Failed =
        Telemetry.Meter.CreateCounter<long>("marketplace.outbox.failed", description: "Failed outbox produce attempts");

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var consecutiveFailures = 0;
        while (!stoppingToken.IsCancellationRequested)
        {
            TimeSpan delay;
            try
            {
                var count = await PublishBatchAsync(stoppingToken);
                consecutiveFailures = 0;
                // A full batch means there is probably more waiting.
                delay = count == options.BatchSize ? TimeSpan.Zero : options.PollInterval;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                consecutiveFailures++;
                delay = Backoff(consecutiveFailures);
                logger.LogWarning(ex, "Outbox publish failed ({Failures} in a row), next try in {Delay}", consecutiveFailures, delay);
            }

            if (delay > TimeSpan.Zero)
            {
                await Task.Delay(delay, clock, stoppingToken).ContinueWith(_ => { }, TaskScheduler.Default);
            }
        }
    }

    private TimeSpan Backoff(int failures)
    {
        var ms = options.PollInterval.TotalMilliseconds * Math.Pow(2, Math.Min(failures, 10));
        return TimeSpan.FromMilliseconds(Math.Min(ms, options.MaxBackoff.TotalMilliseconds));
    }

    public async Task<int> PublishBatchAsync(CancellationToken ct)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TDbContext>();

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var batch = await db.OutboxMessages
            .FromSql($"""
                SELECT * FROM outbox_messages
                WHERE processed_at IS NULL
                ORDER BY occurred_at
                LIMIT {options.BatchSize}
                FOR UPDATE SKIP LOCKED
                """)
            .ToListAsync(ct);

        Exception? failure = null;
        foreach (var message in batch)
        {
            try
            {
                await producer.ProduceAsync(message.Topic, message.MessageKey, message.Payload, ct);
                message.ProcessedAt = clock.GetUtcNow();
                Published.Add(1, new KeyValuePair<string, object?>("topic", message.Topic));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                message.Attempts++;
                message.LastError = ex.Message.Length > 1000 ? ex.Message[..1000] : ex.Message;
                Failed.Add(1, new KeyValuePair<string, object?>("topic", message.Topic));
                failure = ex;
                // Stop here to keep the order of the remaining messages.
                break;
            }
        }

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        if (failure is not null)
        {
            throw new InvalidOperationException("Failed to produce outbox message", failure);
        }

        return batch.Count;
    }
}

public static class OutboxServiceCollectionExtensions
{
    public static IServiceCollection AddOutboxPublisher<TDbContext>(this IServiceCollection services, Action<OutboxOptions>? configure = null)
        where TDbContext : DbContext, IOutboxDbContext
    {
        var options = new OutboxOptions();
        configure?.Invoke(options);
        services.AddSingleton(sp => new OutboxPublisher<TDbContext>(
            sp.GetRequiredService<IServiceScopeFactory>(),
            sp.GetRequiredService<IKafkaProducer>(),
            options,
            sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<ILogger<OutboxPublisher<TDbContext>>>()));
        services.AddHostedService(sp => sp.GetRequiredService<OutboxPublisher<TDbContext>>());
        return services;
    }
}
