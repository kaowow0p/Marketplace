using Marketplace.Contracts.Events;
using Microsoft.EntityFrameworkCore;

namespace Marketplace.BuildingBlocks.Inbox;

public sealed class InboxMessage
{
    public Guid MessageId { get; set; }
    public string Consumer { get; set; } = "";
    public DateTimeOffset ProcessedAt { get; set; }
}

public interface IInboxDbContext
{
    DbSet<InboxMessage> InboxMessages { get; }
}

public static class InboxDbContextExtensions
{
    public static ModelBuilder ApplyInbox(this ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<InboxMessage>(e =>
        {
            e.ToTable("inbox_messages");
            e.HasKey(x => new { x.MessageId, x.Consumer });
            e.Property(x => x.MessageId).HasColumnName("message_id");
            e.Property(x => x.Consumer).HasColumnName("consumer").HasMaxLength(100);
            e.Property(x => x.ProcessedAt).HasColumnName("processed_at");
        });
        return modelBuilder;
    }

    /// <summary>
    /// Runs <paramref name="handle"/> at most once per (message id, consumer).
    /// The inbox row and the handler's changes are committed in one transaction,
    /// so a crash in between leaves neither and the redelivered message is
    /// processed again. Returns false when the message was already processed.
    /// </summary>
    public static async Task<bool> ProcessOnceAsync<TDbContext>(
        this TDbContext db, EventEnvelope envelope, string consumer,
        Func<CancellationToken, Task> handle, CancellationToken ct)
        where TDbContext : DbContext, IInboxDbContext
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        // A concurrent duplicate blocks on the unique key until we commit, then gets 0 rows.
        var inserted = await db.Database.ExecuteSqlAsync(
            $"INSERT INTO inbox_messages (message_id, consumer, processed_at) VALUES ({envelope.MessageId}, {consumer}, {DateTimeOffset.UtcNow}) ON CONFLICT DO NOTHING",
            ct);
        if (inserted == 0)
        {
            await tx.RollbackAsync(ct);
            return false;
        }

        await handle(ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return true;
    }
}
