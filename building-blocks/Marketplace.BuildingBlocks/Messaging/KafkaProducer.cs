using Confluent.Kafka;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Marketplace.BuildingBlocks.Messaging;

public interface IKafkaProducer
{
    Task ProduceAsync(string topic, string key, string value, CancellationToken cancellationToken);
}

/// <summary>One long-lived producer per process (Confluent producers are thread-safe and expensive to create).</summary>
public sealed class KafkaProducer : IKafkaProducer, IDisposable
{
    private readonly IProducer<string, string> _producer;

    public KafkaProducer(IOptions<KafkaOptions> options, ILogger<KafkaProducer> logger)
    {
        var config = new ProducerConfig
        {
            BootstrapServers = options.Value.BootstrapServers,
            Acks = Acks.All,
            EnableIdempotence = true,
            // Fail fast when Kafka is down; the outbox will retry later.
            MessageTimeoutMs = 10_000,
            SocketTimeoutMs = 10_000,
        };
        _producer = new ProducerBuilder<string, string>(config)
            .SetErrorHandler((_, e) => logger.LogWarning("Kafka producer error: {Reason}", e.Reason))
            .Build();
    }

    public async Task ProduceAsync(string topic, string key, string value, CancellationToken cancellationToken)
    {
        await _producer.ProduceAsync(topic, new Message<string, string> { Key = key, Value = value }, cancellationToken);
    }

    public void Dispose()
    {
        _producer.Flush(TimeSpan.FromSeconds(5));
        _producer.Dispose();
    }
}
