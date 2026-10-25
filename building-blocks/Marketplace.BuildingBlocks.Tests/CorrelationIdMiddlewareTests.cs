using Marketplace.BuildingBlocks.Correlation;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;

namespace Marketplace.BuildingBlocks.Tests;

public sealed class CorrelationIdMiddlewareTests : IAsyncLifetime
{
    private WebApplication _app = null!;
    private HttpClient _client = null!;

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        _app = builder.Build();
        _app.UseMiddleware<CorrelationIdMiddleware>();
        _app.MapGet("/echo", () => Results.Text(CorrelationId.Current ?? "none"));
        await _app.StartAsync();
        _client = _app.GetTestClient();
    }

    public async Task DisposeAsync() => await _app.DisposeAsync();

    [Fact]
    public async Task Generates_id_when_header_is_missing()
    {
        var response = await _client.GetAsync("/echo");

        var body = await response.Content.ReadAsStringAsync();
        Assert.Equal(32, body.Length);
        Assert.Equal(body, response.Headers.GetValues(CorrelationId.HeaderName).Single());
    }

    [Fact]
    public async Task Keeps_valid_incoming_id()
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/echo");
        request.Headers.Add(CorrelationId.HeaderName, "abc-123");

        var response = await _client.SendAsync(request);

        Assert.Equal("abc-123", await response.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("bad value with spaces")]
    [InlineData("<script>")]
    public async Task Replaces_invalid_incoming_id(string incoming)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/echo");
        request.Headers.TryAddWithoutValidation(CorrelationId.HeaderName, incoming);

        var response = await _client.SendAsync(request);

        var body = await response.Content.ReadAsStringAsync();
        Assert.NotEqual(incoming, body);
        Assert.Equal(32, body.Length);
    }
}
