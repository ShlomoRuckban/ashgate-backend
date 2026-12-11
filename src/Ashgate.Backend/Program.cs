var builder = WebApplication.CreateBuilder(args);
var app = builder.Build();

// Liveness check. Game servers and CI use it to confirm the backend is up.
app.MapGet("/health", () => Results.Ok(new { status = "ok", service = "ashgate-backend" }));

app.Run();

// Exposed for WebApplicationFactory in tests.
public partial class Program { }
