using Ashgate.Backend.Data;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Ashgate.Backend.Tests;

// Runs the app in the "Testing" environment, so a developer's appsettings.Development.local.json is never used.
public sealed class BackendFactory(
    string? connectionString = null,
    IReadOnlyDictionary<string, string?>? settings = null,
    TimeProvider? clock = null) : WebApplicationFactory<Program>
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.ConfigureAppConfiguration(config =>
        {
            config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                [$"ConnectionStrings:{Database.ConnectionStringName}"] = connectionString,
            });
            if (settings is not null)
            {
                config.AddInMemoryCollection(settings);
            }
        });
        if (clock is not null)
        {
            builder.ConfigureTestServices(services => services.AddSingleton(clock));
        }
    }
}

// A clock tests can move forward.
public sealed class TestClock : TimeProvider
{
    private DateTimeOffset _now = new(2026, 12, 12, 12, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => _now;

    public void Advance(TimeSpan by) => _now += by;
}
