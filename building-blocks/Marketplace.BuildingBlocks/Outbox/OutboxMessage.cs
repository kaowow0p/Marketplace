using System.Diagnostics;
using System.Text.Json;
using Marketplace.BuildingBlocks.Correlation;
using Marketplace.Contracts.Events;
using Microsoft.EntityFrameworkCore;

namespace Marketplace.BuildingBlocks.Outbox;

public sealed class OutboxMessage
{
    public Guid Id { get; set; }
    public string Type { get; set; } = "";
    public string Topic { get; set; } = "";
    public string MessageKey { get; set; } = "";
    /// <summary>Full serialized <see cref="EventEnvelope"/>.</summary>
    public string Payload { get; set; } = "";
    public DateTimeOffset OccurredAt { get; set; }
    public DateTimeOffset? ProcessedAt { get; set; }
    public int Attempts { get; set; }
    public string? LastError { get; set; }
}

public interface IOutboxDbContext
{
    DbSet<OutboxMessage> OutboxMessages { get; }
}

public static class OutboxDbContextExtensions
{
    /// <summary>
    /// Adds an event to the outbox. It is saved by the caller's SaveChanges, in the
    /// same transaction as the business change.
    /// </summary>
    public static OutboxMessage AddOutboxMessage(
        this IOutboxDbContext db, string topic, string key, IIntegrationEvent integrationEvent, DateTimeOffset now)
    {
        var envelope = new EventEnvelope(
            MessageId: Guid.CreateVersion7(),
            Type: integrationEvent.GetType().Name,
            OccurredAt: now,
            CorrelationId: CorrelationId.Current,
            TraceParent: Activity.Current?.Id,
            Payload: JsonSerializer.SerializeToElement(integrationEvent, integrationEvent.GetType(), EventJson.Options));

        var message = new OutboxMessage
        {
            Id = envelope.MessageId,
            Type = envelope.Type,
            Topic = topic,
            MessageKey = key,
            Payload = JsonSerializer.Serialize(envelope, EventJson.Options),
            OccurredAt = now,
        };
        db.OutboxMessages.Add(message);
        return message;
    }

    public static ModelBuilder ApplyOutbox(this ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<OutboxMessage>(e =>
        {
            // Explicit names: the publisher uses raw SQL against this table.
            e.ToTable("outbox_messages");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.Type).HasColumnName("type").HasMaxLength(200);
            e.Property(x => x.Topic).HasColumnName("topic").HasMaxLength(200);
            e.Property(x => x.MessageKey).HasColumnName("message_key").HasMaxLength(200);
            e.Property(x => x.Payload).HasColumnName("payload").HasColumnType("jsonb");
            e.Property(x => x.OccurredAt).HasColumnName("occurred_at");
            e.Property(x => x.ProcessedAt).HasColumnName("processed_at");
            e.Property(x => x.Attempts).HasColumnName("attempts");
            e.Property(x => x.LastError).HasColumnName("last_error");
            e.HasIndex(x => x.OccurredAt)
                .HasDatabaseName("ix_outbox_messages_unprocessed")
                .HasFilter("processed_at IS NULL");
        });
        return modelBuilder;
    }
}
