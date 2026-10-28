using Catalog.Api.Data;
using Catalog.Api.Endpoints;
using Catalog.Api.Grpc;
using Catalog.Api.Images;
using FluentValidation;
using Marketplace.BuildingBlocks;
using Marketplace.BuildingBlocks.Auth;
using Marketplace.BuildingBlocks.Health;
using Marketplace.BuildingBlocks.Messaging;
using Marketplace.BuildingBlocks.Outbox;
using Marketplace.BuildingBlocks.Persistence;
using Marketplace.BuildingBlocks.Web;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using Minio;

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults("catalog");
builder.Services.AddPostgres<CatalogDbContext>(builder.Configuration);
builder.Services.AddRedis(builder.Configuration, HealthStatus.Degraded);
builder.Services.AddKafka(builder.Configuration);
builder.Services.AddOutboxPublisher<CatalogDbContext>();
builder.Services.AddJwtAuth(builder.Configuration);
builder.Services.AddSwaggerWithJwt("Catalog API");
builder.Services.AddValidatorsFromAssemblyContaining<Program>();
builder.Services.AddGrpc();

builder.Services.Configure<MinioOptions>(builder.Configuration.GetSection("Minio"));
builder.Services.AddSingleton<IMinioClient>(sp =>
{
    var o = sp.GetRequiredService<IOptions<MinioOptions>>().Value;
    return new MinioClient().WithEndpoint(o.Endpoint).WithCredentials(o.AccessKey, o.SecretKey).Build();
});
builder.Services.AddSingleton<ImageStorage>();
builder.Services.AddScoped<ProductCache>();
builder.Services.AddHealthChecks().AddCheck<MinioHealthCheck>("minio", HealthStatus.Degraded, [HealthExtensions.ReadyTag]);

var app = builder.Build();

app.UseServiceDefaults();
app.UseAuthentication();
app.UseAuthorization();
app.MapProductEndpoints();
app.MapGrpcService<CatalogGrpcService>();

await app.MigrateDatabaseAsync<CatalogDbContext>();

app.Run();

public partial class Program;
