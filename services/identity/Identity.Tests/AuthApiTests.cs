using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Identity.Api.Auth;
using Identity.Api.Data;
using Identity.Api.Endpoints;
using Marketplace.BuildingBlocks.Outbox;
using Marketplace.Contracts.Events;
using Marketplace.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Identity.Tests;

public sealed class IdentityFactory : ServiceFactory<Program>;

[Trait("Category", "Integration")]
public sealed class AuthApiTests(IdentityFactory factory) : IClassFixture<IdentityFactory>
{
    private readonly HttpClient _client = factory.CreateClient();

    private static string NewEmail() => $"user-{Guid.NewGuid():N}@test.local";

    private async Task<TokenPair> RegisterAsync(string email, string password = "Passw0rd!")
    {
        var response = await _client.PostAsJsonAsync("/api/auth/register", new RegisterRequest(email, password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<TokenPair>())!;
    }

    [Fact]
    public async Task Register_returns_tokens_and_me_works_with_access_token()
    {
        var email = NewEmail();
        var tokens = await RegisterAsync(email);

        var jwt = new JwtSecurityTokenHandler().ReadJwtToken(tokens.AccessToken);
        Assert.Equal("Customer", jwt.Claims.Single(c => c.Type == "role").Value);

        var request = new HttpRequestMessage(HttpMethod.Get, "/api/auth/me");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokens.AccessToken);
        var me = await (await _client.SendAsync(request)).Content.ReadFromJsonAsync<MeResponse>();
        Assert.Equal(email, me!.Email);
    }

    [Fact]
    public async Task Register_writes_UserRegistered_to_outbox_in_same_transaction()
    {
        var email = NewEmail();
        await RegisterAsync(email);

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var user = await db.Users.SingleAsync(u => u.Email == email);
        var message = await db.OutboxMessages.SingleAsync(m => m.MessageKey == user.Id.ToString());
        Assert.Equal(nameof(UserRegistered), message.Type);
        Assert.Equal(Topics.Users, message.Topic);
    }

    [Fact]
    public async Task Outbox_publisher_delivers_UserRegistered_to_kafka()
    {
        var email = NewEmail();
        await RegisterAsync(email);

        await factory.Services.GetRequiredService<OutboxPublisher<IdentityDbContext>>().PublishBatchAsync(CancellationToken.None);

        Assert.Contains(factory.Kafka.Envelopes(Topics.Users), e => e.GetPayload<UserRegistered>().Email == email);
    }

    [Fact]
    public async Task Duplicate_email_returns_409_case_insensitive()
    {
        var email = NewEmail();
        await RegisterAsync(email);

        var response = await _client.PostAsJsonAsync("/api/auth/register", new RegisterRequest(email.ToUpperInvariant(), "Passw0rd!"));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Theory]
    [InlineData("not-an-email", "Passw0rd!")]
    [InlineData("a@b.c", "short1")]
    [InlineData("a@b.c", "nodigitshere")]
    public async Task Invalid_registration_returns_400(string email, string password)
    {
        var response = await _client.PostAsJsonAsync("/api/auth/register", new RegisterRequest(email, password));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Login_with_wrong_password_returns_401()
    {
        var email = NewEmail();
        await RegisterAsync(email);

        var wrong = await _client.PostAsJsonAsync("/api/auth/login", new LoginRequest(email, "Wrong0000"));
        var unknown = await _client.PostAsJsonAsync("/api/auth/login", new LoginRequest(NewEmail(), "Wrong0000"));
        var ok = await _client.PostAsJsonAsync("/api/auth/login", new LoginRequest(email, "Passw0rd!"));

        Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, unknown.StatusCode);
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
    }

    [Fact]
    public async Task Me_without_token_returns_401()
    {
        var response = await _client.GetAsync("/api/auth/me");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Refresh_rotates_token_and_old_token_cannot_be_used()
    {
        var first = await RegisterAsync(NewEmail());

        var second = await RefreshAsync(first.RefreshToken);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        var secondTokens = (await second.Content.ReadFromJsonAsync<TokenPair>())!;
        Assert.NotEqual(first.RefreshToken, secondTokens.RefreshToken);

        var reuse = await RefreshAsync(first.RefreshToken);
        Assert.Equal(HttpStatusCode.Unauthorized, reuse.StatusCode);
    }

    [Fact]
    public async Task Reusing_old_refresh_token_revokes_the_whole_session()
    {
        var first = await RegisterAsync(NewEmail());
        var second = (await (await RefreshAsync(first.RefreshToken)).Content.ReadFromJsonAsync<TokenPair>())!;

        // An attacker replays the stolen first token...
        await RefreshAsync(first.RefreshToken);

        // ...so the legitimate newest token is revoked too.
        var legit = await RefreshAsync(second.RefreshToken);
        Assert.Equal(HttpStatusCode.Unauthorized, legit.StatusCode);
    }

    [Fact]
    public async Task Parallel_refresh_with_same_token_succeeds_at_most_once()
    {
        var tokens = await RegisterAsync(NewEmail());

        var responses = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => RefreshAsync(tokens.RefreshToken)));

        Assert.True(responses.Count(r => r.StatusCode == HttpStatusCode.OK) <= 1);
    }

    [Fact]
    public async Task Logout_revokes_refresh_token()
    {
        var tokens = await RegisterAsync(NewEmail());

        var logout = await _client.PostAsJsonAsync("/api/auth/logout", new RefreshRequest(tokens.RefreshToken));
        var refresh = await RefreshAsync(tokens.RefreshToken);

        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, refresh.StatusCode);
    }

    [Fact]
    public async Task Health_endpoints_respond()
    {
        Assert.Equal(HttpStatusCode.OK, (await _client.GetAsync("/health/live")).StatusCode);
        var ready = await _client.GetAsync("/health/ready");
        // Kafka is not running in tests, which is reported as Degraded => still 200.
        Assert.Equal(HttpStatusCode.OK, ready.StatusCode);
    }

    private Task<HttpResponseMessage> RefreshAsync(string refreshToken) =>
        _client.PostAsJsonAsync("/api/auth/refresh", new RefreshRequest(refreshToken));
}
