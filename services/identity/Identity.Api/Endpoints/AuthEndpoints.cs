using FluentValidation;
using Identity.Api.Auth;
using Identity.Api.Data;
using Marketplace.BuildingBlocks.Auth;
using Marketplace.BuildingBlocks.Web;
using Microsoft.EntityFrameworkCore;

namespace Identity.Api.Endpoints;

public sealed record RegisterRequest(string Email, string Password);
public sealed record LoginRequest(string Email, string Password);
public sealed record RefreshRequest(string RefreshToken);
public sealed record MeResponse(Guid Id, string Email, string Role);

public sealed class RegisterRequestValidator : AbstractValidator<RegisterRequest>
{
    public RegisterRequestValidator()
    {
        RuleFor(x => x.Email).NotEmpty().EmailAddress().MaximumLength(256);
        RuleFor(x => x.Password).NotEmpty().MinimumLength(8).MaximumLength(128)
            .Matches("[A-Za-z]").WithMessage("Password must contain a letter.")
            .Matches("[0-9]").WithMessage("Password must contain a digit.");
    }
}

public sealed class LoginRequestValidator : AbstractValidator<LoginRequest>
{
    public LoginRequestValidator()
    {
        RuleFor(x => x.Email).NotEmpty().MaximumLength(256);
        RuleFor(x => x.Password).NotEmpty().MaximumLength(128);
    }
}

public sealed class RefreshRequestValidator : AbstractValidator<RefreshRequest>
{
    public RefreshRequestValidator() => RuleFor(x => x.RefreshToken).NotEmpty().MaximumLength(200);
}

public static class AuthEndpoints
{
    public static IEndpointRouteBuilder MapAuthEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/auth").WithTags("Auth");

        group.MapPost("/register", async (RegisterRequest request, AuthService auth, CancellationToken ct) =>
        {
            var result = await auth.RegisterAsync(request.Email, request.Password, ct);
            return result.Error == AuthError.EmailTaken
                ? Results.Problem("Email is already registered.", statusCode: StatusCodes.Status409Conflict)
                : Results.Ok(result.Tokens);
        })
        .Validate<RegisterRequest>()
        .Produces<TokenPair>()
        .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapPost("/login", async (LoginRequest request, AuthService auth, CancellationToken ct) =>
        {
            var result = await auth.LoginAsync(request.Email, request.Password, ct);
            return result.Tokens is null
                ? Results.Problem("Invalid email or password.", statusCode: StatusCodes.Status401Unauthorized)
                : Results.Ok(result.Tokens);
        })
        .Validate<LoginRequest>()
        .Produces<TokenPair>()
        .ProducesProblem(StatusCodes.Status401Unauthorized);

        group.MapPost("/refresh", async (RefreshRequest request, AuthService auth, CancellationToken ct) =>
        {
            var result = await auth.RefreshAsync(request.RefreshToken, ct);
            return result.Tokens is null
                ? Results.Problem("Refresh token is invalid, expired or already used.", statusCode: StatusCodes.Status401Unauthorized)
                : Results.Ok(result.Tokens);
        })
        .Validate<RefreshRequest>()
        .Produces<TokenPair>()
        .ProducesProblem(StatusCodes.Status401Unauthorized);

        group.MapPost("/logout", async (RefreshRequest request, AuthService auth, CancellationToken ct) =>
        {
            await auth.LogoutAsync(request.RefreshToken, ct);
            return Results.NoContent();
        })
        .Validate<RefreshRequest>()
        .Produces(StatusCodes.Status204NoContent);

        group.MapGet("/me", async (HttpContext http, IdentityDbContext db, CancellationToken ct) =>
        {
            var userId = http.User.GetUserId();
            var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == userId, ct);
            return user is null ? Results.NotFound() : Results.Ok(new MeResponse(user.Id, user.Email, user.Role));
        })
        .RequireAuthorization()
        .Produces<MeResponse>();

        return app;
    }
}
