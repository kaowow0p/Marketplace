using System.IdentityModel.Tokens.Jwt;
using System.Net.Http.Headers;
using System.Security.Claims;
using Marketplace.BuildingBlocks.Auth;
using Microsoft.IdentityModel.Tokens;

namespace Marketplace.Testing;

/// <summary>Creates JWTs signed with the test key, so services can be tested without Identity.</summary>
public static class TestTokens
{
    public static string Create(Guid userId, string role = Roles.Customer)
    {
        var options = new JwtOptions { SigningKey = ServiceFactory<object>.TestSigningKey };
        var token = new JwtSecurityToken(
            issuer: options.Issuer,
            audience: options.Audience,
            claims: [new Claim("sub", userId.ToString()), new Claim("role", role)],
            expires: DateTime.UtcNow.AddMinutes(10),
            signingCredentials: new SigningCredentials(options.GetSecurityKey(), SecurityAlgorithms.HmacSha256));
        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    public static HttpClient WithUser(this HttpClient client, Guid userId, string role = Roles.Customer)
    {
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Create(userId, role));
        return client;
    }
}
