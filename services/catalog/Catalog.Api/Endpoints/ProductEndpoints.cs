using Catalog.Api.Data;
using Catalog.Api.Domain;
using Catalog.Api.Images;
using FluentValidation;
using Marketplace.BuildingBlocks.Auth;
using Marketplace.BuildingBlocks.Outbox;
using Marketplace.BuildingBlocks.Web;
using Marketplace.Contracts.Events;
using Microsoft.EntityFrameworkCore;

namespace Catalog.Api.Endpoints;

public sealed record ProductRequest(string Name, string Description, string Category, decimal Price, bool IsActive = true);

public sealed record ProductResponse(
    Guid Id, string Name, string Description, string Category, decimal Price, string? ImageUrl, bool IsActive, long Version);

public sealed record PagedResponse<T>(IReadOnlyList<T> Items, int Page, int PageSize, int Total);

public sealed class ProductRequestValidator : AbstractValidator<ProductRequest>
{
    public ProductRequestValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(200);
        RuleFor(x => x.Description).MaximumLength(4000);
        RuleFor(x => x.Category).NotEmpty().MaximumLength(100);
        RuleFor(x => x.Price).GreaterThan(0).LessThan(10_000_000).PrecisionScale(12, 2, ignoreTrailingZeros: true);
    }
}

public static class ProductEndpoints
{
    private const long MaxImageBytes = 5 * 1024 * 1024;
    private static readonly HashSet<string> ImageTypes = ["image/jpeg", "image/png", "image/webp"];

    public static ProductResponse ToResponse(this Product p) => new(
        p.Id, p.Name, p.Description, p.Category, p.Price,
        p.ImageObjectKey is null ? null : $"/api/products/{p.Id}/image",
        p.IsActive, p.Version);

    public static IEndpointRouteBuilder MapProductEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/products").WithTags("Products");

        group.MapGet("/", async (CatalogDbContext db, string? category, int page = 1, int pageSize = 20, CancellationToken ct = default) =>
        {
            page = Math.Max(page, 1);
            pageSize = Math.Clamp(pageSize, 1, 100);
            var query = db.Products.AsNoTracking().Where(p => p.IsActive);
            if (!string.IsNullOrWhiteSpace(category))
            {
                query = query.Where(p => p.Category == category);
            }

            var total = await query.CountAsync(ct);
            var items = await query.OrderBy(p => p.Name).ThenBy(p => p.Id)
                .Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
            return Results.Ok(new PagedResponse<ProductResponse>(items.Select(p => p.ToResponse()).ToList(), page, pageSize, total));
        })
        .Produces<PagedResponse<ProductResponse>>();

        group.MapGet("/{id:guid}", async (Guid id, CatalogDbContext db, ProductCache cache, CancellationToken ct) =>
        {
            var cached = await cache.GetAsync(id);
            if (cached is not null)
            {
                return Results.Ok(cached);
            }

            var product = await db.Products.AsNoTracking().SingleOrDefaultAsync(p => p.Id == id, ct);
            if (product is null)
            {
                return Results.NotFound();
            }

            var response = product.ToResponse();
            await cache.SetAsync(response);
            return Results.Ok(response);
        })
        .Produces<ProductResponse>()
        .Produces(StatusCodes.Status404NotFound);

        group.MapPost("/", async (ProductRequest request, CatalogDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            var now = clock.GetUtcNow();
            var product = new Product
            {
                Id = Guid.CreateVersion7(),
                Name = request.Name,
                Description = request.Description,
                Category = request.Category,
                Price = request.Price,
                IsActive = request.IsActive,
                CreatedAt = now,
                UpdatedAt = now,
                Version = 1,
            };
            db.Products.Add(product);
            db.AddOutboxMessage(Topics.Products, product.Id.ToString(), ToCreated(product), now);
            await db.SaveChangesAsync(ct);
            return Results.Created($"/api/products/{product.Id}", product.ToResponse());
        })
        .Validate<ProductRequest>()
        .RequireAuthorization(Policies.Admin)
        .Produces<ProductResponse>(StatusCodes.Status201Created);

        group.MapPut("/{id:guid}", async (Guid id, ProductRequest request, CatalogDbContext db, ProductCache cache, TimeProvider clock, CancellationToken ct) =>
        {
            var product = await db.Products.SingleOrDefaultAsync(p => p.Id == id, ct);
            if (product is null)
            {
                return Results.NotFound();
            }

            product.Name = request.Name;
            product.Description = request.Description;
            product.Category = request.Category;
            product.Price = request.Price;
            product.IsActive = request.IsActive;
            await SaveChangedAsync(db, cache, product, clock.GetUtcNow(), ct);
            return Results.Ok(product.ToResponse());
        })
        .Validate<ProductRequest>()
        .RequireAuthorization(Policies.Admin)
        .Produces<ProductResponse>()
        .Produces(StatusCodes.Status404NotFound);

        group.MapDelete("/{id:guid}", async (Guid id, CatalogDbContext db, ProductCache cache, ImageStorage images, TimeProvider clock, CancellationToken ct) =>
        {
            var product = await db.Products.SingleOrDefaultAsync(p => p.Id == id, ct);
            if (product is null)
            {
                return Results.NotFound();
            }

            db.Products.Remove(product);
            db.AddOutboxMessage(Topics.Products, id.ToString(), new ProductDeleted(id, product.Version + 1), clock.GetUtcNow());
            await db.SaveChangesAsync(ct);
            await cache.RemoveAsync(id);
            if (product.ImageObjectKey is not null)
            {
                await images.TryDeleteAsync(product.ImageObjectKey, ct);
            }

            return Results.NoContent();
        })
        .RequireAuthorization(Policies.Admin)
        .Produces(StatusCodes.Status204NoContent);

        group.MapPost("/{id:guid}/image", async (Guid id, IFormFile file, CatalogDbContext db, ProductCache cache, ImageStorage images, TimeProvider clock, CancellationToken ct) =>
        {
            if (file.Length is 0 or > MaxImageBytes || !ImageTypes.Contains(file.ContentType))
            {
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["file"] = ["JPEG, PNG or WebP image up to 5 MB is required."],
                });
            }

            var product = await db.Products.SingleOrDefaultAsync(p => p.Id == id, ct);
            if (product is null)
            {
                return Results.NotFound();
            }

            // New key per upload: no stale image is ever served from a cache or CDN.
            var objectKey = $"{id}/{Guid.NewGuid():N}";
            await using (var stream = file.OpenReadStream())
            {
                await images.UploadAsync(objectKey, stream, file.Length, file.ContentType, ct);
            }

            var oldKey = product.ImageObjectKey;
            product.ImageObjectKey = objectKey;
            await SaveChangedAsync(db, cache, product, clock.GetUtcNow(), ct);
            if (oldKey is not null)
            {
                await images.TryDeleteAsync(oldKey, ct);
            }

            return Results.Ok(product.ToResponse());
        })
        .DisableAntiforgery()
        .RequireAuthorization(Policies.Admin)
        .Produces<ProductResponse>();

        group.MapGet("/{id:guid}/image", async (Guid id, CatalogDbContext db, ImageStorage images, CancellationToken ct) =>
        {
            var key = await db.Products.Where(p => p.Id == id).Select(p => p.ImageObjectKey).SingleOrDefaultAsync(ct);
            if (key is null)
            {
                return Results.NotFound();
            }

            var (bytes, contentType) = await images.DownloadAsync(key, ct);
            return Results.File(bytes, contentType);
        })
        .Produces(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status404NotFound);

        return app;
    }

    private static async Task SaveChangedAsync(CatalogDbContext db, ProductCache cache, Product product, DateTimeOffset now, CancellationToken ct)
    {
        product.UpdatedAt = now;
        product.Version++;
        var e = ToCreated(product);
        db.AddOutboxMessage(Topics.Products, product.Id.ToString(),
            new ProductUpdated(e.ProductId, e.Name, e.Description, e.Category, e.Price, e.ImageUrl, e.IsActive, e.Version), now);
        await db.SaveChangesAsync(ct);
        await cache.RemoveAsync(product.Id);
    }

    private static ProductCreated ToCreated(Product p) => new(
        p.Id, p.Name, p.Description, p.Category, p.Price, p.ToResponse().ImageUrl, p.IsActive, p.Version);
}
