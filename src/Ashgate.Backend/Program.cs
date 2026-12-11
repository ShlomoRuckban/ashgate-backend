using Ashgate.Backend.Data;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);
builder.Configuration.AddJsonFile($"appsettings.{builder.Environment.EnvironmentName}.local.json", optional: true, reloadOnChange: true);

builder.Services.AddOpenApi();
// The connection string is read when a DbContext is first created, so the app and the OpenAPI document work without a database.
builder.Services.AddDbContext<AshgateDbContext>((services, options) =>
    options.UseNpgsql(Database.GetConnectionString(services.GetRequiredService<IConfiguration>())));

var app = builder.Build();

app.MapOpenApi();

// Liveness check. Game servers and CI use it to confirm the backend is up.
app.MapGet("/health", () => TypedResults.Ok(new HealthResponse("ok", "ashgate-backend")));

app.Run();

public sealed record HealthResponse(string Status, string Service);

// Exposed for WebApplicationFactory in tests.
public partial class Program { }
