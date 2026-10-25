using System.Net;
using Marketplace.BuildingBlocks.Health;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Marketplace.BuildingBlocks.Tests;

public sealed class HealthEndpointsTests
{
    private static async Task<WebApplication> StartAsync(HealthCheckResult readyResult)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddHealthChecks()
            .AddCheck("dependency", () => readyResult, tags: [HealthExtensions.ReadyTag]);
        var app = builder.Build();
        app.MapHealthEndpoints();
        await app.StartAsync();
        return app;
    }

    [Fact]
    public async Task Live_is_ok_even_when_dependency_is_down()
    {
        await using var app = await StartAsync(HealthCheckResult.Unhealthy("db down"));

        var response = await app.GetTestClient().GetAsync("/health/live");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Ready_fails_when_dependency_is_down()
    {
        await using var app = await StartAsync(HealthCheckResult.Unhealthy("db down"));

        var response = await app.GetTestClient().GetAsync("/health/ready");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Contains("db down", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Ready_is_ok_when_optional_dependency_is_degraded()
    {
        await using var app = await StartAsync(HealthCheckResult.Degraded("cache down"));

        var response = await app.GetTestClient().GetAsync("/health/ready");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("Degraded", await response.Content.ReadAsStringAsync());
    }
}
