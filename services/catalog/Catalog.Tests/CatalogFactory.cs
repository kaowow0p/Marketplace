using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Marketplace.Testing;
using Microsoft.AspNetCore.Hosting;
using Testcontainers.Redis;

namespace Catalog.Tests;

/// <summary>Catalog with real PostgreSQL, Redis and MinIO containers.</summary>
public class CatalogFactory : ServiceFactory<Program>
{
    // Same image as docker-compose.yml (official MinIO images are no longer published).
    private const string MinioImage = "cgr.dev/chainguard/minio@sha256:113218d9c3d1030eb74b91facc799365d06b6a427a3b842b168163ddd07113fe";

    private readonly RedisContainer _redis = new RedisBuilder("redis:8.2.10-alpine").Build();

    private readonly IContainer _minio = new ContainerBuilder(MinioImage)
        .WithCommand("server", "/data")
        .WithEnvironment("MINIO_ROOT_USER", "minioadmin")
        .WithEnvironment("MINIO_ROOT_PASSWORD", "minioadmin")
        .WithPortBinding(9000, true)
        .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(r => r.ForPath("/minio/health/live").ForPort(9000)))
        .Build();

    public string RedisConnectionString => _redis.GetConnectionString();

    public override async Task InitializeAsync()
    {
        await Task.WhenAll(base.InitializeAsync(), _redis.StartAsync(), _minio.StartAsync());
    }

    protected override void ConfigureSettings(IWebHostBuilder builder)
    {
        builder.UseSetting("ConnectionStrings:Redis", RedisSetting);
        builder.UseSetting("Minio:Endpoint", $"{_minio.Hostname}:{_minio.GetMappedPublicPort(9000)}");
        builder.UseSetting("Minio:AccessKey", "minioadmin");
        builder.UseSetting("Minio:SecretKey", "minioadmin");
    }

    protected virtual string RedisSetting => RedisConnectionString;
}

/// <summary>Redis points to a closed port: Catalog must still serve reads from PostgreSQL.</summary>
public sealed class CatalogWithoutRedisFactory : CatalogFactory
{
    protected override string RedisSetting => "localhost:1,connectTimeout=500,syncTimeout=500,asyncTimeout=500";
}
