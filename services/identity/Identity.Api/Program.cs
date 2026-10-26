using FluentValidation;
using Identity.Api.Auth;
using Identity.Api.Data;
using Identity.Api.Domain;
using Identity.Api.Endpoints;
using Marketplace.BuildingBlocks;
using Marketplace.BuildingBlocks.Auth;
using Marketplace.BuildingBlocks.Messaging;
using Marketplace.BuildingBlocks.Outbox;
using Marketplace.BuildingBlocks.Persistence;
using Marketplace.BuildingBlocks.Web;
using Microsoft.AspNetCore.Identity;

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults("identity");
builder.Services.AddPostgres<IdentityDbContext>(builder.Configuration);
builder.Services.AddKafka(builder.Configuration);
builder.Services.AddOutboxPublisher<IdentityDbContext>();
builder.Services.AddJwtAuth(builder.Configuration);
builder.Services.AddSwaggerWithJwt("Identity API");
builder.Services.AddValidatorsFromAssemblyContaining<Program>();

builder.Services.AddSingleton<IPasswordHasher<User>, PasswordHasher<User>>();
builder.Services.AddSingleton<TokenService>();
builder.Services.AddScoped<AuthService>();

var app = builder.Build();

app.UseServiceDefaults();
app.UseAuthentication();
app.UseAuthorization();
app.MapAuthEndpoints();

await app.MigrateDatabaseAsync<IdentityDbContext>();
await app.SeedAdminAsync();

app.Run();

public partial class Program;
