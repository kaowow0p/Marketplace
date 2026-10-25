using System.Text.Json;

namespace Marketplace.Contracts.Events;

/// <summary>
/// Wrapper that travels through Kafka. Payload is kept as raw JSON so the
/// envelope can be read without knowing the concrete event type.
/// </summary>
public sealed record EventEnvelope(
    Guid MessageId,
    string Type,
    DateTimeOffset OccurredAt,
    string? CorrelationId,
    string? TraceParent,
    JsonElement Payload)
{
    public T GetPayload<T>() =>
        Payload.Deserialize<T>(EventJson.Options)
        ?? throw new InvalidOperationException($"Empty payload for message {MessageId} ({Type}).");
}

public static class EventJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
}
