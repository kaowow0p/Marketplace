using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Text.Json;
using Confluent.Kafka;
using Marketplace.BuildingBlocks.Correlation;
using Marketplace.BuildingBlocks.Observability;
using Marketplace.Contracts.Events;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Polly;
using Polly.Retry;
using Serilog.Context;

namespace Marketplace.BuildingBlocks.Messaging;

/// <summary>
/// At-least-once consumer: the offset is committed only after the handler
/// finished. A message that keeps failing is moved to "{topic}.dlq" so it
/// does not block the partition forever.
/// </summary>
public sealed class KafkaConsumerService<THandler>(
    IServiceScopeFactory scopeFactory,
    IKafkaProducer producer,
    KafkaOptions options,
    string groupId,
    IReadOnlyCollection<string> topics,
    ILogger<KafkaConsumerService<THandler>> logger) : BackgroundService
    where THandler : IIntegrationEventHandler
{
    private static readonly Counter<long> Consumed =
        Telemetry.Meter.CreateCounter<long>("marketplace.messages.consumed", description: "Consumed Kafka messages by outcome");

    private readonly ResiliencePipeline _retry = new ResiliencePipelineBuilder()
        .AddRetry(new RetryStrategyOptions
        {
            MaxRetryAttempts = 4,
            Delay = TimeSpan.FromMilliseconds(200),
            BackoffType = DelayBackoffType.Exponential,
            UseJitter = true,
            ShouldHandle = new PredicateBuilder().Handle<Exception>(ex => ex is not OperationCanceledException),
        })
        .Build();

    // Consume() is a blocking call, so the loop runs on its own thread.
    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.Factory.StartNew(() => RunAsync(stoppingToken), stoppingToken, TaskCreationOptions.LongRunning, TaskScheduler.Default).Unwrap();

    private async Task RunAsync(CancellationToken stoppingToken)
    {
        var config = new ConsumerConfig
        {
            BootstrapServers = options.BootstrapServers,
            GroupId = groupId,
            EnableAutoCommit = false,
            AutoOffsetReset = AutoOffsetReset.Earliest,
            AllowAutoCreateTopics = true,
        };

        using var consumer = new ConsumerBuilder<string, string>(config)
            .SetErrorHandler((_, e) => logger.LogWarning("Kafka consumer error: {Reason}", e.Reason))
            .Build();
        consumer.Subscribe(topics);
        logger.LogInformation("Consumer {GroupId} subscribed to {Topics}", groupId, topics);

        while (!stoppingToken.IsCancellationRequested)
        {
            ConsumeResult<string, string>? result;
            try
            {
                result = consumer.Consume(stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ConsumeException ex)
            {
                logger.LogWarning(ex, "Consume failed, retrying in 1s");
                await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken);
                continue;
            }

            if (result?.Message is null)
            {
                continue;
            }

            await ProcessAsync(result, stoppingToken);

            try
            {
                consumer.Commit(result);
            }
            catch (KafkaException ex)
            {
                // The message will be redelivered; the handler is idempotent.
                logger.LogWarning(ex, "Offset commit failed for {TopicPartitionOffset}", result.TopicPartitionOffset);
            }
        }

        consumer.Close();
    }

    private async Task ProcessAsync(ConsumeResult<string, string> result, CancellationToken stoppingToken)
    {
        EventEnvelope? envelope;
        try
        {
            envelope = JsonSerializer.Deserialize<EventEnvelope>(result.Message.Value, EventJson.Options);
        }
        catch (JsonException)
        {
            envelope = null;
        }

        if (envelope is null)
        {
            logger.LogError("Malformed message at {TopicPartitionOffset}, moving to DLQ", result.TopicPartitionOffset);
            await SendToDlqAsync(result, stoppingToken);
            return;
        }

        ActivityContext.TryParse(envelope.TraceParent, null, out var parent);
        using var activity = Telemetry.ActivitySource.StartActivity($"{result.Topic} process", ActivityKind.Consumer, parent);
        activity?.SetTag("messaging.system", "kafka");
        activity?.SetTag("messaging.destination.name", result.Topic);
        activity?.SetTag("messaging.message.id", envelope.MessageId.ToString());
        activity?.SetTag("messaging.consumer.group.name", groupId);

        CorrelationId.Current = envelope.CorrelationId ?? CorrelationId.New();
        using var logScope = LogContext.PushProperty(CorrelationId.LogPropertyName, CorrelationId.Current);

        try
        {
            await _retry.ExecuteAsync(async ct =>
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var handler = scope.ServiceProvider.GetRequiredService<THandler>();
                await handler.HandleAsync(envelope, ct);
            }, stoppingToken);

            Consumed.Add(1, new("topic", result.Topic), new("outcome", "ok"));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
            logger.LogError(ex, "Handler failed for {Type} {MessageId}, moving to DLQ", envelope.Type, envelope.MessageId);
            Consumed.Add(1, new("topic", result.Topic), new("outcome", "dlq"));
            await SendToDlqAsync(result, stoppingToken);
        }
    }

    private async Task SendToDlqAsync(ConsumeResult<string, string> result, CancellationToken ct)
    {
        try
        {
            await producer.ProduceAsync($"{result.Topic}.dlq", result.Message.Key ?? "", result.Message.Value, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Last resort: the payload is in the log, so nothing is silently lost.
            logger.LogError(ex, "Failed to write to DLQ. Payload: {Payload}", result.Message.Value);
        }
    }
}
