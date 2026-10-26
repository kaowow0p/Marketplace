using Identity.Api.Domain;
using Marketplace.BuildingBlocks.Auth;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Identity.Api.Data;

public sealed class AdminSeedOptions
{
    public bool Enabled { get; set; }
    public string Email { get; set; } = "";
    public string Password { get; set; } = "";
}

/// <summary>Creates the admin account in development so catalog/inventory admin APIs can be used.</summary>
public static class AdminSeeder
{
    public static async Task SeedAdminAsync(this WebApplication app)
    {
        var options = app.Configuration.GetSection("Seed:Admin").Get<AdminSeedOptions>() ?? new AdminSeedOptions();
        if (!options.Enabled || string.IsNullOrWhiteSpace(options.Password))
        {
            return;
        }

        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var email = options.Email.Trim().ToLowerInvariant();
        if (await db.Users.AnyAsync(u => u.Email == email))
        {
            return;
        }

        var admin = new User { Id = Guid.CreateVersion7(), Email = email, Role = Roles.Admin, CreatedAt = DateTimeOffset.UtcNow };
        admin.PasswordHash = scope.ServiceProvider.GetRequiredService<IPasswordHasher<User>>().HashPassword(admin, options.Password);
        db.Users.Add(admin);
        await db.SaveChangesAsync();
        app.Logger.LogInformation("Seeded admin user {Email}", email);
    }
}
