using Marketplace.Contracts.Events;

namespace Marketplace.BuildingBlocks.Messaging;

/// <summary>
/// Handles one consumed message. Resolved in a fresh DI scope per message.
/// Must be idempotent: the same message can be delivered more than once.
/// </summary>
public interface IIntegrationEventHandler
{
    Task HandleAsync(EventEnvelope envelope, CancellationToken cancellationToken);
}
