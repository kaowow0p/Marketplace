namespace Identity.Api.Domain;

public sealed class User
{
    public Guid Id { get; set; }
    /// <summary>Always stored lower-case, unique.</summary>
    public string Email { get; set; } = "";
    public string PasswordHash { get; set; } = "";
    public string Role { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class RefreshToken
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public User User { get; set; } = null!;
    /// <summary>SHA-256 of the token. The raw token is only known to the client.</summary>
    public string TokenHash { get; set; } = "";
    /// <summary>All tokens produced by rotating one login share a family.</summary>
    public Guid FamilyId { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
    public Guid? ReplacedById { get; set; }
    /// <summary>PostgreSQL xmin, used as an optimistic concurrency token.</summary>
    public uint Version { get; set; }

    public bool IsActive(DateTimeOffset now) => RevokedAt is null && ExpiresAt > now;
}
