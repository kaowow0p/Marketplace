using Marketplace.BuildingBlocks.Messaging;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Testcontainers.PostgreSql;
using Xunit;

namespace Marketplace.Testing;

/// <summary>
/// Runs a service in memory against a real PostgreSQL container, with Kafka
/// replaced by <see cref="FakeKafkaProducer"/> and telemetry export disabled.
/// </summary>
public class ServiceFactory<TProgram> : WebApplicationFactory<TProgram>, IAsyncLifetime
    where TProgram : class
{
    public const string TestSigningKey = "test-signing-key-0123456789abcdef-0123456789";

    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:17-alpine").Build();

    public FakeKafkaProducer Kafka { get; } = new();

    public string PostgresConnectionString => _postgres.GetConnectionString();

    public virtual async Task InitializeAsync() => await _postgres.StartAsync();

    async Task IAsyncLifetime.DisposeAsync()
    {
        await base.DisposeAsync();
        await _postgres.DisposeAsync();
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:Postgres", PostgresConnectionString);
        builder.UseSetting("Database:MigrateOnStartup", "true");
        builder.UseSetting("Otel:Endpoint", "");
        builder.UseSetting("Jwt:SigningKey", TestSigningKey);
        builder.UseSetting("Kafka:BootstrapServers", "localhost:1");
        ConfigureSettings(builder);

        builder.ConfigureServices(services =>
        {
            services.RemoveAll<IKafkaProducer>();
            services.AddSingleton<IKafkaProducer>(Kafka);
            ConfigureTestServices(services);
        });
    }

    protected virtual void ConfigureSettings(IWebHostBuilder builder)
    {
    }

    protected virtual void ConfigureTestServices(IServiceCollection services)
    {
    }
}
