using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Catalog.Api.Endpoints;
using Grpc.Net.Client;
using Marketplace.BuildingBlocks.Auth;
using Marketplace.BuildingBlocks.Outbox;
using Marketplace.Contracts.Events;
using Marketplace.Contracts.Grpc.Catalog;
using Marketplace.Testing;
using Microsoft.Extensions.DependencyInjection;
using StackExchange.Redis;

namespace Catalog.Tests;

[Trait("Category", "Integration")]
public sealed class ProductApiTests(CatalogFactory factory) : IClassFixture<CatalogFactory>
{
    private readonly HttpClient _admin = factory.CreateClient().WithUser(Guid.NewGuid(), Roles.Admin);
    private readonly HttpClient _anonymous = factory.CreateClient();

    private static ProductRequest NewRequest(string category = "phones", decimal price = 199.90m) =>
        new($"Phone {Guid.NewGuid():N}", "Flash sale phone", category, price);

    private async Task<ProductResponse> CreateAsync(ProductRequest? request = null)
    {
        var response = await _admin.PostAsJsonAsync("/api/products", request ?? NewRequest());
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<ProductResponse>())!;
    }

    private async Task PublishOutboxAsync() =>
        await factory.Services.GetRequiredService<OutboxPublisher<Api.Data.CatalogDbContext>>().PublishBatchAsync(CancellationToken.None);

    [Fact]
    public async Task Admin_creates_product_and_ProductCreated_is_published()
    {
        var product = await CreateAsync();

        await PublishOutboxAsync();

        var envelope = Assert.Single(factory.Kafka.Envelopes(Topics.Products), e => e.Type == nameof(ProductCreated) && e.GetPayload<ProductCreated>().ProductId == product.Id);
        Assert.Equal(199.90m, envelope.GetPayload<ProductCreated>().Price);
    }

    [Fact]
    public async Task Only_admin_can_write()
    {
        var customer = factory.CreateClient().WithUser(Guid.NewGuid());

        Assert.Equal(HttpStatusCode.Unauthorized, (await _anonymous.PostAsJsonAsync("/api/products", NewRequest())).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await customer.PostAsJsonAsync("/api/products", NewRequest())).StatusCode);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(10.123)]
    public async Task Invalid_price_returns_400(decimal price)
    {
        var response = await _admin.PostAsJsonAsync("/api/products", NewRequest(price: price));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Get_is_cached_and_update_invalidates_cache()
    {
        var product = await CreateAsync();
        var redis = factory.Services.GetRequiredService<IConnectionMultiplexer>().GetDatabase();
        var key = $"catalog:product:{product.Id}";

        await _anonymous.GetFromJsonAsync<ProductResponse>($"/api/products/{product.Id}");
        Assert.True(await redis.KeyExistsAsync(key));

        var update = await _admin.PutAsJsonAsync($"/api/products/{product.Id}", NewRequest(price: 149.50m));
        Assert.Equal(HttpStatusCode.OK, update.StatusCode);
        Assert.False(await redis.KeyExistsAsync(key));

        var fresh = await _anonymous.GetFromJsonAsync<ProductResponse>($"/api/products/{product.Id}");
        Assert.Equal(149.50m, fresh!.Price);
        Assert.Equal(2, fresh.Version);
    }

    [Fact]
    public async Task List_filters_by_category_and_hides_inactive()
    {
        var category = $"cat-{Guid.NewGuid():N}";
        await CreateAsync(NewRequest(category));
        await CreateAsync(NewRequest(category));
        await CreateAsync(NewRequest(category) with { IsActive = false });

        var page = await _anonymous.GetFromJsonAsync<PagedResponse<ProductResponse>>($"/api/products?category={category}");

        Assert.Equal(2, page!.Total);
        Assert.All(page.Items, p => Assert.Equal(category, p.Category));
    }

    [Fact]
    public async Task Image_upload_and_download_round_trip()
    {
        var product = await CreateAsync();
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3];
        var content = new MultipartFormDataContent();
        var file = new ByteArrayContent(png);
        file.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        content.Add(file, "file", "phone.png");

        var upload = await _admin.PostAsync($"/api/products/{product.Id}/image", content);
        Assert.Equal(HttpStatusCode.OK, upload.StatusCode);
        var updated = (await upload.Content.ReadFromJsonAsync<ProductResponse>())!;
        Assert.Equal($"/api/products/{product.Id}/image", updated.ImageUrl);

        var download = await _anonymous.GetAsync(updated.ImageUrl);
        Assert.Equal("image/png", download.Content.Headers.ContentType!.MediaType);
        Assert.Equal(png, await download.Content.ReadAsByteArrayAsync());
    }

    [Fact]
    public async Task Upload_rejects_non_image()
    {
        var product = await CreateAsync();
        var content = new MultipartFormDataContent();
        var file = new StringContent("#!/bin/sh");
        file.Headers.ContentType = new MediaTypeHeaderValue("text/x-sh");
        content.Add(file, "file", "evil.sh");

        var response = await _admin.PostAsync($"/api/products/{product.Id}/image", content);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Delete_removes_product_and_publishes_ProductDeleted()
    {
        var product = await CreateAsync();

        Assert.Equal(HttpStatusCode.NoContent, (await _admin.DeleteAsync($"/api/products/{product.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _anonymous.GetAsync($"/api/products/{product.Id}")).StatusCode);

        await PublishOutboxAsync();
        Assert.Contains(factory.Kafka.Envelopes(Topics.Products), e => e.Type == nameof(ProductDeleted) && e.GetPayload<ProductDeleted>().ProductId == product.Id);
    }

    [Fact]
    public async Task Grpc_GetProducts_returns_prices_and_skips_unknown_ids()
    {
        var product = await CreateAsync(NewRequest(price: 1234.56m));
        using var channel = GrpcChannel.ForAddress(factory.Server.BaseAddress, new GrpcChannelOptions { HttpHandler = factory.Server.CreateHandler() });
        var client = new CatalogGrpc.CatalogGrpcClient(channel);

        var reply = await client.GetProductsAsync(new GetProductsRequest { ProductIds = { product.Id.ToString(), Guid.NewGuid().ToString(), "garbage" } });

        var info = Assert.Single(reply.Products);
        Assert.Equal("1234.56", info.Price);
        Assert.True(info.IsActive);
    }
}

[Trait("Category", "Integration")]
public sealed class RedisDownTests(CatalogWithoutRedisFactory factory) : IClassFixture<CatalogWithoutRedisFactory>
{
    [Fact]
    public async Task Reads_and_writes_work_from_database_when_redis_is_down()
    {
        var admin = factory.CreateClient().WithUser(Guid.NewGuid(), Roles.Admin);
        var created = await admin.PostAsJsonAsync("/api/products", new ProductRequest("Phone", "", "phones", 10m));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var product = (await created.Content.ReadFromJsonAsync<ProductResponse>())!;

        var read = await factory.CreateClient().GetAsync($"/api/products/{product.Id}");
        var ready = await factory.CreateClient().GetAsync("/health/ready");

        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        Assert.Equal(HttpStatusCode.OK, ready.StatusCode);
        Assert.Contains("Degraded", await ready.Content.ReadAsStringAsync());
    }
}
