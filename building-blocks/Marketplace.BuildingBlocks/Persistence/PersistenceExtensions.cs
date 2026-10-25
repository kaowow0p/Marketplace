using Marketplace.BuildingBlocks.Health;
using Microsoft.AspNetCore.Builder;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Polly;
using Polly.Retry;

namespace Marketplace.BuildingBlocks.Persistence;

public static class PersistenceExtensions
{
    /// <summary>EF Core + Npgsql with snake_case names, plus a readiness check for the database.</summary>
    public static IServiceCollection AddPostgres<TDbContext>(
        this IServiceCollection services, IConfiguration configuration, string connectionStringName = "Postgres")
        where TDbContext : DbContext
    {
        var connectionString = configuration.GetConnectionString(connectionStringName)
            ?? throw new InvalidOperationException($"ConnectionStrings:{connectionStringName} is not configured.");

        services.AddDbContext<TDbContext>(o => o
            .UseNpgsql(connectionString)
            .UseSnakeCaseNamingConvention());

        services.AddHealthChecks().AddNpgSql(connectionString, name: "postgres", tags: [HealthExtensions.ReadyTag]);
        return services;
    }

    /// <summary>
    /// Applies EF Core migrations when Database:MigrateOnStartup is true (dev and tests).
    /// Retries because in docker compose the database may still be starting.
    /// </summary>
    public static async Task MigrateDatabaseAsync<TDbContext>(this WebApplication app) where TDbContext : DbContext
    {
        if (!app.Configuration.GetValue("Database:MigrateOnStartup", false))
        {
            return;
        }

        var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Migrations");
        var pipeline = new ResiliencePipelineBuilder()
            .AddRetry(new RetryStrategyOptions
            {
                MaxRetryAttempts = 10,
                Delay = TimeSpan.FromSeconds(2),
                OnRetry = args =>
                {
                    logger.LogWarning(args.Outcome.Exception, "Migration attempt {Attempt} failed", args.AttemptNumber + 1);
                    return default;
                },
            })
            .Build();

        await pipeline.ExecuteAsync(async ct =>
        {
            await using var scope = app.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<TDbContext>();
            await db.Database.MigrateAsync(ct);
        });
        logger.LogInformation("Database migrations applied for {DbContext}", typeof(TDbContext).Name);
    }
}
