using Ashgate.Backend.Accounts;
using Ashgate.Backend.Auth;
using Ashgate.Backend.Characters;
using Ashgate.Backend.Data;
using Ashgate.Backend.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection.Extensions;

var builder = WebApplication.CreateBuilder(args);
builder.Configuration.AddJsonFile($"appsettings.{builder.Environment.EnvironmentName}.local.json", optional: true, reloadOnChange: true);

builder.Services.AddOpenApi(options =>
{
    options.AddSecuritySchemes();
    options.AddEnumNameSchemas();
});
// The connection string is read when a DbContext is first created, so the app and the OpenAPI document work without a database.
builder.Services.AddDbContext<AshgateDbContext>((services, options) =>
    options.UseNpgsql(Database.GetConnectionString(services.GetRequiredService<IConfiguration>())));

// Numbers only as JSON numbers, so the contract shows integers as plain "integer" and bodies refuse "5" for 5.
builder.Services.ConfigureHttpJsonOptions(options => options.SerializerOptions.NumberHandling = JsonNumberHandling.Strict);
builder.Services.TryAddSingleton(TimeProvider.System);
builder.Services.AddOptions<AuthOptions>()
    .BindConfiguration(AuthOptions.Section)
    .Validate(o => o.SessionLifetime > TimeSpan.Zero, $"{AuthOptions.Section}:SessionLifetime must be positive.")
    .ValidateOnStart();
builder.Services.AddOptions<CharacterOptions>()
    .BindConfiguration(CharacterOptions.Section)
    .Validate(o => o.MaxPerAccount > 0, $"{CharacterOptions.Section}:MaxPerAccount must be positive.")
    .ValidateOnStart();
builder.Services.AddOptions<ItemOptions>()
    .BindConfiguration(ItemOptions.Section)
    .Validate(o => o.PendingChestCap is >= 1 and <= ItemOptions.MaxSettablePendingChests,
        $"{ItemOptions.Section}:MaxPendingChests must be 1 to {ItemOptions.MaxSettablePendingChests}.")
    .ValidateOnStart();
builder.Services.AddOptions<GameServerOptions>()
    .BindConfiguration(GameServerOptions.Section)
    .Validate(o => o.UsableKeys().All(k => k.Length >= GameServerOptions.MinKeyLength),
        $"Every {GameServerOptions.Section}:Keys entry must be at least {GameServerOptions.MinKeyLength} characters.")
    .ValidateOnStart();
builder.Services.AddSingleton<GameServerKeyErrorLog>();
builder.Services.AddAuthentication(SessionAuthenticationHandler.SchemeName)
    .AddScheme<AuthenticationSchemeOptions, SessionAuthenticationHandler>(SessionAuthenticationHandler.SchemeName, null)
    .AddScheme<AuthenticationSchemeOptions, GameServerAuthenticationHandler>(GameServerAuthenticationHandler.SchemeName, null);
builder.Services.AddAuthorization();

var app = builder.Build();

app.UseAuthentication();
app.UseAuthorization();

app.MapOpenApi();

// Liveness check. Game servers and CI use it to confirm the backend is up.
app.MapGet("/health", () => TypedResults.Ok(new HealthResponse("ok", "ashgate-backend")));
app.MapAuthEndpoints();
app.MapAccountEndpoints();
app.MapBanEndpoints();
app.MapCharacterEndpoints();
app.MapSkillEndpoints();
app.MapItemEndpoints();

app.Run();

public sealed record HealthResponse(string Status, string Service);

// Exposed for WebApplicationFactory in tests.
public partial class Program { }
