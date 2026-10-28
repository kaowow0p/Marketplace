namespace Catalog.Api.Domain;

public sealed class Product
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string Category { get; set; } = "";
    public decimal Price { get; set; }
    public string? ImageObjectKey { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    /// <summary>Incremented on every change; consumers (Search) use it to ignore stale events.</summary>
    public long Version { get; set; }
}
