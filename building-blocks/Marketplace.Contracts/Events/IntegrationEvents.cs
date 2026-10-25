namespace Marketplace.Contracts.Events;

/// <summary>Marker for events published through the outbox.</summary>
public interface IIntegrationEvent;

public sealed record UserRegistered(Guid UserId, string Email) : IIntegrationEvent;

public sealed record ProductCreated(
    Guid ProductId, string Name, string Description, string Category,
    decimal Price, string? ImageUrl, bool IsActive, long Version) : IIntegrationEvent;

public sealed record ProductUpdated(
    Guid ProductId, string Name, string Description, string Category,
    decimal Price, string? ImageUrl, bool IsActive, long Version) : IIntegrationEvent;

public sealed record ProductDeleted(Guid ProductId, long Version) : IIntegrationEvent;

public sealed record OrderItemDto(Guid ProductId, string ProductName, decimal UnitPrice, int Quantity);

public sealed record OrderConfirmed(
    Guid OrderId, Guid UserId, IReadOnlyList<OrderItemDto> Items, decimal TotalAmount) : IIntegrationEvent;

public sealed record OrderCancelled(Guid OrderId, Guid UserId, string Reason) : IIntegrationEvent;
