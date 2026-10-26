using System.IdentityModel.Tokens.Jwt;
using Identity.Api.Auth;
using Identity.Api.Domain;
using Marketplace.BuildingBlocks.Auth;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace Identity.Tests;

public sealed class TokenServiceTests
{
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));
    private readonly TokenService _service;

    public TokenServiceTests()
    {
        var options = Options.Create(new JwtOptions { SigningKey = new string('k', 40), AccessTokenMinutes = 15, RefreshTokenDays = 7 });
        _service = new TokenService(options, _clock);
    }

    [Fact]
    public void Access_token_contains_user_id_role_and_expiry()
    {
        var user = new User { Id = Guid.NewGuid(), Email = "a@b.c", Role = Roles.Admin };

        var (token, expiresAt) = _service.CreateAccessToken(user);

        var jwt = new JwtSecurityTokenHandler().ReadJwtToken(token);
        Assert.Equal(user.Id.ToString(), jwt.Subject);
        Assert.Equal(Roles.Admin, jwt.Claims.Single(c => c.Type == "role").Value);
        Assert.Equal(_clock.GetUtcNow().AddMinutes(15), expiresAt);
    }

    [Fact]
    public void Refresh_token_is_stored_only_as_hash()
    {
        var familyId = Guid.NewGuid();

        var (entity, raw) = _service.CreateRefreshToken(Guid.NewGuid(), familyId);

        Assert.NotEqual(raw, entity.TokenHash);
        Assert.Equal(TokenService.Hash(raw), entity.TokenHash);
        Assert.Equal(familyId, entity.FamilyId);
        Assert.Equal(_clock.GetUtcNow().AddDays(7), entity.ExpiresAt);
        Assert.True(entity.IsActive(_clock.GetUtcNow()));
        Assert.False(entity.IsActive(_clock.GetUtcNow().AddDays(8)));
    }

    [Fact]
    public void Refresh_tokens_are_unique()
    {
        var tokens = Enumerable.Range(0, 100).Select(_ => _service.CreateRefreshToken(Guid.NewGuid(), Guid.NewGuid()).RawToken);

        Assert.Equal(100, tokens.Distinct().Count());
    }
}
