using System.Collections.Concurrent;
using System.Text.Json;
using Marketplace.BuildingBlocks.Messaging;
using Marketplace.Contracts.Events;

namespace Marketplace.Testing;

/// <summary>In-memory producer: records what would be sent to Kafka.</summary>
public sealed class FakeKafkaProducer : IKafkaProducer
{
    private readonly ConcurrentQueue<(string Topic, string Key, string Value)> _sent = new();

    public bool Fail { get; set; }

    public IReadOnlyList<(string Topic, string Key, string Value)> Sent => _sent.ToList();

    public IEnumerable<EventEnvelope> Envelopes(string topic) =>
        _sent.Where(s => s.Topic == topic)
            .Select(s => JsonSerializer.Deserialize<EventEnvelope>(s.Value, EventJson.Options)!);

    public Task ProduceAsync(string topic, string key, string value, CancellationToken cancellationToken)
    {
        if (Fail)
        {
            throw new InvalidOperationException("Kafka is down (fake)");
        }

        _sent.Enqueue((topic, key, value));
        return Task.CompletedTask;
    }
}
