using System.Globalization;
using Catalog.Api.Data;
using Grpc.Core;
using Marketplace.Contracts.Grpc.Catalog;
using Microsoft.EntityFrameworkCore;

namespace Catalog.Api.Grpc;

/// <summary>Used by Orders to get current prices; the client never sends prices itself.</summary>
public sealed class CatalogGrpcService(CatalogDbContext db) : CatalogGrpc.CatalogGrpcBase
{
    private const int MaxIds = 100;

    public override async Task<GetProductsReply> GetProducts(GetProductsRequest request, ServerCallContext context)
    {
        if (request.ProductIds.Count > MaxIds)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, $"At most {MaxIds} ids per call."));
        }

        var ids = request.ProductIds.Select(id => Guid.TryParse(id, out var g) ? g : Guid.Empty)
            .Where(g => g != Guid.Empty).Distinct().ToList();
        var products = await db.Products.AsNoTracking().Where(p => ids.Contains(p.Id)).ToListAsync(context.CancellationToken);

        var reply = new GetProductsReply();
        reply.Products.AddRange(products.Select(p => new ProductInfo
        {
            ProductId = p.Id.ToString(),
            Name = p.Name,
            Price = p.Price.ToString(CultureInfo.InvariantCulture),
            IsActive = p.IsActive,
        }));
        return reply;
    }
}
