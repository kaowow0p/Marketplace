using Catalog.Api.Domain;
using Marketplace.BuildingBlocks.Outbox;
using Microsoft.EntityFrameworkCore;

namespace Catalog.Api.Data;

public sealed class CatalogDbContext(DbContextOptions<CatalogDbContext> options) : DbContext(options), IOutboxDbContext
{
    public DbSet<Product> Products => Set<Product>();
    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Product>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.Name).HasMaxLength(200);
            e.Property(x => x.Description).HasMaxLength(4000);
            e.Property(x => x.Category).HasMaxLength(100);
            e.Property(x => x.Price).HasPrecision(12, 2);
            e.Property(x => x.ImageObjectKey).HasMaxLength(300);
            // Version doubles as the optimistic concurrency token for concurrent admin edits.
            e.Property(x => x.Version).IsConcurrencyToken();
            e.HasIndex(x => x.Category);
        });

        modelBuilder.ApplyOutbox();
    }
}
