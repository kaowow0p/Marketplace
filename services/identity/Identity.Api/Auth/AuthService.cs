using Identity.Api.Data;
using Identity.Api.Domain;
using Marketplace.BuildingBlocks.Auth;
using Marketplace.BuildingBlocks.Outbox;
using Marketplace.Contracts.Events;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Identity.Api.Auth;

public enum AuthError
{
    EmailTaken,
    InvalidCredentials,
    InvalidRefreshToken,
}

public sealed record AuthResult(TokenPair? Tokens, AuthError? Error)
{
    public static AuthResult Ok(TokenPair tokens) => new(tokens, null);
    public static AuthResult Fail(AuthError error) => new(null, error);
}

public sealed class AuthService(
    IdentityDbContext db,
    IPasswordHasher<User> hasher,
    TokenService tokens,
    TimeProvider clock,
    ILogger<AuthService> logger)
{
    // Used to spend the same time on "unknown email" as on "wrong password",
    // so response time does not reveal which emails are registered.
    private static readonly string DummyHash = new PasswordHasher<User>().HashPassword(new User(), "dummy-password");

    public async Task<AuthResult> RegisterAsync(string email, string password, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var user = new User
        {
            Id = Guid.CreateVersion7(),
            Email = Normalize(email),
            Role = Roles.Customer,
            CreatedAt = now,
        };
        user.PasswordHash = hasher.HashPassword(user, password);

        db.Users.Add(user);
        db.AddOutboxMessage(Topics.Users, user.Id.ToString(), new UserRegistered(user.Id, user.Email), now);

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            return AuthResult.Fail(AuthError.EmailTaken);
        }

        logger.LogInformation("User {UserId} registered", user.Id);
        return AuthResult.Ok(await IssueAsync(user, Guid.NewGuid(), ct));
    }

    public async Task<AuthResult> LoginAsync(string email, string password, CancellationToken ct)
    {
        var normalized = Normalize(email);
        var user = await db.Users.SingleOrDefaultAsync(u => u.Email == normalized, ct);
        if (user is null)
        {
            hasher.VerifyHashedPassword(new User(), DummyHash, password);
            return AuthResult.Fail(AuthError.InvalidCredentials);
        }

        var result = hasher.VerifyHashedPassword(user, user.PasswordHash, password);
        if (result == PasswordVerificationResult.Failed)
        {
            return AuthResult.Fail(AuthError.InvalidCredentials);
        }

        if (result == PasswordVerificationResult.SuccessRehashNeeded)
        {
            user.PasswordHash = hasher.HashPassword(user, password);
        }

        return AuthResult.Ok(await IssueAsync(user, Guid.NewGuid(), ct));
    }

    /// <summary>
    /// Rotation: every refresh token can be used once. Presenting an already
    /// used (revoked) token means it was probably stolen, so the whole family
    /// (this login session) is revoked and both thief and owner must log in again.
    /// </summary>
    public async Task<AuthResult> RefreshAsync(string rawToken, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var hash = TokenService.Hash(rawToken);
        var current = await db.RefreshTokens.Include(t => t.User).SingleOrDefaultAsync(t => t.TokenHash == hash, ct);
        if (current is null)
        {
            return AuthResult.Fail(AuthError.InvalidRefreshToken);
        }

        if (current.RevokedAt is not null)
        {
            logger.LogWarning("Refresh token reuse detected for user {UserId}, revoking family {FamilyId}", current.UserId, current.FamilyId);
            await RevokeFamilyAsync(current.FamilyId, now, ct);
            return AuthResult.Fail(AuthError.InvalidRefreshToken);
        }

        if (current.ExpiresAt <= now)
        {
            return AuthResult.Fail(AuthError.InvalidRefreshToken);
        }

        var (next, raw) = tokens.CreateRefreshToken(current.UserId, current.FamilyId);
        current.RevokedAt = now;
        current.ReplacedById = next.Id;
        db.RefreshTokens.Add(next);

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            // Two parallel refreshes with the same token: only the first one wins.
            logger.LogWarning("Concurrent refresh for family {FamilyId}, revoking family", current.FamilyId);
            db.ChangeTracker.Clear();
            await RevokeFamilyAsync(current.FamilyId, now, ct);
            return AuthResult.Fail(AuthError.InvalidRefreshToken);
        }

        var (access, accessExpiresAt) = tokens.CreateAccessToken(current.User);
        return AuthResult.Ok(new TokenPair(access, accessExpiresAt, raw, next.ExpiresAt));
    }

    /// <summary>Logout: revokes the session the token belongs to. Unknown tokens are ignored.</summary>
    public async Task LogoutAsync(string rawToken, CancellationToken ct)
    {
        var hash = TokenService.Hash(rawToken);
        var token = await db.RefreshTokens.AsNoTracking().SingleOrDefaultAsync(t => t.TokenHash == hash, ct);
        if (token is not null)
        {
            await RevokeFamilyAsync(token.FamilyId, clock.GetUtcNow(), ct);
        }
    }

    private async Task<TokenPair> IssueAsync(User user, Guid familyId, CancellationToken ct)
    {
        var (refresh, raw) = tokens.CreateRefreshToken(user.Id, familyId);
        db.RefreshTokens.Add(refresh);
        await db.SaveChangesAsync(ct);

        var (access, accessExpiresAt) = tokens.CreateAccessToken(user);
        return new TokenPair(access, accessExpiresAt, raw, refresh.ExpiresAt);
    }

    private Task<int> RevokeFamilyAsync(Guid familyId, DateTimeOffset now, CancellationToken ct) =>
        db.RefreshTokens
            .Where(t => t.FamilyId == familyId && t.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, now), ct);

    public static string Normalize(string email) => email.Trim().ToLowerInvariant();
}
